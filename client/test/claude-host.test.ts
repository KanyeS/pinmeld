import { spawn } from "node:child_process";
import { chmodSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer, type IncomingMessage, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterAll, describe, expect, it } from "vitest";
// @ts-expect-error: a plain JavaScript module without types
import * as host from "../../claude-plugin/improve/pinmeld-claude-host.mjs";

const { CHAT_SYSTEM_PROMPT, claudeCommand, openProvider, thinkFilter } = host;

/** The native messaging host (claude-plugin/improve/pinmeld-claude-host.mjs), run as the browser runs it, with a fake claude. */

const HOST = join(__dirname, "..", "..", "claude-plugin", "improve", "pinmeld-claude-host.mjs");
const dir = mkdtempSync(join(tmpdir(), "pinmeld-host-test-"));
afterAll(() => rmSync(dir, { recursive: true, force: true }));

/** A stand-in for the claude CLI: a shell script that prints `stdout` (after saving its stdin and arguments). */
function fakeClaude(name: string, script: string): string {
  const path = join(dir, name);
  writeFileSync(path, `#!/bin/sh\n${script}\n`);
  chmodSync(path, 0o755);
  return path;
}

function frame(message: unknown): Buffer {
  const body = Buffer.from(JSON.stringify(message));
  const header = Buffer.alloc(4);
  header.writeUInt32LE(body.length);
  return Buffer.concat([header, body]);
}

function ask(claude: string, message: unknown, env: Record<string, string> = {}): Promise<unknown> {
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, [HOST], { env: { PATH: process.env.PATH, PINMELD_CLAUDE: claude, ...env } });
    let out = Buffer.alloc(0);
    child.stdout.on("data", (d: Buffer) => {
      out = Buffer.concat([out, d]);
    });
    child.on("error", reject);
    child.on("close", () => {
      const length = out.readUInt32LE(0);
      expect(out.length).toBe(4 + length);
      resolve(JSON.parse(out.subarray(4).toString("utf8")));
    });
    child.stdin.end(frame(message));
  });
}

/** Every message the host sends for one request: progress, then the reply. */
function askAll(claude: string, message: unknown, env: Record<string, string> = {}): Promise<unknown[]> {
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, [HOST], { env: { PATH: process.env.PATH, PINMELD_CLAUDE: claude, ...env } });
    let out = Buffer.alloc(0);
    child.stdout.on("data", (d: Buffer) => {
      out = Buffer.concat([out, d]);
    });
    child.on("error", reject);
    child.on("close", () => {
      const messages: unknown[] = [];
      for (let at = 0; at < out.length; ) {
        const length = out.readUInt32LE(at);
        messages.push(JSON.parse(out.subarray(at + 4, at + 4 + length).toString("utf8")));
        at += 4 + length;
      }
      resolve(messages);
    });
    child.stdin.end(frame(message));
  });
}

