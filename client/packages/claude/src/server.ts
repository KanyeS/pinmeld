import { asNumber, asObject, asString, parseJson, readJson } from "@pinmeld/json";
import type { ChatProgress, ChatReply, ChatRequest, ChatUsage } from "./chat";

/** Asking Claude through the Pinmeld server, which streams the answer back. */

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
