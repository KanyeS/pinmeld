/**
 * Pinmeld's chat with Claude Code on the person's own computer, as the browser extension (through its local helper) and
 * the desktop app (which starts Claude Code itself) both keep it: one current chat and a History of earlier ones,
 * with threads attached, answers streamed in, and Claude's proposals (replies, resolving) for the person to carry out.
 * Claude can't change anything itself. Where the chat is kept and how it reaches Claude Code is up to each (ChatPlace).
 */

import { asNumber, asObject, asString, parseJson, readJson } from "@pinmeld/json";

/** What a turn used, as Claude Code or the model's server reports it. */
export interface ChatUsage {
  inputTokens: number;
  outputTokens: number;
  /** At API list prices; on a Claude plan it counts towards the plan's limits instead. Null for open models. */
  costUsd: number | null;
  model: string | null;
  durationMs: number | null;
}

/** What's attached to a chat: a comment thread, by its id, with a short label for its chip. */
export interface ChatAttachment {
  commentId: string;
  label: string;
}

export interface ChatAction {
  kind: "reply" | "resolve";
  commentId: string;
  /** The reply's text; empty for a resolve. */
  text: string;
  state: "proposed" | "done" | "skipped";
}

export interface ChatMessage {
  id: string;
  role: "you" | "claude";
  text: string;
  /** On the person's messages: the threads that went with it. */
  attached?: ChatAttachment[];
  /** What was attached, as sent: kept so a failed turn can be sent again. */
  context?: string | undefined;
  actions?: ChatAction[];
  usage?: ChatUsage | null;
}

export interface ClaudeChat {
  /** The chat's own id (empty in chats from before History), to tell chats apart. */
  id: string;
  /** When it last changed (ms). */
  updatedAt: number;
  /** Claude Code's session, once the first turn is answered. */
  sessionId: string | null;
  messages: ChatMessage[];
  /** Attached and not yet sent: they go with the next message. */
  attaching: (ChatAttachment & { context: string })[];
  /** When the turn being answered was sent (ms), or null. */
  pendingSince: number | null;
  /** While a turn is answered: the answer so far, as Claude writes it, and whether Claude is still thinking first. */
  streaming: string | null;
  thinking: boolean;
  error: string | null;
}

/** A chat kept in History. */
export interface PastChat {
  id: string;
  title: string;
  updatedAt: number;
  chat: ClaudeChat;
}

export const EMPTY_CHAT: ClaudeChat = {
  id: "",
  updatedAt: 0,
  sessionId: null,
  messages: [],
  attaching: [],
  pendingSince: null,
  streaming: null,
  thinking: false,
  error: null,
};

/** A turn not answered after this long was lost (the app or browser stopped while it waited): it can be sent again. */
export const PENDING_LOST_MS = 200_000;
const MAX_MESSAGES = 100;
const MAX_MESSAGE = 10_000;
const MAX_CONTEXT = 40_000;
const MAX_ATTACHMENTS = 5;
const MAX_ACTIONS = 3;
const MAX_PAST_CHATS = 20;
/** The most of a chat's earlier turns sent with each message, in characters: the newest are kept. */
export const MAX_HISTORY = 100_000;
/** How often a streamed answer is written to storage, which every open page follows. */
const STREAM_WRITE_MS = 250;

/** The stored chat, if it's one (anything else is treated as no chat). */
export function parseChat(value: unknown): ClaudeChat {
  const c = value as Partial<ClaudeChat> | null | undefined;
  if (!c || typeof c !== "object" || !Array.isArray(c.messages)) return EMPTY_CHAT;
  return {
    id: typeof c.id === "string" ? c.id : "",
    updatedAt: typeof c.updatedAt === "number" ? c.updatedAt : 0,
    sessionId: typeof c.sessionId === "string" ? c.sessionId : null,
    messages: c.messages,
    attaching: Array.isArray(c.attaching) ? c.attaching : [],
    pendingSince: typeof c.pendingSince === "number" ? c.pendingSince : null,
    streaming: typeof c.streaming === "string" ? c.streaming : null,
    thinking: c.thinking === true,
    error: typeof c.error === "string" ? c.error : null,
  };
}

