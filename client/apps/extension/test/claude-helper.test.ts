import { afterEach, describe, expect, it, vi } from "vitest";
import { HOST, helperEnabled, helperOffered, helperStatus, improveDraft } from "../src/lib/claude-helper";
import { HANDLED_REQUEST_TYPES, handleLive } from "../src/lib/live";

/**
 * A browser with the local Claude helper in some state: setting, permission, and what the helper answers; and a
 * Pinmeld server, with its own model or not, that answers what `server` says.
 */
function browser(o: {
  on: boolean;
  permission: boolean;
  host?: (message: { type: string }) => unknown;
  settings?: Record<string, unknown>;
  serverModel?: { name: string; model: string } | null;
  server?: (path: string, body: unknown) => Response;
}) {
  const stored: Record<string, unknown> = {
    ...o.settings,
    claudeImprove: o.on,
    serverUrl: "https://pinmeld.example",
    tokens: { accessToken: "a", refreshToken: null, expiresAt: Date.now() + 3_600_000 },
  };
  const sendNativeMessage = vi.fn(async (_host: string, message: { type: string }) => {
    if (!o.host) throw new Error("Specified native messaging host not found.");
    return o.host(message);
  });
  vi.stubGlobal("chrome", {
    runtime: { sendNativeMessage },
    permissions: { contains: vi.fn(async () => o.permission) },
    storage: {
      local: {
        get: vi.fn(async (keys: string | string[]) =>
          Object.fromEntries(
            (Array.isArray(keys) ? keys : [keys]).filter((k) => k in stored).map((k) => [k, stored[k]]),
          ),
        ),
        set: vi.fn(async (values: Record<string, unknown>) => void Object.assign(stored, values)),
      },
    },
  });
  const fetch = vi.fn(async (url: URL | string, init?: RequestInit) => {
    const path = new URL(String(url)).pathname;
    if (path === "/api/features")
      return Response.json({ assistant: o.serverModel ?? null }, { headers: { "content-type": "application/json" } });
    const body = init?.body ? JSON.parse(new TextDecoder().decode(init.body as ArrayBuffer)) : null;
    return o.server?.(path, body) ?? new Response(null, { status: 404 });
  });
  vi.stubGlobal("fetch", fetch);
  return { stored, sendNativeMessage, fetch };
}

const CLAUDE = { kind: "claude", name: "Claude", openModel: null, serverModel: null };

afterEach(() => vi.unstubAllGlobals());

