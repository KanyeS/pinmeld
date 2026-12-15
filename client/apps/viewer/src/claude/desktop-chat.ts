import type { AnnotationDetailResponse, AssistantInfo } from "@pinmeld/api";
import {
  type ChatProgress,
  type ChatReply,
  chatStore,
  EMPTY_CHAT,
  parseChat,
  parsePastChats,
  type Stored,
  serverChat,
} from "@pinmeld/claude";
import { desktopHost } from "@pinmeld/docs/host";
import { useEffect, useState, useSyncExternalStore } from "react";

/**
 * The viewer's AI chat (the chat itself is @pinmeld/claude), with one of two models:
 *  - local, in the desktop app only: the model picked in the launcher (Claude Code on this computer, or an open model
 *    such as one in Ollama), which the app runs for the window's server (the claude_chat command) once the person has
 *    allowed that server in the launcher;
 *  - server: the model the server's administrator set up (/api/assistant/chat), in a browser too.
 * The chat and its History are kept in this computer's storage, apart for each server: every server's window shares
 * the desktop app's origin.
 */

const PREFIX = "pinmeld.claude.";
const server = () => desktopHost()?.serverOrigin ?? location.origin;
const CHAT_KEY = () => `${PREFIX}chat:${server()}`;
const PAST_KEY = () => `${PREFIX}past:${server()}`;
/** Whether the panel is open, the same on every page and for every server. */
const OPEN_KEY = `${PREFIX}open`;
/** In the desktop app: which model this server's chat uses, "local" or "server". */
const BACKEND_KEY = () => `${PREFIX}backend:${server()}`;

export type Backend = "local" | "server";

/** The model the chat uses: in a browser always the server's; in the desktop app the one picked (local by default). */
export function backend(): Backend {
  if (!desktopHost()) return "server";
  return localStorage.getItem(BACKEND_KEY()) === "server" ? "server" : "local";
}

export function setBackend(next: Backend): void {
  localStorage.setItem(BACKEND_KEY(), next);
  changed();
}

/** A signed-in POST to this server, answered as it comes (the server's model streams). */
const viewerPost = (path: string, body: unknown) =>
  fetch(path, {
    method: "POST",
    credentials: "same-origin",
    headers: { "Content-Type": "application/json", "X-Pinmeld-Csrf": "1" },
    body: JSON.stringify(body),
  });

const EMPTY: Stored = { chat: EMPTY_CHAT, past: [] };
const listeners = new Set<() => void>();
let snapshot: Stored | null = null;

function json(key: string): unknown {
  try {
    return JSON.parse(localStorage.getItem(key) ?? "null");
  } catch {
    return null;
  }
}

function read(): Stored {
  if (typeof localStorage === "undefined") return EMPTY;
  return { chat: parseChat(json(CHAT_KEY())), past: parsePastChats(json(PAST_KEY())) };
}