/** The stored History, if it's one. */
export function parsePastChats(value: unknown): PastChat[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap((p: Partial<PastChat> | null) =>
    p && typeof p.id === "string" && typeof p.title === "string"
      ? [{ id: p.id, title: p.title, updatedAt: Number(p.updatedAt) || 0, chat: parseChat(p.chat) }]
      : [],
  );
}

/** A chat's name in History: what it began with. */
export function chatTitle(chat: ClaudeChat): string {
  const first = chat.messages.find((m) => m.role === "you");
  const text = (first?.attached?.[0]?.label ?? first?.text ?? "").replace(/\s+/g, " ").trim();
  return text.length > 60 ? `${text.slice(0, 59)}…` : text || "Chat";
}

/** What a streamed answer shows while it's written: without a proposal tag Claude has started but not finished. */
export function streamingText(text: string): string {
  const open = text.indexOf("<pinmeld-action");
  return (open >= 0 ? text.slice(0, open) : text).replace(/<[a-z-]*$/, "").trimEnd();
}

/** Whether a turn is being answered now (not one that was lost). */
export function isPending(chat: ClaudeChat, now = Date.now()): boolean {
  return chat.pendingSince !== null && now - chat.pendingSince < PENDING_LOST_MS;
}

/** Every thread attached to the chat so far, sent or not. */
export function attachedThreads(chat: ClaudeChat): ChatAttachment[] {
  const all = [...chat.messages.flatMap((m) => m.attached ?? []), ...chat.attaching];
  return all.filter((a, i) => all.findIndex((b) => b.commentId === a.commentId) === i);
}

// The body stops at the next tag (opening or closing), so an answer full of unclosed tags is still read in one pass.
const ACTION =
  /<pinmeld-action\s+kind="(reply|resolve)"\s+comment="([^"]*)"\s*>((?:(?!<\/?pinmeld-action)[\s\S])*)<\/pinmeld-action>/g;

/**
 * Claude's answer as shown: its text without the proposed actions, and the actions, kept only for threads attached
 * to this chat (Claude can't act on anything else) and at most a few.
 */
export function parseAnswer(text: string, attached: string[]): { text: string; actions: ChatAction[] } {
  const actions: ChatAction[] = [];
  const rest = text.replace(ACTION, (_, kind: "reply" | "resolve", commentId: string, body: string) => {
    const reply = body.trim();
    if (attached.includes(commentId) && actions.length < MAX_ACTIONS && (kind === "resolve" || reply)) {
      actions.push({ kind, commentId, text: kind === "reply" ? reply : "", state: "proposed" });
    }
    return "";
  });
  return { text: rest.replace(/\n{3,}/g, "\n\n").trim(), actions };
}

const newId = () => crypto.randomUUID();

/** An answer as the model wrote it: its text, then its proposals in their tags. */
function asWritten(m: ChatMessage): string {
  const tags = (m.actions ?? []).map(
    (a) => `<pinmeld-action kind="${a.kind}" comment="${a.commentId}">${a.text}</pinmeld-action>`,
  );
  return [m.text, ...tags].filter(Boolean).join("\n");
}

/** The chat's turns before `before` (a message's id), newest kept, as sent with it. */
export function historyBefore(chat: ClaudeChat, before: string): ChatTurn[] {
  const end = chat.messages.findIndex((m) => m.id === before);
  const earlier = end < 0 ? chat.messages : chat.messages.slice(0, end);
  const turns: ChatTurn[] = [];
  let size = 0;
  for (const m of [...earlier].reverse()) {
    const turn: ChatTurn =
      m.role === "you"
        ? { role: "user", text: m.text, ...(m.context ? { context: m.context } : {}) }
        : { role: "assistant", text: asWritten(m) };
    size += turn.text.length + (turn.context?.length ?? 0);
    if (size > MAX_HISTORY) break;
    turns.unshift(turn);
  }
  // An answer whose question didn't fit goes too: some APIs refuse a conversation the assistant begins.
  while (turns[0]?.role === "assistant") turns.shift();
  return turns;
}

