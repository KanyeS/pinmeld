import type { AnnotationDetailResponse } from "@pinmeld/api";
import { beforeEach, describe, expect, it, vi } from "vitest";

/** The desktop app's chat with Claude (src/claude/desktop-chat.ts), with the app's commands faked. */

const invoke = vi.fn();
vi.mock("@tauri-apps/api/core", () => ({
  invoke: (...args: unknown[]) => invoke(...args),
  Channel: class {
    onmessage: (m: unknown) => void = () => undefined;
  },
}));

globalThis.__PINMELD_DESKTOP__ = { serverOrigin: "https://one.example", platform: "linux", version: "1.0.0" };
const { claude, threadContext, threadLabel } = await import("../src/claude/desktop-chat");

const comment = {
  id: "c1",
  body: 'The "Buy" button <b>does nothing</b> when the basket is empty',
  status: "Open",
  pageUrl: "https://shop.example/basket",
  projectName: "Shop",
  createdAt: "2026-12-01T10:00:00Z",
  author: { id: "u1", displayName: "Ana", avatarUrl: null },
  replies: [{ body: "Seen it too", author: { displayName: "Bo" }, createdAt: "2026-12-02T10:00:00Z" }],
  context: { selector: "#buy", elementHtml: "<button id=buy>Buy</button>" },
} as unknown as AnnotationDetailResponse;

beforeEach(() => {
  localStorage.clear();
  invoke.mockReset();
});

describe("the desktop chat", () => {
  it("sends a turn to the app with the thread attached, streams it, and keeps it for this server only", async () => {
    invoke.mockImplementation(async (command: string, args: { onProgress: { onmessage: (m: unknown) => void } }) => {
      expect(command).toBe("claude_chat");
      args.onProgress.onmessage({ type: "delta", text: "Looks like" });
      return { text: "Looks like a bug.", sessionId: "s1", usage: null };
    });
    await claude.attachThread({ commentId: "c1", label: threadLabel(comment) }, threadContext(comment));
    await claude.sendMessage("What's wrong?");

    const request = invoke.mock.lastCall?.[1].request;
    expect(request).toMatchObject({ sessionId: null, message: "What's wrong?" });
    expect(request.context).toContain('<thread id="c1"');
    const stored = JSON.parse(localStorage.getItem("pinmeld.claude.chat:https://one.example") ?? "{}");
    expect(stored.sessionId).toBe("s1");
    expect(stored.messages.at(-1).text).toBe("Looks like a bug.");

    globalThis.__PINMELD_DESKTOP__ = { serverOrigin: "https://two.example", platform: "linux", version: "1.0.0" };
    try {
      await claude.sendMessage("Hello");
      expect(invoke.mock.lastCall?.[1].request.sessionId).toBeNull();
    } finally {
      globalThis.__PINMELD_DESKTOP__ = { serverOrigin: "https://one.example", platform: "linux", version: "1.0.0" };
    }
  });

  it("writes what went wrong into the chat", async () => {
    invoke.mockRejectedValue("Claude isn't allowed for this server yet.");
    await claude.sendMessage("Hi");
    const stored = JSON.parse(localStorage.getItem("pinmeld.claude.chat:https://one.example") ?? "{}");
    expect(stored.error).toBe("Claude isn't allowed for this server yet.");
    expect(stored.pendingSince).toBeNull();
  });
});

describe("a thread, attached", () => {
  it("has the comment, its replies and where it is, with quotes taken out of attributes", () => {
    const text = threadContext(comment);
    expect(text).toContain('<thread id="c1" number="0" status="Open">');
    expect(text).toContain('author="Ana"');
    expect(text).toContain("Seen it too");
    expect(text).toContain("https://shop.example/basket");
    expect(text).toContain("selector: #buy");
  });

  it("is labelled by who wrote it and how it starts", () => {
    expect(threadLabel(comment)).toBe('Ana: The "Buy" button <b>does nothing</b> when the b…');
  });
});
