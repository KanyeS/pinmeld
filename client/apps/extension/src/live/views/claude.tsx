/** @jsxImportSource preact */

import {
  attachedThreads,
  type ChatAction,
  type ChatMessage,
  type ClaudeChat,
  EMPTY_CHAT,
  isPending,
  type PastChat,
  parseChat,
  parsePastChats,
} from "@pinmeld/claude";
import type { ComponentChild } from "preact";
import { CLAUDE_CHAT, CLAUDE_CHATS } from "../../lib/claude-chat";
import type { Assistant } from "../assistant";
import { call, messageOf } from "../call";
import { pageContext } from "../claude-context";
import type { PanelContext } from "../context";
import { plural, timeAgo } from "../format";
import { icon } from "../icons";
import { pageForImprove } from "../improve-context";
import { usageText } from "./improve";

/**
 * The panel's Claude tab: the chat with Claude Code on this computer (lib/claude-chat.ts). The chat is kept in the
 * extension's storage, so this view follows it from there: it's the same on every page and in every tab, and an answer
 * that arrives after a page moved on shows on the next one.
 *
 * Claude's proposals (a reply, resolving) show as cards; the panel carries one out, as the person, only when they
 * press its button. Everything Claude wrote is rendered as text, never parsed as HTML.
 */

export interface ClaudeHost {
  ctx: PanelContext;
  /** The helper is on and answered last time (popup → Settings). */
  enabled(): boolean;
  /** The model picked (popup → Settings). */
  assistant(): Assistant;
}

const QUICK_PROMPTS = ["Summarise this thread", "Suggest a reply", "What might be causing this?"];

export class ClaudeView {
  readonly #host: ClaudeHost;
  #chat: ClaudeChat = EMPTY_CHAT;
  #past: PastChat[] = [];
  /** Showing History instead of the chat. */
  #history = false;
  #text = "";
  #error = "";
  /** Redraws while a turn is pending, so a lost one turns into "Try again". */
  #tick = 0;