/** A new, empty chat. */
export function freshChat(): ClaudeChat {
  return { ...EMPTY_CHAT, id: newId(), updatedAt: Date.now() };
}

/** History with `chat` added at the top, if anything was said in it. */
export function archived(past: PastChat[], chat: ClaudeChat): PastChat[] {
  if (chat.messages.length === 0) return past;
  const id = chat.id || newId();
  const entry = { id, title: chatTitle(chat), updatedAt: chat.updatedAt || Date.now(), chat: { ...chat, id } };
  return [entry, ...past.filter((p) => p.id !== id)].slice(0, MAX_PAST_CHATS);
}

/* ------------------------------------------------------------------ the store */

/** The chat and History, as kept. */
export interface Stored {
  chat: ClaudeChat;
  past: PastChat[];
}

/** An earlier turn of the chat, as sent with the next: what the person said (and attached), or the answer. */
export interface ChatTurn {
  role: "user" | "assistant";
  text: string;
  context?: string;
}

/** One turn as sent to the model. */
export interface ChatRequest {
  /**
   * Claude Code's session, to continue (open models have none: their id only says the chat has begun). Without one
   * Claude Code can resume, the history is the conversation so far.
   */
  sessionId: string | null;
  message: string;
  /** What's attached (threads, the page) with this message, as text. */
  context?: string;
  /** The turns before this one, oldest first, as many as fit in MAX_HISTORY characters. */
  history?: ChatTurn[];
}

export interface ChatReply {
  text: string;
  sessionId: string;
  usage: ChatUsage | null;
}

/** What a streamed turn reports before its answer: Claude is thinking, or more of the answer's text. */
export type ChatProgress = { type: "thinking" } | { type: "delta"; text: string };

/** Where a chat lives and how it reaches Claude Code: the extension's storage and helper, or the desktop app. */
export interface ChatPlace {
  load(): Promise<Stored>;
  /** Saves what changed: the chat, History, or both. */
  save(changed: Partial<Stored>): Promise<void>;
  talk(request: ChatRequest, onProgress: (progress: ChatProgress) => void): Promise<ChatReply>;
}

export type ChatStore = ReturnType<typeof chatStore>;

/**
 * The chat's changes: attaching threads, sending and retrying turns (streamed into the chat as Claude writes),
 * History, and carrying out proposals. Changes run one at a time, each on what's stored now.
 */