function changed(): void {
  snapshot = null;
  for (const l of listeners) l();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

// Another window of the same server (or another server's, for the panel's open state).
if (typeof window !== "undefined") {
  window.addEventListener("storage", (e) => {
    if (e.key?.startsWith(PREFIX)) changed();
  });
}

/** Saves, and when storage is full drops the oldest half of History to make room. */
function put(key: string, value: unknown): void {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch (error) {
    const past = parsePastChats(json(PAST_KEY()));
    if (past.length === 0) throw error;
    localStorage.setItem(PAST_KEY(), JSON.stringify(past.slice(0, Math.floor(past.length / 2))));
    localStorage.setItem(key, JSON.stringify(value));
  }
}

export const claude = chatStore({
  load: async () => read(),
  save: async ({ chat, past }) => {
    if (past) put(PAST_KEY(), past);
    if (chat) put(CHAT_KEY(), chat);
    changed();
  },
  talk: async (request, onProgress) => {
    if (backend() === "server") return serverChat(viewerPost, request, onProgress);
    const { Channel, invoke } = await import("@tauri-apps/api/core");
    const progress = new Channel<ChatProgress>();
    progress.onmessage = onProgress;
    return invoke<ChatReply>("claude_chat", { request, onProgress: progress });
  },
});

/** The chat and History as stored now, kept up to date. */
export function useClaudeChat(): Stored {
  return useSyncExternalStore(subscribe, () => {
    snapshot ??= read();
    return snapshot;
  });
}

/** Whether the person has the panel open (Layout shows it only where a model is offered: see chatOffered). */
export function useClaudeOpen(): boolean {
  return useSyncExternalStore(subscribe, () => localStorage.getItem(OPEN_KEY) === "1");
}

/** Where the chat is offered at all: the desktop app (its own models), or a server with a model of its own. */
export function chatOffered(server: AssistantInfo | null | undefined): boolean {
  return !!desktopHost() || !!server;
}

export function useBackend(): Backend {
  return useSyncExternalStore(subscribe, backend);
}

export function setClaudeOpen(open: boolean): void {
  localStorage.setItem(OPEN_KEY, open ? "1" : "0");
  changed();
}

export const toggleClaude = () => setClaudeOpen(localStorage.getItem(OPEN_KEY) !== "1");

/** The desktop app's own model for this server: the one picked in the launcher. */
export interface ClaudeStatus {
  /** The person allowed this server to use it (in the launcher). */
  allowed: boolean;
  /** Ready: Claude Code's version, or the open model and where it runs; null when it can't be used (see error). */
  installed: string | null;
  /** Why the open model can't be used, if it can't. */
  error?: string | null;
  /** "claude" (Claude Code) or "open" (an open model). Missing from apps before open models: Claude Code. */
  kind?: "claude" | "open";
  /** What it's called ("Claude", "Qwen3") and where it runs. */
  name?: string;
  where?: string;
}

/** The desktop app's model as last checked (by the panel, or once for its name): null until then, and in a browser. */
let lastStatus: ClaudeStatus | null = null;
let statusAsked = false;

/** The desktop app's model's name and kind, checked once, without checking again on every page. */
export function useLastStatus(): ClaudeStatus | null {
  useEffect(() => {
    if (!desktopHost() || statusAsked) return;
    statusAsked = true;
    void import("@tauri-apps/api/core").then(async ({ invoke }) => {
      lastStatus = await invoke<ClaudeStatus>("claude_status").catch(() => null);
      changed();
    });
  }, []);
  return useSyncExternalStore(subscribe, () => lastStatus);
}

/** Whether this server may use the desktop app's model and it's ready; null while checking. Follows the launcher. */
export function useClaudeStatus(): { status: ClaudeStatus | null; recheck: () => void } {
  const [status, setStatus] = useState<ClaudeStatus | null>(null);
  const [round, setRound] = useState(0);
  // biome-ignore lint/correctness/useExhaustiveDependencies: checks again each round (the launcher's switch, "Check again")
  useEffect(() => {
    if (!desktopHost()) return;
    let gone = false;
    let stop: (() => void) | undefined;
    void Promise.all([import("@tauri-apps/api/core"), import("@tauri-apps/api/event")]).then(
      async ([{ invoke }, { listen }]) => {
        const unlisten = await listen("pinmeld://claude-changed", () => setRound((r) => r + 1));
        if (gone) return unlisten();
        stop = unlisten;
        const now = await invoke<ClaudeStatus>("claude_status").catch(() => null);
        lastStatus = now;
        changed();
        if (!gone) setStatus(now);
      },
    );
    return () => {
      gone = true;
      stop?.();
    };
  }, [round]);
  return { status, recheck: () => setRound((r) => r + 1) };
}

/** Asks the person, in the launcher, to let this server use Claude Code. */
export async function askToAllow(): Promise<void> {
  const { invoke } = await import("@tauri-apps/api/core");
  await invoke("claude_request");
}

/** "Ask Claude" on a comment: attaches its thread and opens the panel. */
export async function askClaudeAbout(c: AnnotationDetailResponse): Promise<void> {
  setClaudeOpen(true);
  await claude.attachThread({ commentId: c.id, label: threadLabel(c) }, threadContext(c));
}

const attr = (value: unknown) => String(value ?? "").replace(/["<>\n]/g, " ");
const tag = (name: string, value: string | undefined, attrs = "") =>
  value?.trim() ? `<${name}${attrs}>\n${value.trim()}\n</${name}>` : "";

/** A comment's thread, as the extension attaches it: the comment, its replies, and where it is on its page. */
export function threadContext(c: AnnotationDetailResponse): string {
  const author = (a: { displayName: string }) => attr(a.displayName || "Someone");
  return [
    `<thread id="${attr(c.id)}" number="0" status="${attr(c.status)}">`,
    tag("comment", c.body, ` author="${author(c.author)}" at="${attr(c.createdAt)}"`),
    ...c.replies.map((r) => tag("reply", r.body, ` author="${author(r.author)}" at="${attr(r.createdAt)}"`)),
    "</thread>",
    "<page>",
    tag("url", c.pageUrl),
    tag("project", c.projectName),
    c.context && tag("element", `selector: ${c.context.selector}`),
    c.context && tag("element_html", c.context.elementHtml.slice(0, 4000)),
    "</page>",
  ]
    .filter(Boolean)
    .join("\n");
}

/** The chip for a thread: who wrote it and the start of what it says. */
export function threadLabel(c: AnnotationDetailResponse): string {
  const text = c.body.replace(/\s+/g, " ").trim();
  const start = text.length > 48 ? `${text.slice(0, 47)}…` : text;
  return `${c.author.displayName || "Someone"}${start ? `: ${start}` : ""}`;
}
