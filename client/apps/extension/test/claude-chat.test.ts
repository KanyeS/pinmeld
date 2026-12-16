import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const chatWithClaude = vi.fn();
vi.mock("../src/lib/claude-helper", () => ({ chatWithClaude: (...args: unknown[]) => chatWithClaude(...args) }));

const { attachThread, CLAUDE_CHAT, CLAUDE_CHATS, deleteChat, newChat, openChat, retry, sendMessage, settleAction } =
  await import("../src/lib/claude-chat");
const {
  attachedThreads,
  chatTitle,
  EMPTY_CHAT,
  historyBefore,
  isPending,
  parseAnswer,
  parseChat,
  parsePastChats,
  PENDING_LOST_MS,
  streamingText,
} = await import("@pinmeld/claude");

describe("parseAnswer", () => {
  it("takes proposed actions out of the text, for attached threads only", () => {
    const { text, actions } = parseAnswer(
      [
        "The bar covers it.",
        '<pinmeld-action kind="reply" comment="c1">Reproduced at 375px.</pinmeld-action>',
        '<pinmeld-action kind="resolve" comment="c1"></pinmeld-action>',
        '<pinmeld-action kind="reply" comment="someone-else">Hijack</pinmeld-action>',
      ].join("\n"),
      ["c1"],
    );
    expect(text).toBe("The bar covers it.");
    expect(actions).toEqual([
      { kind: "reply", commentId: "c1", text: "Reproduced at 375px.", state: "proposed" },
      { kind: "resolve", commentId: "c1", text: "", state: "proposed" },
    ]);
  });

  it("reads an answer full of unclosed action tags quickly, leaving them as text", () => {
    const answer = '<pinmeld-action kind="reply" comment="">a'.repeat(20_000);
    const started = performance.now();
    const { text, actions } = parseAnswer(answer, [""]);
    expect(performance.now() - started).toBeLessThan(500);
    expect(actions).toEqual([]);
    expect(text).toBe(answer);
  });

  it("drops empty replies and keeps at most three", () => {
    const many = Array.from(
      { length: 5 },
      (_, i) => `<pinmeld-action kind="reply" comment="c1">R${i}</pinmeld-action>`,
    );
    const { actions } = parseAnswer(
      ['<pinmeld-action kind="reply" comment="c1">  </pinmeld-action>', ...many].join(""),
      ["c1"],
    );
    expect(actions.map((a) => a.text)).toEqual(["R0", "R1", "R2"]);
  });
});

describe("the stored chat", () => {
  it("treats anything that isn't a chat as none", () => {
    expect(parseChat(undefined)).toEqual(EMPTY_CHAT);
    expect(parseChat({ messages: "no" })).toEqual(EMPTY_CHAT);
  });

  it("counts a turn unanswered for too long as lost", () => {
    const chat = { ...EMPTY_CHAT, pendingSince: 1000 };
    expect(isPending(chat, 1000 + PENDING_LOST_MS - 1)).toBe(true);
    expect(isPending(chat, 1000 + PENDING_LOST_MS)).toBe(false);
  });

  it("lists each attached thread once, sent or not", () => {
    const chat = {
      ...EMPTY_CHAT,
      messages: [{ id: "m", role: "you" as const, text: "hi", attached: [{ commentId: "a", label: "A" }] }],
      attaching: [
        { commentId: "a", label: "A", context: "" },
        { commentId: "b", label: "B", context: "" },
      ],
    };
    expect(attachedThreads(chat).map((a) => a.commentId)).toEqual(["a", "b"]);
  });
});

