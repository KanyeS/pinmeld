import {
  attachedThreads,
  type ChatAction,
  type ChatMessage,
  type ClaudeChat,
  isPending,
  type PastChat,
  usageText,
} from "@pinmeld/claude";
import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQueryClient } from "@tanstack/react-query";
import { ArrowUp, Sparkles, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { Link } from "@/lib/router";
import { askToAllow, claude, setClaudeOpen, useClaudeChat, useClaudeStatus } from "./desktop-chat";

/**
 * The desktop app's Claude panel, docked on the right of every page while it's open: a chat with Claude Code on this
 * computer (desktop-chat.ts), with comment threads attached by "Ask Claude". Claude's proposals (a reply, resolving)
 * show as cards that the person carries out, as themselves; everything Claude wrote is shown as text.
 */

const QUICK_PROMPTS = ["Summarise this thread", "Suggest a reply", "What might be causing this?"];

const messageOf = (error: unknown) => (error instanceof Error ? error.message : String(error));
const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? "" : "s"}`;

export function ClaudePanel() {
  const { status, recheck } = useClaudeStatus();
  const { chat, past } = useClaudeChat();
  const [history, setHistory] = useState(false);
  const [error, setError] = useState("");

  const run = async (action: () => Promise<unknown>) => {
    try {
      await action();
      setError("");
    } catch (e) {
      setError(messageOf(e));
    }
  };

  return (
    <aside
      aria-label="Claude"
      className="sticky top-0 flex h-svh w-[400px] shrink-0 flex-col border-l bg-background text-sm"
    >
      <header className="flex items-center gap-2 border-b px-4 py-2.5">
        <Sparkles className="size-4 text-primary" />
        <strong className="font-heading">Claude</strong>
        <Button
          variant="ghost"
          size="icon"
          className="ml-auto size-7"
          aria-label="Close Claude (Ctrl+J)"
          title="Close (Ctrl+J)"
          onClick={() => setClaudeOpen(false)}
        >
          <X className="size-4" />
        </Button>
      </header>
      {!status ? (
        <div className="flex items-center gap-2 p-4 text-muted-foreground">
          <Spinner /> Checking for Claude Code…
        </div>
      ) : !status.installed ? (
        <NotInstalled recheck={recheck} />
      ) : !status.allowed ? (
        <NotAllowed />
      ) : history ? (
        <History past={past} chat={chat} close={() => setHistory(false)} run={run} error={error} />
      ) : (
        <Chat chat={chat} hasPast={past.length > 0} showHistory={() => setHistory(true)} run={run} error={error} />
      )}
    </aside>
  );
}

function Chat({
  chat,
  hasPast,
  showHistory,
  run,
  error,
}: {
  chat: ClaudeChat;
  hasPast: boolean;
  showHistory: () => void;
  run: (action: () => Promise<unknown>) => Promise<void>;
  error: string;
}) {
  const [text, setText] = useState("");
  const [, setTick] = useState(0);
  const log = useRef<HTMLDivElement>(null);
  const pending = isPending(chat);
  // A turn that never came back (the window was reloaded mid-answer) turns into "Try again".
  const lost = chat.pendingSince !== null && !pending;
  const empty = chat.messages.length === 0;
  const threads = attachedThreads(chat);
  const last = [...chat.messages].reverse().find((m) => m.role === "claude");

  useEffect(() => {
    if (chat.pendingSince === null) return;
    const t = window.setTimeout(() => setTick((n) => n + 1), 30_000);
    return () => window.clearTimeout(t);
  });
  // Follows the answer as it comes in.
  // biome-ignore lint/correctness/useExhaustiveDependencies: scrolls when the chat changes
  useEffect(() => {
    log.current?.scrollTo({ top: log.current.scrollHeight });
  }, [chat.messages.length, chat.streaming, chat.attaching.length]);

  const send = async (message: string) => {
    if (!message.trim() || pending) return;
    setText("");
    try {
      await claude.sendMessage(message);
    } catch (e) {
      // Not sent: give the text back.
      setText((now) => now || message);
      await run(() => Promise.reject(e));
    }
  };

  return (
    <>
      <div ref={log} className="flex flex-1 flex-col gap-3 overflow-y-auto p-4">
        {empty && chat.attaching.length === 0 && (
          <p className="text-muted-foreground">
            Ask anything, or press <strong>Ask Claude</strong> on a comment to bring its thread here. Claude Code runs
            on this computer, on your own Claude plan; the server never sees the chat.
          </p>
        )}
        {threads.length > 0 && (
          <div className="flex flex-wrap gap-1.5">
            {threads.map((a) => (
              <Link
                key={a.commentId}
                to={`/comments/${a.commentId}`}
                className="max-w-full truncate rounded-full border bg-muted px-2.5 py-0.5 text-xs hover:bg-accent"
                title="Open this comment"
              >
                {a.label}
              </Link>
            ))}
          </div>
        )}
        {chat.messages.map((m) => (
          <Message key={m.id} message={m} chat={chat} />
        ))}
        {empty && chat.attaching.length > 0 && !pending && (
          <div className="flex flex-wrap gap-1.5">
            {QUICK_PROMPTS.map((q) => (
              <Button key={q} variant="outline" size="sm" onClick={() => void send(q)}>
                {q}
              </Button>
            ))}
          </div>
        )}
        {pending && chat.streaming && (
          <div aria-live="polite" className="whitespace-pre-wrap after:animate-pulse after:content-['▍']">
            {chat.streaming}
          </div>
        )}
        {pending && !chat.streaming && (
          <p role="status" className="flex items-center gap-2 text-muted-foreground">
            <Spinner /> {chat.thinking ? "Claude is thinking…" : "Asking Claude…"}
          </p>
        )}
        {(chat.error || lost) && (
          <p role="alert" className="text-destructive">
            {chat.error ?? "Claude didn't answer."}{" "}
            <button type="button" className="underline" onClick={() => void run(claude.retry)}>
              Try again
            </button>
          </p>
        )}
        {error && (
          <p role="alert" className="text-destructive">
            {error}
          </p>
        )}
      </div>
      <form
        className="border-t p-3"
        onSubmit={(e) => {
          e.preventDefault();
          void send(text);
        }}
      >
        <div className="flex items-end gap-2 rounded-xl border bg-background p-1.5 focus-within:ring-2 focus-within:ring-ring">
          <textarea
            rows={2}
            aria-label="Message Claude"
            placeholder={empty ? "Ask Claude…" : "Ask a follow-up…"}
            className="max-h-40 flex-1 resize-none bg-transparent px-1.5 py-1 outline-none"
            value={text}
            onChange={(e) => setText(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) {
                e.preventDefault();
                void send(text);
              }
            }}
          />
          <Button type="submit" size="icon" className="size-8 rounded-lg" aria-label="Send" disabled={pending}>
            <ArrowUp className="size-4" />
          </Button>
        </div>
        <div className="mt-2 flex items-center gap-3 text-xs text-muted-foreground">
          <span className="min-w-0 flex-1 truncate">
            Claude Code on this computer
            {last?.usage ? ` · ${usageText(last.usage)}` : ""}
          </span>
          {hasPast && (
            <button type="button" className="hover:text-foreground hover:underline" onClick={showHistory}>
              History
            </button>
          )}
          {(!empty || chat.attaching.length > 0) && (
            <button
              type="button"
              className="hover:text-foreground hover:underline disabled:opacity-50"
              disabled={pending}
              onClick={() => {
                setText("");
                void run(claude.newChat);
              }}
            >
              New chat
            </button>
          )}
        </div>
      </form>
    </>
  );
}

function Message({ message: m, chat }: { message: ChatMessage; chat: ClaudeChat }) {
  if (m.role === "you") {
    return (
      <div className="ml-8 self-end rounded-2xl rounded-br-sm bg-primary px-3 py-2 whitespace-pre-wrap text-primary-foreground">
        {m.text}
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-2">
      <div className="whitespace-pre-wrap">{m.text}</div>
      {(m.actions ?? []).map((a, i) => (
        <ActionCard key={`${m.id}:${i}`} messageId={m.id} index={i} action={a} chat={chat} />
      ))}
    </div>
  );
}

/** A reply or resolve Claude proposed, for the person to carry out (as themselves) or skip. */
function ActionCard({
  messageId,
  index,
  action: a,
  chat,
}: {
  messageId: string;
  index: number;
  action: ChatAction;
  chat: ClaudeChat;
}) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const label = attachedThreads(chat).find((t) => t.commentId === a.commentId)?.label;
  const which = label ? `“${label}”` : "the thread";

  if (a.state !== "proposed") {
    return (
      <p className="text-xs text-muted-foreground">
        {a.state === "done" ? (a.kind === "reply" ? `Replied to ${which}.` : `Resolved ${which}.`) : "Skipped."}
      </p>
    );
  }

  const carryOut = async () => {
    setBusy(true);
    try {
      const path = { params: { path: { annotationId: a.commentId } } };
      if (a.kind === "reply") {
        await api.post("/api/annotations/{annotationId}/replies", { ...path, body: { body: a.text, via: "Claude" } });
      } else {
        const now = await api.get("/api/annotations/{annotationId}", path);
        await api.patch("/api/annotations/{annotationId}", {
          ...path,
          body: { version: now.version ?? 1, status: "Resolved" },
        });
      }
      await queryClient.invalidateQueries({ queryKey: ["comments", a.commentId] });
      await claude.settleAction(messageId, index, "done");
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex flex-col gap-2 rounded-xl border bg-muted/40 p-3">
      <strong className="text-xs">
        {a.kind === "reply" ? `Claude suggests replying to ${which} as you` : `Claude suggests resolving ${which}`}
      </strong>
      {a.kind === "reply" && <div className="rounded-lg border bg-background p-2 whitespace-pre-wrap">{a.text}</div>}
      <div className="flex items-center gap-2">
        <Button size="sm" disabled={busy} onClick={() => void carryOut()}>
          {a.kind === "reply" ? "Post reply" : "Resolve"}
        </Button>
        <Button
          size="sm"
          variant="ghost"
          disabled={busy}
          onClick={() => void claude.settleAction(messageId, index, "skipped")}
        >
          Skip
        </Button>
        {error && (
          <span role="alert" className="text-xs text-destructive">
            {error}
          </span>
        )}
      </div>
    </div>
  );
}

/** Earlier chats, newest first: open one (the current chat takes its place) or delete it. */
function History({
  past,
  chat,
  close,
  run,
  error,
}: {
  past: PastChat[];
  chat: ClaudeChat;
  close: () => void;
  run: (action: () => Promise<unknown>) => Promise<void>;
  error: string;
}) {
  return (
    <div className="flex flex-1 flex-col overflow-y-auto p-4">
      <div className="mb-3 flex items-center">
        <strong>Earlier chats</strong>
        <button type="button" className="ml-auto text-muted-foreground hover:underline" onClick={close}>
          Back to the chat
        </button>
      </div>
      <ul className="flex flex-col gap-1">
        {past.map((p) => (
          <li key={p.id} className="flex items-center gap-2">
            <button
              type="button"
              className="flex min-w-0 flex-1 flex-col rounded-lg px-2 py-1.5 text-left hover:bg-accent disabled:opacity-50"
              disabled={isPending(chat)}
              onClick={() => {
                close();
                void run(() => claude.openChat(p.id));
              }}
            >
              <span className="truncate">{p.title}</span>
              <span className="text-xs text-muted-foreground">
                {timeAgo(new Date(p.updatedAt).toISOString())} · {plural(p.chat.messages.length, "message")}
              </span>
            </button>
            <button
              type="button"
              className="text-xs text-destructive hover:underline"
              onClick={() => void run(() => claude.deleteChat(p.id))}
            >
              Delete
            </button>
          </li>
        ))}
        {past.length === 0 && <li className="text-muted-foreground">No earlier chats.</li>}
      </ul>
      {error && (
        <p role="alert" className="mt-3 text-destructive">
          {error}
        </p>
      )}
    </div>
  );
}

function NotInstalled({ recheck }: { recheck: () => void }) {
  return (
    <div className="flex flex-col gap-3 p-4">
      <p>
        <strong>Chat with Claude about comments.</strong> It runs on Claude Code on this computer, with your own Claude
        plan; the server never sees the chat.
      </p>
      <p className="text-muted-foreground">
        Claude Code isn't installed here. Install it from claude.com/claude-code, sign in once in a terminal, then check
        again.
      </p>
      <div>
        <Button size="sm" variant="outline" onClick={recheck}>
          Check again
        </Button>
      </div>
    </div>
  );
}

function NotAllowed() {
  const [asked, setAsked] = useState(false);
  return (
    <div className="flex flex-col gap-3 p-4">
      <p>
        <strong>Use Claude with this server?</strong> Claude Code runs on this computer with your own Claude plan. It
        only sees what you send it, and it can't change anything: you post its suggestions yourself.
      </p>
      <p className={cn("text-muted-foreground", asked && "text-foreground")}>
        {asked
          ? "Allow it in the Pinmeld window that just opened."
          : "You allow it once for each server, in Pinmeld's own window."}
      </p>
      <div>
        <Button
          size="sm"
          onClick={() => {
            setAsked(true);
            void askToAllow().catch(() => setAsked(false));
          }}
        >
          Allow Claude…
        </Button>
      </div>
    </div>
  );
}