  constructor(host: ClaudeHost) {
    this.#host = host;
    void chrome.storage.local
      .get([CLAUDE_CHAT, CLAUDE_CHATS])
      .then((stored) => {
        this.#past = parsePastChats(stored[CLAUDE_CHATS]);
        this.#follow(stored[CLAUDE_CHAT]);
      })
      .catch(() => undefined);
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area !== "local") return;
      if (changes[CLAUDE_CHATS]) this.#past = parsePastChats(changes[CLAUDE_CHATS].newValue);
      if (changes[CLAUDE_CHAT]) this.#follow(changes[CLAUDE_CHAT].newValue);
      else if (changes[CLAUDE_CHATS]) this.#host.ctx.render();
    });
  }

  #follow(value: unknown): void {
    this.#chat = parseChat(value);
    window.clearTimeout(this.#tick);
    if (this.#chat.pendingSince !== null) {
      this.#tick = window.setTimeout(() => this.#host.ctx.render(), 30_000);
    }
    this.#host.ctx.render();
  }

  /** "Ask Claude" on a comment: attach its thread (a new chat unless this one already has it). */
  async attach(commentId: string, label: string, context: string): Promise<void> {
    try {
      await call({ type: "live.claudeAttach", commentId, label, context });
      this.#error = "";
      this.#history = false;
    } catch (error) {
      this.#error = messageOf(error);
    }
    this.#host.ctx.render();
  }

  parts(): ComponentChild {
    if (!this.#host.enabled()) return setUp();
    if (this.#history) return this.#historyList();
    const chat = this.#chat;
    const pending = isPending(chat);
    const lost = chat.pendingSince !== null && !pending;
    const ai = this.#host.assistant();
    const empty = chat.messages.length === 0;
    return (
      <div className="claude">
        <div className="claude-log">
          {empty && chat.attaching.length === 0 && (
            <p className="muted claude-empty">
              Ask about this page, or press <strong>Ask {ai.name}</strong> on a comment to bring its thread here.{" "}
              {ai.claude
                ? "Claude Code runs on this computer, on your own Claude plan."
                : `The model is ${ai.where}; Pinmeld's server never sees the chat.`}
            </p>
          )}
          {attachedThreads(chat).length > 0 && (
            <div className="claude-chips">
              {attachedThreads(chat).map((a) => (
                <button
                  key={a.commentId}
                  type="button"
                  className="claude-chip"
                  title="Show this comment on the page"
                  disabled={!this.#host.ctx.annotation(a.commentId)}
                  onClick={() => this.#host.ctx.showOnPage(a.commentId)}
                >
                  {a.label}
                </button>
              ))}
            </div>
          )}
          {chat.messages.map((m) => this.#message(m))}
          {empty && chat.attaching.length > 0 && !pending && (
            <div className="row claude-quick">
              {QUICK_PROMPTS.map((q) => (
                <button key={q} type="button" onClick={() => void this.#send(q)}>
                  {q}
                </button>
              ))}
            </div>
          )}
          {pending && chat.streaming && (
            <div className="claude-says" aria-live="polite">
              <div className="claude-text streaming">{chat.streaming}</div>
            </div>
          )}
          {pending && !chat.streaming && (
            <p className="claude-thinking" role="status">
              <span className="spinner" aria-hidden="true" />{" "}
              {chat.thinking ? `${ai.name} is thinking…` : `Asking ${ai.name}…`}
            </p>
          )}
          {(chat.error || lost) && (
            <p className="error" role="alert">
              {chat.error ?? `${ai.name} didn't answer.`}{" "}
              <button type="button" className="link" onClick={() => void this.#run({ type: "live.claudeRetry" })}>
                Try again
              </button>
            </p>
          )}
          {this.#error && (
            <p className="error" role="alert">
              {this.#error}
            </p>
          )}
        </div>
        {this.#composer(pending)}
      </div>
    );
  }

  #message(m: ChatMessage): ComponentChild {
    if (m.role === "you") {
      return (
        <div key={m.id} className="claude-you">
          {m.text}
        </div>
      );
    }
    return (
      <div key={m.id} className="claude-says">
        <div className="claude-text">{m.text}</div>
        {(m.actions ?? []).map((a, i) => this.#action(m.id, i, a))}
      </div>
    );
  }

  #action(messageId: string, index: number, a: ChatAction): ComponentChild {
    const n = this.#host.ctx.labelOf(a.commentId);
    const which = n > 0 ? `#${n}` : "the thread";
    const name = this.#host.assistant().name;
    const title =
      a.kind === "reply" ? `${name} suggests replying to ${which} as you` : `${name} suggests resolving ${which}`;
    const key = `${messageId}:${index}`;
    if (a.state !== "proposed") {
      return (
        <p key={key} className="muted claude-done">
          {a.state === "done" ? (a.kind === "reply" ? `Replied to ${which}.` : `Resolved ${which}.`) : "Skipped."}
        </p>
      );
    }
    return (
      <div key={key} className="claude-action">
        <strong>{title}</strong>
        {a.kind === "reply" && <div className="claude-draft">{a.text}</div>}
        <div className="row">
          <button
            type="button"
            className="primary"
            disabled={this.#host.ctx.busy}
            onClick={() => this.#carryOut(messageId, index, a)}
          >
            {a.kind === "reply" ? "Post reply" : "Resolve"}
          </button>
          <button
            type="button"
            className="link"
            onClick={() => void this.#run({ type: "live.claudeAction", messageId, index, state: "skipped" })}
          >
            Skip
          </button>
        </div>
      </div>
    );
  }

  /** Posts the reply or resolves the comment, as the person, then marks the card done. */
  #carryOut(messageId: string, index: number, a: ChatAction): void {
    const annotation = this.#host.ctx.annotation(a.commentId);
    if (a.kind === "resolve" && !annotation) {
      this.#error = "Open the page this comment is on to resolve it.";
      this.#host.ctx.render();
      return;
    }
    this.#host.ctx.mutate(async () => {
      if (a.kind === "reply") await call({ type: "live.reply", annotationId: a.commentId, body: a.text, via: true });
      else if (annotation) {
        await call({ type: "live.update", id: annotation.id, version: annotation.version, status: "Resolved" });
      }
      await call({ type: "live.claudeAction", messageId, index, state: "done" });
    });
  }

  #composer(pending: boolean): ComponentChild {
    const last = [...this.#chat.messages].reverse().find((m) => m.role === "claude");
    const send = () => void this.#send(this.#text);
    const ai = this.#host.assistant();
    return (
      <div className="claude-compose">
        <div className="claude-input">
          <textarea
            rows={1}
            aria-label={`Message ${ai.name}`}
            placeholder={this.#chat.messages.length ? "Ask a follow-up…" : `Ask ${ai.name}…`}
            value={this.#text}
            onInput={(e) => {
              this.#text = (e.currentTarget as HTMLTextAreaElement).value;
            }}
            onKeyDown={(e) => {
              if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
                e.preventDefault();
                send();
              }
            }}
          />
          <button type="button" className="claude-send svg" aria-label="Send" disabled={pending} onClick={send}>
            {icon("send")}
          </button>
        </div>
        <div className="row claude-foot">
          <span className="muted">
            {ai.where}
            {last?.usage ? ` · ${usageText(last.usage)}` : ""}
            {this.#chat.messages.length > 0 ? ` · ${plural(this.#chat.messages.length, "message")}` : ""}
          </span>
          {this.#past.length > 0 && (
            <button
              type="button"
              className="link"
              onClick={() => {
                this.#history = true;
                this.#host.ctx.render();
              }}
            >
              History
            </button>
          )}
          {(this.#chat.messages.length > 0 || this.#chat.attaching.length > 0) && (
            <button
              type="button"
              className="link"
              disabled={pending}
              onClick={() => {
                this.#text = "";
                void this.#run({ type: "live.claudeNew" });
              }}
            >
              New chat
            </button>
          )}
        </div>
      </div>
    );
  }

  /** Earlier chats, newest first: open one (the current chat takes its place) or delete it. */
  #historyList(): ComponentChild {
    const back = () => {
      this.#history = false;
      this.#host.ctx.render();
    };
    return (
      <div className="claude">
        <div className="row claude-history-head">
          <strong>Earlier chats</strong>
          <button type="button" className="link" onClick={back}>
            Back to the chat
          </button>
        </div>
        <ul className="claude-log claude-history">
          {this.#past.map((p) => (
            <li key={p.id}>
              <button
                type="button"
                className="claude-history-open"
                disabled={isPending(this.#chat)}
                onClick={() => {
                  back();
                  void this.#run({ type: "live.claudeOpen", id: p.id });
                }}
              >
                <span className="claude-history-title">{p.title}</span>
                <span className="muted">
                  {timeAgo(new Date(p.updatedAt).toISOString())} · {plural(p.chat.messages.length, "message")}
                </span>
              </button>
              <button
                type="button"
                className="link danger"
                onClick={() => void this.#run({ type: "live.claudeDelete", id: p.id })}
              >
                Delete
              </button>
            </li>
          ))}
          {this.#past.length === 0 && <li className="muted">No earlier chats.</li>}
        </ul>
        {this.#error && (
          <p className="error" role="alert">
            {this.#error}
          </p>
        )}
      </div>
    );
  }

  async #send(text: string): Promise<void> {
    if (!text.trim() || isPending(this.#chat)) return;
    const typed = this.#text;
    this.#text = "";
    this.#error = "";
    this.#host.ctx.render();
    try {
      await call({ type: "live.claudeSend", text, page: pageContext(location.href, pageForImprove(null)) });
    } catch (error) {
      // Not sent: give the text back to finish or send again.
      if (!this.#text) this.#text = typed || text;
      this.#error = messageOf(error);
      this.#host.ctx.render();
    }
  }

  async #run(request: Parameters<typeof call>[0]): Promise<void> {
    try {
      await call(request);
      this.#error = "";
    } catch (error) {
      this.#error = messageOf(error);
    }
    this.#host.ctx.render();
  }
}

/** Before the helper is set up: what the tab is for, and the way to set it up. */
function setUp(): ComponentChild {
  return (
    <div className="claude claude-setup">
      <p>
        <strong>Chat with AI about comments and pages.</strong> It runs on this computer, with Claude Code on your own
        Claude plan or an open model you choose (such as one in Ollama or LM Studio); Pinmeld's server never sees the
        chat.
      </p>
      <p className="muted">
        It needs Pinmeld's small helper, the same one the Improve button uses. Then turn it on in the Pinmeld popup,
        under Settings.
      </p>
      <div className="row">
        <button
          type="button"
          className="primary"
          onClick={() => void call({ type: "live.improveSetup" }).catch(() => undefined)}
        >
          Set it up
        </button>
      </div>
    </div>
  );
}