describe("local Claude helper", () => {
  it("is off until the person turns it on and allows it", async () => {
    browser({ on: false, permission: true, host: () => ({ ok: true }) });
    expect(await helperStatus()).toEqual({ ...CLAUDE, enabled: false, permission: true, ready: false, error: null });
    expect(await helperEnabled()).toBe(false);
    await expect(improveDraft({ text: "broken" })).rejects.toThrow("turned off");
  });

  it("says when the permission was taken away", async () => {
    browser({ on: true, permission: false });
    const status = await helperStatus();
    expect(status.ready).toBe(false);
    expect(status.ready === false && status.error).toContain("no longer has permission");
  });

  it("says how to install the helper when the browser can't find it", async () => {
    browser({ on: true, permission: true });
    const status = await helperStatus();
    expect(status.ready === false && status.error).toContain("isn't set up on this computer");
    expect(await helperEnabled()).toBe(false);
  });

  it("is ready once the helper answers, and rewrites drafts through it", async () => {
    const { sendNativeMessage } = browser({
      on: true,
      permission: true,
      host: (m) =>
        m.type === "ping"
          ? { ok: true, version: "1", claude: "2.1 (Claude Code)" }
          : {
              ok: true,
              text: "Better.",
              usage: { inputTokens: 9, outputTokens: 3, costUsd: 0.01, model: "m", durationMs: 5 },
            },
    });
    expect(await helperStatus()).toEqual({
      ...CLAUDE,
      enabled: true,
      permission: true,
      ready: true,
      claude: "2.1 (Claude Code)",
    });
    expect(await helperEnabled()).toBe(true);
    const page = {
      title: "Settings",
      outline: ["a", "b"],
      element: { tag: "p", selector: "p", text: "x".repeat(5000) },
    };
    expect(await improveDraft({ text: "bad", url: "https://site.example/", page })).toEqual({
      text: "Better.",
      usage: { inputTokens: 9, outputTokens: 3, costUsd: 0.01, model: "m", durationMs: 5 },
    });
    const [host, message] = sendNativeMessage.mock.calls[1] ?? [];
    expect(host).toBe(HOST);
    expect(message).toMatchObject({ type: "improve", text: "bad", url: "https://site.example/" });
    // Every field of the page is capped before it leaves for the helper.
    const sent = (message as unknown as { page: { title: string; outline: string[]; element: { text: string } } }).page;
    expect(sent).toMatchObject({ title: "Settings", outline: ["a", "b"] });
    expect(sent.element.text).toHaveLength(3000);
  });

  it("sends an open model's settings with every request, and needs a helper that knows them", async () => {
    const openModel = { baseUrl: "http://localhost:11434/v1", model: "qwen3:14b", apiKey: "" };
    const old = browser({
      on: true,
      permission: true,
      settings: { assistant: "open", openModel },
      host: () => ({ ok: true, version: "3", claude: "2.1 (Claude Code)" }),
    });
    // An older helper would quietly use Claude Code instead.
    const outdated = await helperStatus();
    expect(outdated.ready === false && outdated.error).toContain("out of date");
    expect(old.sendNativeMessage.mock.calls[0]?.[1]).toEqual({
      type: "ping",
      provider: { kind: "open", baseUrl: "http://localhost:11434/v1", model: "qwen3:14b" },
    });

    const { sendNativeMessage } = browser({
      on: true,
      permission: true,
      settings: { assistant: "open", openModel },
      host: (m) =>
        m.type === "ping"
          ? { ok: true, version: "4", claude: "qwen3:14b at localhost:11434" }
          : { ok: true, text: "Better." },
    });
    expect(await helperStatus()).toMatchObject({ kind: "open", name: "Qwen3", ready: true });
    await improveDraft({ text: "bad" });
    expect(sendNativeMessage.mock.calls[1]?.[1]).toMatchObject({ type: "improve", provider: { model: "qwen3:14b" } });
  });

  it("uses the server's model without any helper", async () => {
    const serverModel = { name: "Qwen3", model: "qwen3:14b" };
    const { sendNativeMessage, fetch } = browser({
      on: true,
      permission: false,
      settings: { assistant: "server" },
      serverModel,
      server: (path, body) =>
        path === "/api/assistant/improve"
          ? Response.json({ text: `Better: ${(body as { text: string }).text}`, usage: null })
          : new Response(null, { status: 404 }),
    });
    expect(await helperStatus()).toEqual({
      kind: "server",
      name: "Qwen3",
      openModel: null,
      serverModel,
      enabled: true,
      permission: true,
      ready: true,
      claude: "qwen3:14b on pinmeld.example",
    });
    expect(await helperEnabled()).toBe(true);
    expect(await improveDraft({ text: "bad" })).toEqual({ text: "Better: bad", usage: null });
    expect(sendNativeMessage).not.toHaveBeenCalled();
    expect(fetch).toHaveBeenCalledWith(new URL("https://pinmeld.example/api/assistant/improve"), expect.anything());

    // The administrator took it away: off, and said so.
    browser({ on: true, permission: false, settings: { assistant: "server" }, serverModel: null });
    const gone = await helperStatus();
    expect(gone.ready === false && gone.error).toContain("no AI model");
  });

  it("passes on what went wrong in the helper", async () => {
    browser({
      on: true,
      permission: true,
      host: (m) => (m.type === "ping" ? { ok: true } : { ok: false, error: "Not logged in" }),
    });
    await helperStatus();
    await expect(improveDraft({ text: "bad" })).rejects.toThrow("Not logged in");
  });

  it("opens the setup page in a tab when the comment box's link asks", async () => {
    browser({ on: false, permission: false });
    const create = vi.fn(async () => ({}));
    (globalThis.chrome as unknown as { tabs: unknown; runtime: Record<string, unknown> }).tabs = { create };
    (globalThis.chrome as unknown as { runtime: Record<string, unknown> }).runtime.getURL = (p: string) =>
      `chrome-extension://x/${p}`;
    expect(await handleLive({ type: "live.improveSetup" }, "https://site.example/a")).toBeNull();
    expect(create).toHaveBeenCalledWith({ url: "chrome-extension://x/improve.html" });
  });

  it("is only offered where the browser can run the helper (Chromium builds ask for nativeMessaging)", () => {
    browser({ on: false, permission: false });
    const runtime = (globalThis.chrome as unknown as { runtime: Record<string, unknown> }).runtime;
    runtime.getManifest = () => ({ optional_permissions: ["desktopCapture", "nativeMessaging"] });
    expect(helperOffered()).toBe(true);
    runtime.getManifest = () => ({});
    expect(helperOffered()).toBe(false);
  });

  it("is a live request pages can make, only about their own page", async () => {
    expect(HANDLED_REQUEST_TYPES).toContain("live.improve");
    browser({ on: true, permission: true, host: () => ({ ok: true, text: "Better." }) });
    await helperStatus();
    await expect(
      handleLive({ type: "live.improve", url: "https://other.example/", text: "x" }, "https://site.example/a"),
    ).rejects.toThrow("Wrong page.");
    expect(
      await handleLive({ type: "live.improve", url: "https://site.example/b", text: "x" }, "https://site.example/a"),
    ).toEqual({ text: "Better.", usage: null });
  });
});