export function chatStore(place: ChatPlace) {
  let queue: Promise<unknown> = Promise.resolve();

  /**
   * Changes the stored chat (and History), one change at a time. `update` returns what changed, or null for nothing.
   * The chat's updatedAt follows each change to it.
   */
  function changeAll(update: (s: Stored) => Partial<Stored> | null): Promise<ClaudeChat> {
    const next = queue.then(async () => {
      const before = await place.load();
      const after = update(before);
      if (!after) return before.chat;
      const chat = after.chat && { ...after.chat, updatedAt: Date.now() };
      await place.save({ ...(chat ? { chat } : {}), ...(after.past ? { past: after.past } : {}) });
      return chat ?? before.chat;
    });
    queue = next.catch(() => undefined);
    return next;
  }

  /** Changes the current chat only. */
  function change(update: (chat: ClaudeChat) => ClaudeChat | null): Promise<ClaudeChat> {
    return changeAll(({ chat }) => {
      const after = update(chat);
      return after && { chat: after };
    });
  }

  /**
   * Attaches a thread ("Ask Claude" on a comment). Already part of this chat: nothing changes. Otherwise a new chat
   * starts with it, unless the current one hasn't been sent anything yet.
   */
  async function attachThread(attachment: ChatAttachment, context: string): Promise<void> {
    const item = { ...attachment, context: context.slice(0, MAX_CONTEXT) };
    await changeAll(({ chat, past }) => {
      if (attachedThreads(chat).some((a) => a.commentId === attachment.commentId)) return null;
      if (isPending(chat)) throw new Error("Claude is still answering. Try again in a moment.");
      if (chat.messages.length === 0) {
        return {
          chat: { ...chat, id: chat.id || newId(), attaching: [...chat.attaching, item].slice(-MAX_ATTACHMENTS) },
        };
      }
      return { chat: { ...freshChat(), attaching: [item] }, past: archived(past, chat) };
    });
  }

  /** Starts a new chat; the current one goes to History. */
  async function newChat(): Promise<void> {
    await changeAll(({ chat, past }) => {
      if (isPending(chat)) throw new Error("Claude is still answering.");
      return { chat: freshChat(), past: archived(past, chat) };
    });
  }

  /** Opens a chat from History; the current one takes its place there. */
  async function openChat(id: string): Promise<void> {
    await changeAll(({ chat, past }) => {
      const picked = past.find((p) => p.id === id);
      if (!picked) throw new Error("That chat is gone.");
      if (isPending(chat)) throw new Error("Claude is still answering.");
      const rest = past.filter((p) => p.id !== id);
      return {
        chat: { ...picked.chat, id, pendingSince: null, streaming: null, thinking: false },
        past: archived(rest, chat),
      };
    });
  }

  /** Deletes a chat from History. */
  async function deleteChat(id: string): Promise<void> {
    await changeAll(({ past }) => ({ past: past.filter((p) => p.id !== id) }));
  }

  /** Marks a proposed action as carried out or skipped. */
  async function settleAction(messageId: string, index: number, state: "done" | "skipped"): Promise<void> {
    await change((chat) => ({
      ...chat,
      messages: chat.messages.map((m) =>
        m.id === messageId && m.actions?.[index]
          ? { ...m, actions: m.actions.map((a, i) => (i === index ? { ...a, state } : a)) }
          : m,
      ),
    }));
  }

  /**
   * Sends a message with whatever is attached, then writes Claude's answer (or what went wrong) into the chat. `page`:
   * the page it was sent from, as text; it goes with a chat's first message, when no thread brought a page with it.
   */
  async function sendMessage(text: string, page?: string): Promise<void> {
    const message = text.trim().slice(0, MAX_MESSAGE);
    if (!message) throw new Error("Write a message first.");
    let sent: ChatMessage | null = null;
    const chat = await change((c) => {
      if (isPending(c)) throw new Error("Claude is still answering.");
      const first = c.messages.length === 0 && c.attaching.length === 0;
      const context = [...c.attaching.map((a) => a.context), first ? (page ?? "") : ""]
        .filter(Boolean)
        .join("\n")
        .slice(0, MAX_CONTEXT);
      sent = {
        id: newId(),
        role: "you",
        text: message,
        ...(c.attaching.length ? { attached: c.attaching.map(({ commentId, label }) => ({ commentId, label })) } : {}),
        ...(context ? { context } : {}),
      };
      return {
        ...c,
        id: c.id || newId(),
        messages: [...c.messages, sent].slice(-MAX_MESSAGES),
        attaching: [],
        pendingSince: Date.now(),
        streaming: null,
        thinking: false,
        error: null,
      };
    });
    await answer(chat, sent!);
  }

  /** The last turn failed or was lost: send it again. */
  async function retry(): Promise<void> {
    let last: ChatMessage | null = null;
    const chat = await change((c) => {
      if (isPending(c)) throw new Error("Claude is still answering.");
      const m = c.messages.at(-1);
      if (m?.role !== "you") return null;
      last = m;
      return { ...c, pendingSince: Date.now(), streaming: null, thinking: false, error: null };
    });
    if (last) await answer(chat, last);
  }

  async function answer(chat: ClaudeChat, sent: ChatMessage): Promise<void> {
    try {
      // The earlier turns go too: an open model keeps no session, and Claude Code starts from them when it can't
      // resume one (a chat begun with another model, or never answered).
      const reply = await place.talk(
        {
          sessionId: chat.sessionId,
          message: sent.text,
          ...(sent.context ? { context: sent.context } : {}),
          history: historyBefore(chat, sent.id),
        },
        streamInto(sent.id),
      );
      await change((c) => {
        // A new chat was started meanwhile: this answer belongs to the old one.
        if (!c.messages.some((m) => m.id === sent.id)) return null;
        const { text, actions } = parseAnswer(
          reply.text,
          attachedThreads(c).map((a) => a.commentId),
        );
        const said: ChatMessage = {
          id: newId(),
          role: "claude",
          text,
          ...(actions.length ? { actions } : {}),
          usage: reply.usage,
        };
        return {
          ...c,
          sessionId: reply.sessionId,
          messages: [...c.messages, said].slice(-MAX_MESSAGES),
          pendingSince: null,
          streaming: null,
          thinking: false,
          error: null,
        };
      });
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      await change((c) =>
        c.messages.some((m) => m.id === sent.id)
          ? {
              ...c,
              pendingSince: null,
              streaming: null,
              thinking: false,
              error: message,
              // The saved session can't be continued: the next turn starts a new one with everything attached.
              sessionId: /can't be continued/.test(message) ? null : c.sessionId,
            }
          : null,
      );
    }
  }

  /**
   * Writes a streamed answer into the chat as it comes, a few times a second, while the turn that asked (`sentId`) is
   * still the chat's last.
   */
  function streamInto(sentId: string): (progress: ChatProgress) => void {
    let text = "";
    let thinking = false;
    let scheduled = false;
    const write = () => {
      scheduled = false;
      const shown = streamingText(text);
      void change((c) =>
        c.pendingSince !== null && c.messages.at(-1)?.id === sentId
          ? { ...c, streaming: shown || null, thinking: thinking && !shown }
          : null,
      ).catch(() => undefined);
    };
    return (progress) => {
      if (progress.type === "thinking") thinking = true;
      else text += progress.text;
      if (scheduled) return;
      scheduled = true;
      setTimeout(write, STREAM_WRITE_MS);
    };
  }

  return { attachThread, newChat, openChat, deleteChat, settleAction, sendMessage, retry };
}