describe("Claude helper host", () => {
  it("answers a ping with the Claude Code version", async () => {
    const claude = fakeClaude("version", 'echo "2.1.0 (Claude Code)"');
    expect(await ask(claude, { type: "ping" })).toEqual({ ok: true, version: "4", claude: "2.1.0 (Claude Code)" });
  });

  it("sends the draft with its page to claude, without tools, and returns the rewrite", async () => {
    const seen = join(dir, "seen");
    const claude = fakeClaude(
      "improve",
      `cat > ${seen}.in; printf '%s\\n' "$@" > ${seen}.args; echo '{"type":"result","is_error":false,"result":"  Clear comment.  ","total_cost_usd":0.02,"duration_ms":4200,"usage":{"input_tokens":12,"cache_creation_input_tokens":3000,"cache_read_input_tokens":100,"output_tokens":80},"modelUsage":{"claude-haiku-4-5-20251001":{"inputTokens":1182,"outputTokens":12,"canonicalModel":"claude-haiku-4-5"},"claude-sonnet-4-6":{"inputTokens":12,"cacheCreationInputTokens":3000,"cacheReadInputTokens":100,"outputTokens":80,"canonicalModel":"claude-sonnet-4-6"}}}'`,
    );
    const reply = await ask(claude, {
      type: "improve",
      text: "it broke",
      url: "https://site.example/",
      page: {
        title: "Settings",
        outline: ["Account", "Email"],
        section: "Email me@example.com Save",
        element: { tag: "button", selector: "form > button", text: "Save" },
        quote: "Save",
      },
    });
    // With what it used: tokens in (cached or not) and out, cost at API prices, model and time.
    expect(reply).toEqual({
      ok: true,
      text: "Clear comment.",
      // Both models' tokens, named after the one that wrote the answer.
      usage: { inputTokens: 4294, outputTokens: 92, costUsd: 0.02, model: "claude-sonnet-4-6", durationMs: 4200 },
    });
    const input = readFileSync(`${seen}.in`, "utf8");
    expect(input).toContain("<draft>\nit broke\n</draft>");
    expect(input).toContain("<page_url>\nhttps://site.example/\n</page_url>");
    expect(input).toContain("<page_headings>\nAccount\nEmail\n</page_headings>");
    expect(input).toContain("<element>\ntag: button\nselector: form > button\n</element>");
    expect(input).toContain("<highlighted_text>\nSave\n</highlighted_text>");
    const args = readFileSync(`${seen}.args`, "utf8").split("\n");
    expect(args).toContain("-p");
    expect(args[args.indexOf("--model") + 1]).toBe("sonnet");
    expect(args[args.indexOf("--tools") + 1]).toBe("");
    expect(args).toContain("--strict-mcp-config");
    // The system prompt goes in a file next to it, not on the command line.
    expect(args[args.indexOf("--system-prompt-file") + 1]).toMatch(/system-prompt\.txt$/);
  });

  it("starts a chat with what's attached, in its own folder, and names the session", async () => {
    const seen = join(dir, "chat");
    const chatDir = join(dir, "chat-dir");
    const answer = join(dir, "chat-answer.json");
    writeFileSync(
      answer,
      JSON.stringify({
        type: "result",
        is_error: false,
        result: 'Try this.\n<pinmeld-action kind="reply" comment="c1">On it.</pinmeld-action>',
        session_id: "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b",
        usage: { input_tokens: 10, output_tokens: 5 },
      }),
    );
    const claude = fakeClaude(
      "chat",
      `cat > ${seen}.in; printf '%s\\n' "$@" > ${seen}.args; pwd > ${seen}.cwd; cat ${answer}`,
    );
    const reply = await ask(
      claude,
      { type: "chat", message: "What now?", context: '<thread id="c1">\nBroken\n</thread>' },
      { PINMELD_CLAUDE_CHAT_DIR: chatDir },
    );
    expect(reply).toMatchObject({
      ok: true,
      text: 'Try this.\n<pinmeld-action kind="reply" comment="c1">On it.</pinmeld-action>',
      sessionId: "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b",
    });
    const input = readFileSync(`${seen}.in`, "utf8");
    expect(input).toBe(
      '<attached>\n<thread id="c1">\nBroken\n</thread>\n</attached>\n<message>\nWhat now?\n</message>',
    );
    const args = readFileSync(`${seen}.args`, "utf8").split("\n");
    expect(args[args.indexOf("--tools") + 1]).toBe("");
    expect(args).toContain("--strict-mcp-config");
    expect(args[args.indexOf("--session-id") + 1]).toMatch(/^[0-9a-f-]{36}$/);
    expect(args).not.toContain("--resume");
    expect(args).not.toContain("--no-session-persistence");
    // Claude Code finds sessions by folder: every turn runs in the same one, with the chat's own system prompt.
    expect(readFileSync(`${seen}.cwd`, "utf8").trim()).toBe(chatDir);
    expect(readFileSync(args[args.indexOf("--system-prompt-file") + 1] ?? "", "utf8")).toContain("<pinmeld-action");
  });

  it("continues a chat from its session", async () => {
    const seen = join(dir, "chat2");
    const claude = fakeClaude(
      "chat2",
      `printf '%s\\n' "$@" > ${seen}.args; echo '{"type":"result","is_error":false,"result":"Yes."}'`,
    );
    const sessionId = "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b";
    expect(
      await ask(
        claude,
        { type: "chat", message: "And?", sessionId },
        { PINMELD_CLAUDE_CHAT_DIR: join(dir, "chat-dir") },
      ),
    ).toMatchObject({ ok: true, text: "Yes.", sessionId });
    const args = readFileSync(`${seen}.args`, "utf8").split("\n");
    expect(args[args.indexOf("--resume") + 1]).toBe(sessionId);
    expect(args).not.toContain("--session-id");
  });

  it("streams a chat: thinking, then the answer's text as it's written, then the answer", async () => {
    const lines = join(dir, "stream.jsonl");
    const event = (delta: object) =>
      JSON.stringify({ type: "stream_event", event: { type: "content_block_delta", delta } });
    writeFileSync(
      lines,
      [
        JSON.stringify({ type: "system", subtype: "init" }),
        event({ type: "thinking_delta", thinking: "" }),
        event({ type: "text_delta", text: "Hel" }),
        event({ type: "text_delta", text: "lo." }),
        JSON.stringify({
          type: "result",
          is_error: false,
          result: "Hello.",
          session_id: "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b",
        }),
        "",
      ].join("\n"),
    );
    const seen = join(dir, "stream");
    const claude = fakeClaude("stream", `cat > /dev/null; printf '%s\\n' "$@" > ${seen}.args; cat ${lines}`);
    const messages = await askAll(
      claude,
      { type: "chat", stream: true, message: "Hi" },
      { PINMELD_CLAUDE_CHAT_DIR: join(dir, "chat-dir") },
    );
    expect(messages).toEqual([
      { type: "thinking" },
      { type: "delta", text: "Hello." },
      expect.objectContaining({ ok: true, text: "Hello.", sessionId: "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b" }),
    ]);
    const args = readFileSync(`${seen}.args`, "utf8").split("\n");
    expect(args[args.indexOf("--output-format") + 1]).toBe("stream-json");
    expect(args).toContain("--include-partial-messages");
  });

  it("won't chat about nothing", async () => {
    const claude = fakeClaude("never", "exit 1");
    expect(await ask(claude, { type: "chat", message: "  " })).toEqual({ ok: false, error: "Write a message first." });
  });

  it("passes on Claude Code's errors", async () => {
    const claude = fakeClaude("error", 'echo "Invalid API key · Please run /login" >&2; exit 1');
    expect(await ask(claude, { type: "improve", text: "x" })).toEqual({
      ok: false,
      error: "Invalid API key · Please run /login",
    });
  });

  it("says when Claude Code isn't installed", async () => {
    const reply = (await ask(join(dir, "missing"), { type: "ping" })) as { ok: boolean; error: string };
    expect(reply.ok).toBe(false);
    expect(reply.error).toContain("isn't installed");
  });

  it("gives up on a claude that hangs", async () => {
    const claude = fakeClaude("hang", "sleep 10");
    expect(await ask(claude, { type: "improve", text: "x" }, { PINMELD_CLAUDE_TIMEOUT_MS: "300" })).toEqual({
      ok: false,
      error: "Claude took too long to answer.",
    });
  });

  it("refuses an empty draft and unknown requests", async () => {
    const claude = fakeClaude("unused", "exit 1");
    expect(await ask(claude, { type: "improve", text: " " })).toEqual({ ok: false, error: "Nothing to improve." });
    expect(await ask(claude, { type: "delete-everything" })).toEqual({ ok: false, error: "Unknown request." });
  });

  it("starts claude.cmd through cmd.exe on Windows, every argument quoted", () => {
    const run = claudeCommand(
      ["-p", "--tools", "", "--system-prompt-file", "C:\\Temp\\a b\\p.txt"],
      "win32",
      "C:\\npm\\claude.cmd",
    );
    expect(run.args).toEqual([
      "/d",
      "/s",
      "/c",
      '""C:\\npm\\claude.cmd" "-p" "--tools" "" "--system-prompt-file" "C:\\Temp\\a b\\p.txt""',
    ]);
    expect(run.options).toEqual({ windowsVerbatimArguments: true });
    expect(claudeCommand(["-p"], "win32", "C:\\claude\\claude.exe")).toEqual({
      command: "C:\\claude\\claude.exe",
      args: ["-p"],
      options: {},
    });
    expect(claudeCommand(["-p"], "linux", "/usr/bin/claude").command).toBe("/usr/bin/claude");
  });
});