describe("the background's chat", () => {
  let stored: Record<string, unknown>;
  const chat = () => parseChat(stored[CLAUDE_CHAT]);

  beforeEach(() => {
    stored = {};
    vi.stubGlobal("chrome", {
      storage: {
        local: {
          get: vi.fn(async () => structuredClone(stored)),
          set: vi.fn(async (values: Record<string, unknown>) => {
            Object.assign(stored, structuredClone(values));
          }),
        },
      },
    });
    chatWithClaude.mockReset();
  });
  afterEach(() => vi.unstubAllGlobals());

  it("sends what's attached with the first message, then resumes the session without it", async () => {
    chatWithClaude.mockResolvedValueOnce({
      text: 'Looks like the bar.\n<pinmeld-action kind="reply" comment="c1">On it</pinmeld-action>',
      sessionId: "s1",
      usage: null,
    });
    await attachThread({ commentId: "c1", label: "#1 Maya" }, "<thread id=c1/>");
    await sendMessage("Why?", "<page/>");
    expect(chatWithClaude.mock.lastCall?.[0]).toEqual({
      sessionId: null,
      message: "Why?",
      context: "<thread id=c1/>",
      history: [],
    });
    expect(chat().messages.map((m) => [m.role, m.text])).toEqual([
      ["you", "Why?"],
      ["claude", "Looks like the bar."],
    ]);
    expect(chat().messages[1]?.actions?.[0]).toMatchObject({ kind: "reply", commentId: "c1", text: "On it" });
    expect(chat().sessionId).toBe("s1");
    expect(chat().pendingSince).toBeNull();

    chatWithClaude.mockResolvedValueOnce({ text: "Sure.", sessionId: "s1", usage: null });
    await sendMessage("And then?", "<page/>");
    // The earlier turns go with it, the answer as it was written (with its proposal), for models without a session.
    expect(chatWithClaude.mock.lastCall?.[0]).toEqual({
      sessionId: "s1",
      message: "And then?",
      history: [
        { role: "user", text: "Why?", context: "<thread id=c1/>" },
        {
          role: "assistant",
          text: 'Looks like the bar.\n<pinmeld-action kind="reply" comment="c1">On it</pinmeld-action>',
        },
      ],
    });
  });

  it("sends only the newest earlier turns that fit", () => {
    const say = (id: string, role: "you" | "claude", text: string, context?: string) => ({ id, role, text, context });
    const chat = {
      ...EMPTY_CHAT,
      messages: [
        say("1", "you", "first", "x".repeat(60_000)),
        say("2", "claude", "a"),
        say("3", "you", "second", "y".repeat(50_000)),
        say("4", "claude", "b"),
        say("5", "you", "now"),
      ],
    };
    expect(historyBefore(chat, "5").map((t) => t.text)).toEqual(["second", "b"]);
    expect(historyBefore(chat, "2").map((t) => t.text)).toEqual(["first"]);
  });

  it("sends the page with a first message that has nothing attached", async () => {
    chatWithClaude.mockResolvedValueOnce({ text: "Hi.", sessionId: "s1", usage: null });
    await sendMessage("What's on this page?", "<page/>");
    expect(chatWithClaude.mock.lastCall?.[0]).toEqual({
      sessionId: null,
      message: "What's on this page?",
      context: "<page/>",
      history: [],
    });
  });

  it("keeps a failed turn, with what went wrong, and sends it again on retry", async () => {
    chatWithClaude.mockRejectedValueOnce(new Error("Claude took too long to answer."));
    await sendMessage("Hello");
    expect(chat().error).toBe("Claude took too long to answer.");
    expect(chat().messages).toHaveLength(1);
    chatWithClaude.mockResolvedValueOnce({ text: "Hi!", sessionId: "s2", usage: null });
    await retry();
    expect(chatWithClaude.mock.lastCall?.[0]).toEqual(expect.objectContaining({ message: "Hello" }));
    expect(chat().error).toBeNull();
    expect(chat().messages.at(-1)?.text).toBe("Hi!");
  });

  it("starts a new chat for another thread, but not for one it already has", async () => {
    chatWithClaude.mockResolvedValue({ text: "ok", sessionId: "s1", usage: null });
    await attachThread({ commentId: "c1", label: "1" }, "one");
    await sendMessage("hi");
    await attachThread({ commentId: "c1", label: "1" }, "one");
    expect(chat().messages).toHaveLength(2);
    await attachThread({ commentId: "c2", label: "2" }, "two");
    expect(chat().messages).toHaveLength(0);
    expect(chat().sessionId).toBeNull();
    expect(chat().attaching.map((a) => a.commentId)).toEqual(["c2"]);
  });

  it("marks an action done, and clears everything for a new chat", async () => {
    chatWithClaude.mockResolvedValue({
      text: '<pinmeld-action kind="resolve" comment="c1"></pinmeld-action>',
      sessionId: "s1",
      usage: null,
    });
    await attachThread({ commentId: "c1", label: "1" }, "one");
    await sendMessage("Done?");
    const said = chat().messages[1]!;
    await settleAction(said.id, 0, "done");
    expect(chat().messages[1]?.actions?.[0]?.state).toBe("done");
    await newChat();
    expect(chat().messages).toEqual([]);
    expect(chat().sessionId).toBeNull();
  });

  it("keeps earlier chats in History, to open again or delete", async () => {
    chatWithClaude.mockResolvedValue({ text: "ok", sessionId: "s1", usage: null });
    await sendMessage("First chat");
    const firstId = chat().id;
    await newChat();
    await sendMessage("Second chat");
    const past = () => parsePastChats(stored[CLAUDE_CHATS]);
    expect(past().map((p) => p.title)).toEqual(["First chat"]);

    await openChat(firstId);
    expect(chat().messages[0]?.text).toBe("First chat");
    expect(chat().sessionId).toBe("s1");
    expect(past().map((p) => p.title)).toEqual(["Second chat"]);

    await deleteChat(past()[0]!.id);
    expect(past()).toEqual([]);
    // An empty chat isn't kept.
    await newChat();
    await newChat();
    expect(past().map((p) => p.title)).toEqual(["First chat"]);
  });

  it("writes a streamed answer into the chat as it's written", async () => {
    vi.useFakeTimers();
    let progress: ((p: { type: "thinking" } | { type: "delta"; text: string }) => void) | undefined;
    let finish: ((v: unknown) => void) | undefined;
    chatWithClaude.mockImplementationOnce((_request, onProgress) => {
      progress = onProgress;
      return new Promise((resolve) => {
        finish = resolve;
      });
    });
    const sending = sendMessage("Hi");
    await vi.waitFor(() => expect(progress).toBeDefined());
    progress!({ type: "thinking" });
    await vi.advanceTimersByTimeAsync(300);
    expect(chat().thinking).toBe(true);
    progress!({ type: "delta", text: "Hello " });
    progress!({ type: "delta", text: 'there <pinmeld-action kind="re' });
    await vi.advanceTimersByTimeAsync(300);
    expect(chat().streaming).toBe("Hello there");
    expect(chat().thinking).toBe(false);
    finish!({ text: "Hello there.", sessionId: "s1", usage: null });
    await sending;
    expect(chat().streaming).toBeNull();
    expect(chat().messages.at(-1)?.text).toBe("Hello there.");
    vi.useRealTimers();
  });
});

