import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { useEffect, useState } from "react";
import { type HelperStatus, NATIVE_MESSAGING, pluginCommand, type ServerModel } from "@/lib/claude-helper";
import { type InstallerOs, installerFor } from "@/lib/helper-installers";
import { send } from "@/lib/messages";
import type { AssistantKind, OpenModel } from "@/lib/settings";
import { ErrorText } from "./parts";

/**
 * Turns the AI assistant (the Improve button in the comment box, and the panel's chat tab) on or off, and picks its
 * model: Claude Code on this computer (the person's own Claude plan), or an open model on a server they choose
 * (Ollama, LM Studio...). Both go through a small helper, set up once: with Pinmeld's Claude Code plugin, or an
 * installer downloaded here.
 */
export function ClaudeImprove({ serverUrl }: { serverUrl: string }) {
  const [status, setStatus] = useState<HelperStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const check = async (request: Parameters<typeof send>[0]) => {
    setBusy(true);
    setError("");
    try {
      setStatus((await send(request)) as HelperStatus);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  // biome-ignore lint/correctness/useExhaustiveDependencies: check once, when the popup opens
  useEffect(() => void check({ type: "claudeStatus" }), []);

  const toggle = async () => {
    const on = !status?.enabled;
    // Nothing set up on this computer yet, and the server has a model: start with that one, which needs nothing.
    if (on && status?.kind === "claude" && !status.permission && status.serverModel) {
      await check({ type: "setAssistant", kind: "server" });
      await check({ type: "setClaudeImprove", on });
      return;
    }
    // The permission request has to come first, inside the click. The server's model needs no helper, so none.
    if (on && status?.kind !== "server" && !(await chrome.permissions.request(NATIVE_MESSAGING))) {
      setError("Pinmeld needs permission to talk to the helper on this computer.");
      return;
    }
    await check({ type: "setClaudeImprove", on });
  };

  const enabled = status?.enabled ?? false;
  const kind = status?.kind ?? "claude";
  return (
    <div className="flex flex-col gap-1.5 rounded-lg border p-2 text-xs">
      <Button
        size="sm"
        variant={enabled ? "secondary" : "outline"}
        disabled={status === null || busy}
        onClick={() => void toggle()}
      >
        {busy ? "Checking…" : enabled ? "Turn off the AI assistant" : "Turn on the AI assistant"}
      </Button>
      <p className="text-muted-foreground">
        Adds Improve to the comment box, which turns a rough draft into a clear comment, and a chat tab to the panel for
        asking about comments and pages. {privacy(status)}
      </p>
      {status?.enabled && (
        <ModelPicker
          kind={kind}
          saved={status.openModel}
          server={status.serverModel}
          busy={busy}
          pick={async (request) => {
            // Moving from the server's model to one on this computer needs the helper's permission, inside the click.
            if (request.type === "setAssistant" && request.kind !== "server" && !status.permission) {
              if (!(await chrome.permissions.request(NATIVE_MESSAGING))) {
                setError("Pinmeld needs permission to talk to the helper on this computer.");
                return;
              }
            }
            await check(request);
          }}
        />
      )}
      {status?.enabled && status.ready && <p>Ready{status.claude ? ` (${status.claude})` : ""}.</p>}
      {status?.enabled && !status.ready && (
        <>
          <p className="text-destructive">{status.error ?? "The helper isn't set up yet."}</p>
          {status.permission && kind !== "server" && <SetUp serverUrl={serverUrl} kind={kind} />}
          {status.permission && (
            <Button size="sm" variant="outline" disabled={busy} onClick={() => void check({ type: "claudeStatus" })}>
              Check again
            </Button>
          )}
        </>
      )}
      <ErrorText>{error}</ErrorText>
    </div>
  );
}

/** Where the draft and the page's text go, with the model picked. */
function privacy(status: HelperStatus | null): string {
  if (status?.kind === "server") {
    return "It uses the AI model your Pinmeld server's administrator set up: your draft, the chat and the page's text go to your Pinmeld server and its model.";
  }
  if (status?.kind === "open") {
    const host = hostOf(status.openModel?.baseUrl);
    return host
      ? `Your draft, the chat and the page's text go to the model at ${host}, not to Pinmeld, until you save.`
      : "Your draft, the chat and the page's text go to the open model you set, not to Pinmeld, until you save.";
  }
  return "It uses Claude Code on this computer, with your own Claude plan; your draft and the page's text go to Claude, not to Pinmeld, until you save.";
}

function hostOf(url: string | undefined): string | null {
  try {
    return url ? new URL(url).host : null;
  } catch {
    return null;
  }
}

/** Whether an address stays on this computer or a private network (anything else is the internet). */
export function isLocalAddress(url: string): boolean {
  let host: string;
  try {
    host = new URL(url).hostname.replace(/^\[|\]$/g, "");
  } catch {
    return true; // not an address yet: nothing to warn about
  }
  return (
    host === "localhost" ||
    host.endsWith(".local") ||
    host === "::1" ||
    /^127\./.test(host) ||
    /^10\./.test(host) ||
    /^192\.168\./.test(host) ||
    /^172\.(1[6-9]|2\d|3[01])\./.test(host)
  );
}

/** Servers people often run open models with, to fill the address in. */
const SERVERS: { name: string; baseUrl: string; example: string }[] = [
  { name: "Ollama", baseUrl: "http://localhost:11434/v1", example: "qwen3:14b" },
  { name: "LM Studio", baseUrl: "http://localhost:1234/v1", example: "qwen/qwen3-14b" },
  { name: "llama.cpp", baseUrl: "http://localhost:8080/v1", example: "default" },
];

const EMPTY_MODEL: OpenModel = { baseUrl: "", model: "", apiKey: "" };

/** Claude Code, or an open model: its server's address, the model's name and an optional key. */
function ModelPicker({
  kind,
  saved,
  server,
  busy,
  pick,
}: {
  kind: AssistantKind;
  saved: OpenModel | null;
  /** The Pinmeld server's own model, offered when it has one. */
  server: ServerModel | null;
  busy: boolean;
  pick: (request: Parameters<typeof send>[0]) => Promise<void>;
}) {
  const [form, setForm] = useState<OpenModel>(saved ?? EMPTY_MODEL);
  const [showOpen, setShowOpen] = useState(kind === "open");
  useEffect(() => setForm(saved ?? EMPTY_MODEL), [saved]);
  useEffect(() => setShowOpen(kind === "open"), [kind]);
  const set = (patch: Partial<OpenModel>) => setForm((f) => ({ ...f, ...patch }));
  const changed = kind !== "open" || JSON.stringify(form) !== JSON.stringify(saved ?? EMPTY_MODEL);
  const remote = form.baseUrl.trim() !== "" && !isLocalAddress(form.baseUrl.trim());

  return (
    <div className="flex flex-col gap-1.5">
      <div className="flex gap-1">
        <Button
          size="sm"
          className="flex-1"
          aria-pressed={kind === "claude" && !showOpen}
          variant={kind === "claude" && !showOpen ? "secondary" : "ghost"}
          disabled={busy}
          onClick={() => {
            setShowOpen(false);
            if (kind !== "claude") void pick({ type: "setAssistant", kind: "claude" });
          }}
        >
          Claude Code
        </Button>
        <Button
          size="sm"
          className="flex-1"
          aria-pressed={showOpen}
          variant={showOpen ? "secondary" : "ghost"}
          disabled={busy}
          onClick={() => setShowOpen(true)}
        >
          Open model
        </Button>
        {(server || kind === "server") && (
          <Button
            size="sm"
            className="flex-1"
            aria-pressed={kind === "server" && !showOpen}
            variant={kind === "server" && !showOpen ? "secondary" : "ghost"}
            disabled={busy}
            title={server ? `${server.model}, set up on your Pinmeld server` : undefined}
            onClick={() => {
              setShowOpen(false);
              if (kind !== "server") void pick({ type: "setAssistant", kind: "server" });
            }}
          >
            {server ? `Server's (${server.name})` : "Server's"}
          </Button>
        )}
      </div>
      {showOpen && (
        <form
          className="flex flex-col gap-1.5"
          onSubmit={(e) => {
            e.preventDefault();
            void pick({ type: "setAssistant", kind: "open", openModel: form });
          }}
        >
          <p className="text-muted-foreground">
            Any server with an OpenAI-compatible API.{" "}
            {SERVERS.map((s, i) => (
              <span key={s.name}>
                {i > 0 && " · "}
                <button
                  type="button"
                  className="underline"
                  onClick={() => set({ baseUrl: s.baseUrl, model: form.model || s.example })}
                >
                  {s.name}
                </button>
              </span>
            ))}
          </p>
          <label className="flex flex-col gap-0.5" htmlFor="open-model-url">
            Address
            <Input
              id="open-model-url"
              value={form.baseUrl}
              placeholder="http://localhost:11434/v1"
              spellCheck={false}
              onChange={(e) => set({ baseUrl: e.target.value })}
            />
          </label>
          <label className="flex flex-col gap-0.5" htmlFor="open-model-name">
            Model
            <Input
              id="open-model-name"
              value={form.model}
              placeholder="qwen3:14b"
              spellCheck={false}
              onChange={(e) => set({ model: e.target.value })}
            />
          </label>
          <label className="flex flex-col gap-0.5" htmlFor="open-model-key">
            API key (if it needs one)
            <Input
              id="open-model-key"
              type="password"
              value={form.apiKey}
              autoComplete="off"
              onChange={(e) => set({ apiKey: e.target.value })}
            />
          </label>
          {remote && (
            <p className="text-amber-600 dark:text-amber-400">
              That server isn't on this computer or your network: drafts, chats and page text will be sent to it
              {form.baseUrl.trim().startsWith("http:") ? ", unencrypted" : ""}.
            </p>
          )}
          <p className="text-muted-foreground">
            Pick a model of about 14B parameters or more: smaller ones often miss the chat's suggested replies.
          </p>
          <Button size="sm" type="submit" disabled={busy || !changed || !form.baseUrl.trim() || !form.model.trim()}>
            {kind === "open" && !changed ? "Saved" : "Use this model"}
          </Button>
        </form>
      )}
    </div>
  );
}

/** Setting the helper up, once per computer: Claude Code's plugin, or an installer for this system. */
function SetUp({ serverUrl, kind }: { serverUrl: string; kind: AssistantKind }) {
  const [os, setOs] = useState<InstallerOs | null>(null);
  const [copied, setCopied] = useState(false);
  const [howTo, setHowTo] = useState("");
  useEffect(() => {
    void chrome.runtime
      .getPlatformInfo()
      .then((info) =>
        setOs(info.os === "mac" ? "mac" : info.os === "win" ? "win" : info.os === "linux" ? "linux" : null),
      );
  }, []);

  const command = pluginCommand(serverUrl);
  const copy = async () => {
    await navigator.clipboard.writeText(command);
    setCopied(true);
  };
  const download = () => {
    if (!os) return;
    const file = installerFor(os);
    const url = URL.createObjectURL(new Blob([file.bytes as BlobPart], { type: file.type }));
    const link = document.createElement("a");
    link.href = url;
    link.download = file.fileName;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 10_000);
    setHowTo(file.howTo);
  };

  const installer = os && (
    <>
      <Button size="sm" variant="outline" onClick={download}>
        Download installer
      </Button>
      {howTo && <p className="text-muted-foreground">{howTo}</p>}
    </>
  );
  if (kind === "open") {
    return (
      <div className="flex flex-col gap-1.5">
        <p className="text-muted-foreground">
          If Pinmeld's helper isn't on this computer yet, set it up once: it needs Node.js (not Claude Code).
          {os ? " Download the installer and open it:" : ""}
        </p>
        {installer}
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-1.5">
      <p className="text-muted-foreground">
        Set it up once on this computer. It needs Claude Code and Node.js. With Claude Code, run this in a terminal (it
        also adds Claude's page reviews), then restart Claude Code:
      </p>
      <div className="flex items-center gap-1">
        <code className="min-w-0 flex-1 break-all rounded bg-muted px-1 py-0.5">{command}</code>
        <Button size="sm" variant="ghost" onClick={() => void copy()}>
          {copied ? "Copied" : "Copy"}
        </Button>
      </div>
      {os && <p className="text-muted-foreground">Or download an installer and open it:</p>}
      {installer}
    </div>
  );
}
