import {
  attachedThreads,
  type ChatAction,
  type ChatMessage,
  type ClaudeChat,
  isPending,
  type PastChat,
  usageText,
} from "@pinmeld/claude";
import { isDesktop } from "@pinmeld/docs/host";
import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQueryClient } from "@tanstack/react-query";
import { ArrowUp, Sparkles, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { useMe } from "@/lib/me";
import { Link } from "@/lib/router";
import {
  askToAllow,
  type Backend,
  type ClaudeStatus,
  claude,
  setBackend,
  setClaudeOpen,
  useBackend,
  useClaudeChat,
  useClaudeStatus,
  useLastStatus,
} from "./desktop-chat";

/**
 * The AI panel, docked on the right of every page while it's open: a chat (desktop-chat.ts) with the desktop app's own
 * model (Claude Code or an open model, picked in its launcher) or the server's (set up by an administrator), with
 * comment threads attached by "Ask …". The model's proposals (a reply, resolving) show as cards that the person
 * carries out, as themselves; everything it wrote is shown as text.
 */

/** The model the chat is with, as the panel names it. */
interface Assistant {
  name: string;
  where: string;
  /** Claude Code, on the person's own Claude plan. */
  claude: boolean;
  /** It runs on this computer, so the server never sees the chat. */
  local: boolean;
}

/** A model's name as the server takes it for "via" (CreateReplyRequest.ViaPattern). */
const VIA = /^[A-Za-z0-9][A-Za-z0-9._+-]{0,39}$/;

/** What the viewer's AI is called: the server's model in a browser, the picked one in the desktop app. */
export function useAssistantName(): string {
  const { me } = useMe();
  const status = useLastStatus();
  const using = useBackend();
  const server = me.features.assistant;
  if (server && (using === "server" || !isDesktop())) return server.name;
  return status?.name ?? "Claude";
}

function assistantOf(
  using: Backend,
  status: ClaudeStatus | null,
  server: { name: string; model: string } | null,
): Assistant {
  if (using === "server") {
    return {
      name: server?.name ?? "The server's model",
      where: `${server?.model ?? "Its model"} on this server`,
      claude: false,
      local: false,
    };
  }
  const claudeCode = (status?.kind ?? "claude") === "claude";
  return {
    name: status?.name ?? "Claude",
    where: status?.where ?? "Claude Code on this computer",
    claude: claudeCode,
    local: true,
  };
}

const QUICK_PROMPTS = ["Summarise this thread", "Suggest a reply", "What might be causing this?"];

const messageOf = (error: unknown) => (error instanceof Error ? error.message : String(error));
const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? "" : "s"}`;

export function ClaudePanel() {
  const { me } = useMe();
  const server = me.features.assistant ?? null;
  const { status, recheck } = useClaudeStatus();
  const chosen = useBackend();
  // A browser has only the server's model; the desktop app its own too, and the server's when there is one.
  const desktop = isDesktop();
  const using: Backend = !desktop || (chosen === "server" && server) ? "server" : "local";
  const ai = assistantOf(using, status, server);
  return (
    <aside
      aria-label={ai.name}
      className="sticky top-0 flex h-svh w-[400px] shrink-0 flex-col border-l bg-background text-sm"
    >
      <header className="flex items-center gap-2 border-b px-4 py-2.5">
        <Sparkles className="size-4 text-primary" />
        <strong className="font-heading">{ai.name}</strong>
        {desktop && server && (
          <div className="ml-2 flex rounded-md border p-0.5 text-xs">
            {(["local", "server"] as const).map((b) => (
              <button
                key={b}
                type="button"
                aria-pressed={using === b}
                className={cn(
                  "rounded px-2 py-0.5",
                  using === b ? "bg-accent text-foreground" : "text-muted-foreground",
                )}
                title={
                  b === "local"
                    ? "The model picked in Pinmeld's launcher, on this computer"
                    : `${server.model}, on this server`
                }
                onClick={() => setBackend(b)}
              >
                {b === "local" ? "This computer" : "Server"}
              </button>
            ))}
          </div>
        )}
        <Button
          variant="ghost"
          size="icon"
          className="ml-auto size-7"
          aria-label={`Close ${ai.name}`}
          title={desktop ? "Close (Ctrl+J)" : "Close"}
          onClick={() => setClaudeOpen(false)}
        >
          <X className="size-4" />
        </Button>
      </header>
      <PanelBody using={using} server={server} status={status} recheck={recheck} ai={ai} />
    </aside>
  );
}

function PanelBody({
  using,
  server,
  status,
  recheck,
  ai,
}: {
  using: Backend;
  server: { name: string; model: string } | null;
  status: ClaudeStatus | null;
  recheck: () => void;
  ai: Assistant;
}) {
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

  if (using === "server") {
    if (!server) return <NoModel />;
  } else if (!status) {
    return (
      <div className="flex items-center gap-2 p-4 text-muted-foreground">
        <Spinner /> Checking for {ai.claude ? "Claude Code" : "the model"}…
      </div>
    );
  } else if (!status.installed) {
    return <NotInstalled status={status} recheck={recheck} />;
  } else if (!status.allowed) {
    return <NotAllowed ai={ai} />;
  }
  if (history) {
    return <History past={past} chat={chat} close={() => setHistory(false)} run={run} error={error} />;
  }
  return (
    <Chat chat={chat} ai={ai} hasPast={past.length > 0} showHistory={() => setHistory(true)} run={run} error={error} />
  );
}

function Chat({
  chat,
  ai,
  hasPast,
  showHistory,
  run,
  error,
}: {
  chat: ClaudeChat;
  ai: Assistant;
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
            Ask anything, or press <strong>Ask {ai.name}</strong> on a comment to bring its thread here.{" "}
            {ai.claude
              ? "Claude Code runs on this computer, on your own Claude plan; the server never sees the chat."
              : ai.local
                ? `The model is ${ai.where}; the server never sees the chat.`
                : `It's ${ai.where}, set up by an administrator.`}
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
          <Message key={m.id} message={m} chat={chat} ai={ai} />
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
            <Spinner /> {chat.thinking ? `${ai.name} is thinking…` : `Asking ${ai.name}…`}
          </p>
        )}
        {(chat.error || lost) && (
          <p role="alert" className="text-destructive">
            {chat.error ?? `${ai.name} didn't answer.`}{" "}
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
            aria-label={`Message ${ai.name}`}
            placeholder={empty ? `Ask ${ai.name}…` : "Ask a follow-up…"}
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
            {ai.where}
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

function Message({ message: m, chat, ai }: { message: ChatMessage; chat: ClaudeChat; ai: Assistant }) {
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
        <ActionCard key={`${m.id}:${i}`} messageId={m.id} index={i} action={a} chat={chat} ai={ai} />
      ))}
    </div>
  );
}