describe("chat titles and streamed text", () => {
  it("names a chat after its first thread, else its first message", () => {
    const you = (text: string, label?: string) => ({
      id: "m",
      role: "you" as const,
      text,
      ...(label ? { attached: [{ commentId: "c", label }] } : {}),
    });
    expect(chatTitle({ ...EMPTY_CHAT, messages: [you("Why?", "#3 Maya: Checkout hidden")] })).toBe(
      "#3 Maya: Checkout hidden",
    );
    expect(chatTitle({ ...EMPTY_CHAT, messages: [you("x".repeat(80))] })).toHaveLength(60);
  });

  it("hides a proposal while it's still being written", () => {
    expect(streamingText('Done.\n<pinmeld-action kind="reply" comment="c1">Half')).toBe("Done.");
    expect(streamingText("Almost <pinmeld-act")).toBe("Almost");
  });
});

describe("assistantName", () => {
  it("is Claude, or an open model's short name", async () => {
    const { assistantName } = await import("@pinmeld/claude");
    expect(assistantName(null)).toBe("Claude");
    expect(assistantName("claude")).toBe("Claude");
    expect(assistantName("qwen3:14b")).toBe("Qwen3");
    expect(assistantName("meta-llama/Llama-3.3-70B-Instruct")).toBe("Llama-3.3-70B-Instruct");
    expect(assistantName("hf.co/bartowski/gemma-3-12b-it-GGUF:Q4_K_M")).toBe("Gemma-3-12b-it-GGUF");
    expect(assistantName("<script>")).toBe("Script");
    expect(assistantName("::")).toBe("The model");
  });
});