/** A turn's usage, in a line: "Sonnet 4.6 · 1,234 tokens · ≈$0.01 at API prices · 3.2 s". */
export function usageText(u: ChatUsage): string {
  const parts: string[] = [];
  const model = modelName(u.model);
  if (model) parts.push(model);
  parts.push(`${(u.inputTokens + u.outputTokens).toLocaleString("en")} tokens`);
  if (u.costUsd !== null) parts.push(`≈$${u.costUsd < 0.01 ? "<0.01" : u.costUsd.toFixed(2)} at API prices`);
  if (u.durationMs !== null) parts.push(`${(u.durationMs / 1000).toFixed(1)} s`);
  return parts.join(" · ");
}

/** claude-sonnet-4-6 → Sonnet 4.6; anything else as it is. */
function modelName(model: string | null): string | null {
  if (!model) return null;
  const known = /^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?:-|$)/.exec(model);
  if (!known?.[1]) return model;
  return `${known[1].charAt(0).toUpperCase()}${known[1].slice(1)} ${known[2]}${known[3] ? `.${known[3]}` : ""}`;
}

/**
 * What the assistant is called where people see it (the chat tab, "via …" on a reply it drafted): Claude, or a short
 * form of an open model's name, its last path part without its tag: "qwen3:14b" → "Qwen3",
 * "meta-llama/Llama-3.3-70B-Instruct" → "Llama-3.3-70B-Instruct". Only letters, digits and . _ + - are kept (no
 * spaces), as the server allows for "via". Null or "claude": Claude.
 */
export function assistantName(model: string | null | undefined): string {
  if (!model || model === "claude") return "Claude";
  const last = model.split("/").filter(Boolean).at(-1) ?? "";
  const name = (last.split(":")[0] ?? "")
    .replace(/[^A-Za-z0-9._+-]/g, "")
    .replace(/^[^A-Za-z0-9]+/, "")
    .slice(0, 40);
  return name ? `${name.charAt(0).toUpperCase()}${name.slice(1)}` : "The model";
}

/* ------------------------------------------------------------------ the server's model */

/** Sends a request to the Pinmeld server, signed in (the extension's token, or the viewer's session). */
export type ServerPost = (path: string, body: unknown) => Promise<Response>;