describe("the chat's instructions", () => {
  it("are the same in the desktop app as in the helper", () => {
    // The desktop app builds them in (src-tauri/src/claude.rs); this is where they're written.
    const desktop = join(__dirname, "..", "apps", "desktop", "src-tauri", "src", "chat-system-prompt.txt");
    expect(readFileSync(desktop, "utf8")).toBe(CHAT_SYSTEM_PROMPT);
  });
});

/** A stand-in for an OpenAI-compatible model server (Ollama and the like), answering each request with `reply`. */
interface FakeModel {
  url: string;
  requests: { path: string; auth?: string | undefined; body: Record<string, unknown> | null }[];
  close: () => Promise<void>;
}

async function fakeModel(
  reply: (path: string, body: Record<string, unknown> | null) => { status?: number; type?: string; body: string },
): Promise<FakeModel> {
  const requests: FakeModel["requests"] = [];
  const read = (req: IncomingMessage) =>
    new Promise<string>((resolve) => {
      let data = "";
      req.on("data", (d) => {
        data += d;
      });
      req.on("end", () => resolve(data));
    });
  const server: Server = createServer(async (req, res) => {
    const text = await read(req);
    const body = text ? (JSON.parse(text) as Record<string, unknown>) : null;
    const path = req.url ?? "";
    requests.push({ path, auth: req.headers.authorization, body });
    const answer = reply(path, body);
    res.writeHead(answer.status ?? 200, { "content-type": answer.type ?? "application/json" });
    res.end(answer.body);
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address() as AddressInfo;
  return {
    url: `http://127.0.0.1:${port}/v1`,
    requests,
    close: () => new Promise((resolve) => server.close(() => resolve())),
  };
}

/** An answer streamed the OpenAI way: a server-sent event per chunk, usage last. */
function sse(chunks: object[]): { type: string; body: string } {
  return {
    type: "text/event-stream",
    body: `${[...chunks.map((c) => `data: ${JSON.stringify(c)}`), "data: [DONE]"].join("\n\n")}\n\n`,
  };
}
const piece = (delta: object) => ({ model: "qwen3:14b", choices: [{ index: 0, delta }] });

describe("open models", () => {
  // The helper never starts claude for an open model: one that fails the test if it does.
  const noClaude = () => fakeClaude("no-claude", "echo claude-was-started >&2; exit 1");

  it("checks the server has the model", async () => {
    const model = await fakeModel(() => ({
      body: JSON.stringify({ data: [{ id: "qwen3:latest" }, { id: "gemma3:12b" }] }),
    }));
    try {
      const provider = { kind: "open", baseUrl: `${model.url}/`, model: "qwen3", apiKey: "k1" };
      expect(await ask(noClaude(), { type: "ping", provider })).toEqual({
        ok: true,
        version: "4",
        claude: `qwen3 at ${new URL(model.url).host}`,
        model: "qwen3",
      });
      expect(model.requests[0]).toMatchObject({ path: "/v1/models", auth: "Bearer k1" });
      expect(await ask(noClaude(), { type: "ping", provider: { ...provider, model: "llama3.3" } })).toEqual({
        ok: false,
        error: `${new URL(model.url).host} has no model called llama3.3. It has: qwen3:latest, gemma3:12b`,
      });
    } finally {
      await model.close();
    }
  });

  it("says when nothing answers at the address", async () => {
    const model = await fakeModel(() => ({ body: "{}" }));
    await model.close();
    expect(await ask(noClaude(), { type: "ping", provider: { kind: "open", baseUrl: model.url, model: "m" } })).toEqual(
      {
        ok: false,
        error: `Couldn't reach the open model at ${model.url}. Is it running?`,
      },
    );
  });

  it("improves a draft with the same instructions, and reports tokens without a price", async () => {
    const model = await fakeModel(() =>
      sse([
        piece({ content: "The Save button " }),
        piece({ content: "does nothing." }),
        { usage: { prompt_tokens: 120, completion_tokens: 8 } },
      ]),
    );
    try {
      const reply = await ask(noClaude(), {
        type: "improve",
        text: "save broken",
        provider: { kind: "open", baseUrl: model.url, model: "qwen3:14b" },
      });
      expect(reply).toMatchObject({
        ok: true,
        text: "The Save button does nothing.",
        usage: { inputTokens: 120, outputTokens: 8, costUsd: null, model: "qwen3:14b" },
      });
      const body = model.requests[0]?.body as {
        model: string;
        stream: boolean;
        messages: { role: string; content: string }[];
      };
      expect(model.requests[0]?.path).toBe("/v1/chat/completions");
      expect(model.requests[0]?.auth).toBeUndefined();
      expect(body.model).toBe("qwen3:14b");
      expect(body.stream).toBe(true);
      expect(body.messages[0]?.content).toContain("Output only the finished comment");
      expect(body.messages[1]).toEqual({ role: "user", content: "<draft>\nsave broken\n</draft>" });
    } finally {
      await model.close();
    }
  });

  it("chats with the earlier turns, streams the answer without its thinking, and names no Claude session", async () => {
    const model = await fakeModel(() =>
      sse([
        piece({ content: "<think>The user " }),
        piece({ content: "wants...</think>\n\n" }),
        piece({ content: "Hello" }),
        piece({ content: " again." }),
      ]),
    );
    try {
      const messages = await askAll(noClaude(), {
        type: "chat",
        stream: true,
        message: "And now?",
        context: "<thread/>",
        sessionId: "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b",
        history: [
          { role: "assistant", text: "orphan" },
          { role: "user", text: "Hi", context: "<page/>" },
          { role: "assistant", text: "Hello." },
          { role: "system", text: "ignored" },
        ],
        provider: { kind: "open", baseUrl: model.url, model: "qwen3:14b" },
      });
      expect(messages[0]).toEqual({ type: "thinking" });
      expect(messages[1]).toEqual({ type: "delta", text: "Hello again." });
      expect(messages[2]).toMatchObject({ ok: true, text: "Hello again." });
      // Not the Claude Code session it came with: Claude Code, later, starts afresh from the history.
      expect((messages[2] as { sessionId: string }).sessionId).toMatch(/^open-[0-9a-f-]{36}$/);
      const sent =
        (model.requests[0]?.body as { messages: { role: string; content: string }[] } | undefined)?.messages ?? [];
      expect(sent[0]?.content).toMatch(/^You are the assistant inside Pinmeld/);
      expect(sent.slice(1)).toEqual([
        { role: "user", content: "<attached>\n<page/>\n</attached>\n<message>\nHi\n</message>" },
        { role: "assistant", content: "Hello." },
        { role: "user", content: "<attached>\n<thread/>\n</attached>\n<message>\nAnd now?\n</message>" },
      ]);
    } finally {
      await model.close();
    }
  });

  it("passes on the server's error", async () => {
    const model = await fakeModel(() => ({
      status: 404,
      body: JSON.stringify({ error: { message: 'model "nope" not found, try pulling it first' } }),
    }));
    try {
      expect(
        await ask(noClaude(), {
          type: "chat",
          message: "Hi",
          provider: { kind: "open", baseUrl: model.url, model: "nope" },
        }),
      ).toEqual({ ok: false, error: 'model "nope" not found, try pulling it first' });
    } finally {
      await model.close();
    }
  });

  it("checks the settings", () => {
    expect(openProvider({ kind: "open", baseUrl: "ftp://x", model: "m" })).toMatch(/http/);
    expect(openProvider({ kind: "open", baseUrl: "localhost", model: "m" })).toMatch(/web address/);
    expect(openProvider({ kind: "open", baseUrl: "http://h/v1", model: " " })).toMatch(/Name the model/);
    expect(openProvider({ kind: "open", baseUrl: " http://h:1/v1/?x#y ", model: "m", apiKey: " " })).toEqual({
      baseUrl: "http://h:1/v1",
      model: "m",
      apiKey: null,
    });
  });

  it("hides a reasoning model's thinking, even while its tag is still being written", () => {
    const push = thinkFilter();
    expect(push("<thi")).toEqual({ added: "", thinking: false, visible: "" });
    expect(push("<think>hmm")).toEqual({ added: "", thinking: true, visible: "" });
    expect(push("<think>hmm</think>\nAnswer")).toEqual({ added: "Answer", thinking: false, visible: "Answer" });
    expect(thinkFilter()("No thinking")).toMatchObject({ added: "No thinking" });
  });
});

describe("Claude Code picking up a chat begun elsewhere", () => {
  it("starts a new session with the earlier turns as a transcript", async () => {
    const seen = join(dir, "pickup");
    const claude = fakeClaude(
      "pickup",
      `cat > ${seen}.in; printf '%s\\n' "$@" > ${seen}.args; echo '{"type":"result","is_error":false,"result":"Sure."}'`,
    );
    const reply = await ask(
      claude,
      {
        type: "chat",
        message: "Go on",
        sessionId: "open-0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b",
        history: [
          { role: "user", text: "Hi", context: "<page/>" },
          { role: "assistant", text: "Hello." },
        ],
      },
      { PINMELD_CLAUDE_CHAT_DIR: join(dir, "chat-dir") },
    );
    expect(reply).toMatchObject({ ok: true, text: "Sure." });
    expect(readFileSync(`${seen}.in`, "utf8")).toBe(
      [
        "<earlier_conversation>",
        "<attached>\n<page/>\n</attached>\n<message>\nHi\n</message>",
        "<answer>\nHello.\n</answer>",
        "</earlier_conversation>",
        "<message>\nGo on\n</message>",
      ].join("\n"),
    );
    const args = readFileSync(`${seen}.args`, "utf8").split("\n");
    expect(args).not.toContain("--resume");
    expect(args[args.indexOf("--session-id") + 1]).toMatch(/^[0-9a-f-]{36}$/);
  });
});