/** A reply or resolve the model proposed, for the person to carry out (as themselves) or skip. */
function ActionCard({
  messageId,
  index,
  action: a,
  chat,
  ai,
}: {
  messageId: string;
  index: number;
  action: ChatAction;
  chat: ClaudeChat;
  ai: Assistant;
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
        const via = VIA.test(ai.name) ? { via: ai.name } : {};
        await api.post("/api/annotations/{annotationId}/replies", { ...path, body: { body: a.text, ...via } });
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
        {a.kind === "reply"
          ? `${ai.name} suggests replying to ${which} as you`
          : `${ai.name} suggests resolving ${which}`}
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

/** The desktop app's model can't be used: Claude Code isn't installed, or the open model doesn't answer. */
function NotInstalled({ status, recheck }: { status: ClaudeStatus; recheck: () => void }) {
  const open = status.kind === "open";
  return (
    <div className="flex flex-col gap-3 p-4">
      {open ? (
        <>
          <p>
            <strong>{status.name ?? "The open model"} isn't answering.</strong> {status.error}
          </p>
          <p className="text-muted-foreground">
            Start it (for Ollama: <code>ollama serve</code>, and <code>ollama pull</code> the model once), or pick
            another model in Pinmeld's own window, then check again.
          </p>
        </>
      ) : (
        <>
          <p>
            <strong>Chat with AI about comments.</strong> It runs on this computer, with Claude Code on your own Claude
            plan or an open model you pick in Pinmeld's own window; the server never sees the chat.
          </p>
          <p className="text-muted-foreground">
            Claude Code isn't installed here. Install it from claude.com/claude-code and sign in once in a terminal, or
            pick an open model (such as one in Ollama) in Pinmeld's own window. Then check again.
          </p>
        </>
      )}
      <div>
        <Button size="sm" variant="outline" onClick={recheck}>
          Check again
        </Button>
      </div>
    </div>
  );
}

/** A browser, and the server has no model: nothing to chat with here. */
function NoModel() {
  return (
    <div className="flex flex-col gap-3 p-4">
      <p>
        <strong>This server has no AI model.</strong> An administrator can set one up in Admin → AI model: an open model
        such as one in Ollama, or any server with an OpenAI-compatible API.
      </p>
      <p className="text-muted-foreground">
        Pinmeld's desktop app and browser extension can also chat with Claude Code or an open model on your own
        computer.
      </p>
    </div>
  );
}

function NotAllowed({ ai }: { ai: Assistant }) {
  const [asked, setAsked] = useState(false);
  return (
    <div className="flex flex-col gap-3 p-4">
      <p>
        <strong>Use {ai.name} with this server?</strong>{" "}
        {ai.claude ? "Claude Code runs on this computer with your own Claude plan." : `The model is ${ai.where}.`} It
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
          Allow {ai.name}…
        </Button>
      </div>
    </div>
  );
}