/** The server's own message for a refused request (a problem's title), or its status. */
async function problemOf(response: Response): Promise<string> {
  const body = asObject(await readJson(response));
  const first = Object.values(asObject(body.errors)).flat()[0];
  if (typeof first === "string") return first;
  if (typeof body.title === "string" && body.title) return body.title;
  return `The server answered ${response.status}.`;
}

/** A turn's usage as the server sent it; null when it's missing or isn't one. */
function readUsage(value: unknown): ChatUsage | null {
  const u = asObject(value);
  const inputTokens = asNumber(u.inputTokens);
  const outputTokens = asNumber(u.outputTokens);
  if (inputTokens === undefined || outputTokens === undefined) return null;
  return {
    inputTokens,
    outputTokens,
    costUsd: asNumber(u.costUsd) ?? null,
    model: asString(u.model) ?? null,
    durationMs: asNumber(u.durationMs) ?? null,
  };
}

/** Server-sent events, as they arrive: each event's name and its data, parsed. */
export async function* serverSentEvents(response: Response): AsyncGenerator<{ event: string; data: unknown }> {
  const reader = response.body?.getReader();
  if (!reader) return;
  const decoder = new TextDecoder();
  let pending = "";
  const parse = (block: string) => {
    let event = "message";
    const data: string[] = [];
    for (const line of block.split(/\r?\n/)) {
      if (line.startsWith("event:")) event = line.slice(6).trim();
      else if (line.startsWith("data:")) data.push(line.slice(5).replace(/^ /, ""));
    }
    if (data.length === 0) return null;
    return { event, data: parseJson(data.join("\n")) ?? data.join("\n") };
  };
  for (;;) {
    const { done, value } = await reader.read();
    pending += decoder.decode(value, { stream: !done });
    const blocks = pending.split(/\r?\n\r?\n/);
    pending = done ? "" : (blocks.pop() ?? "");
    for (const block of blocks) {
      const parsed = block.trim() ? parse(block) : null;
      if (parsed) yield parsed;
    }
    if (done) return;
  }
}

/**
 * One chat turn with the server's model (POST /api/assistant/chat), streamed: thinking, then the answer's text as it's
 * written. The server keeps no chats, so the earlier turns go with each one; the id only says the chat has begun (it's
 * never a Claude Code session's, so Claude Code, picking the chat up later, starts afresh from the history).
 */
export async function serverChat(
  post: ServerPost,
  request: ChatRequest,
  onProgress: (progress: ChatProgress) => void,
): Promise<ChatReply> {
  const response = await post("/api/assistant/chat", {
    message: request.message,
    ...(request.context ? { context: request.context } : {}),
    history: request.history ?? [],
  });
  if (!response.ok) throw new Error(await problemOf(response));
  for await (const { event, data } of serverSentEvents(response)) {
    const d = asObject(data);
    if (event === "thinking") onProgress({ type: "thinking" });
    else if (event === "delta" && typeof d.text === "string") onProgress({ type: "delta", text: d.text });
    else if (event === "error")
      throw new Error(typeof d.message === "string" ? d.message : "The model couldn't answer.");
    else if (event === "done" && typeof d.text === "string") {
      const sessionId = request.sessionId?.startsWith("server-") ? request.sessionId : `server-${crypto.randomUUID()}`;
      return { text: d.text, sessionId, usage: readUsage(d.usage) };
    }
  }
  throw new Error("The server's model stopped without answering.");
}

/** Rewrites a comment draft with the server's model (POST /api/assistant/improve). */
export async function serverImprove(
  post: ServerPost,
  request: { text: string; url?: string | undefined; page?: unknown },
): Promise<{ text: string; usage: ChatUsage | null }> {
  const response = await post("/api/assistant/improve", request);
  if (!response.ok) throw new Error(await problemOf(response));
  const body = asObject(await readJson(response));
  if (typeof body.text !== "string" || !body.text) throw new Error("The model returned an empty comment.");
  return { text: body.text, usage: readUsage(body.usage) };
}
