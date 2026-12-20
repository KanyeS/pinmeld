import { publicOrigin } from "@pinmeld/docs/host";
import { Button } from "@pinmeld/ui/components/button";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@pinmeld/ui/components/tabs";
import { useQuery } from "@tanstack/react-query";
import { Bot, Check, Copy, ExternalLink } from "lucide-react";
import { type ReactNode, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { GuideLink } from "@/components/GuideLink";
import { ErrorText, SectionTitle } from "@/components/Layout";
import { api } from "@/lib/api";
import { dateTime, timeAgo } from "@/lib/format";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

/** The server name assistants list the tools under. */
const NAME = "pinmeld";

/**
 * Apps such as Claude that the person allowed to use Pinmeld as them (through the MCP endpoint), with a way to
 * disconnect each, and how to add a new one: one assistant at a time, in tabs.
 */
export function ConnectedApps() {
  const { me } = useMe();
  const apps = useQuery(queries.connectedApps());
  const action = useAction();
  const mcpUrl = `${publicOrigin()}/api/mcp`;

  const disconnect = (clientId: string) =>
    action.run(() => api.delete("/api/me/apps/{clientId}", { params: { path: { clientId } } }));

  return (
    <section>
      <SectionTitle>AI assistants</SectionTitle>
      <p className="mb-4 max-w-2xl text-sm text-muted-foreground">
        {me.features.mcp
          ? "AI assistants you've allowed to use Pinmeld as you: to read and reply to comments, and read and edit docs, wherever your role allows."
          : "AI assistants are turned off on this server. Apps you connected before can't use Pinmeld while it's off; you can still disconnect them here."}
      </p>
      <ErrorText error={action.error ?? apps.error} />
      {apps.data?.length === 0 && (
        <p className="max-w-2xl rounded-xl border border-dashed px-4 py-3 text-sm text-muted-foreground">
          No apps connected yet.
        </p>
      )}
      <ul className="max-w-2xl divide-y rounded-xl border empty:hidden">
        {apps.data?.map((app) => (
          <li key={app.clientId} className="flex items-center gap-3 px-4 py-3">
            <Bot className="size-5 shrink-0 text-muted-foreground" />
            <div className="min-w-0 flex-1">
              <p className="truncate font-medium">{app.name}</p>
              {app.authorizedAt && (
                <p className="text-xs text-muted-foreground" title={dateTime(app.authorizedAt)}>
                  Allowed {timeAgo(app.authorizedAt)}
                </p>
              )}
            </div>
            <ConfirmButton
              title={`Disconnect ${app.name}?`}
              description="It loses access straight away. To use it again, it has to ask you again."
              confirmLabel="Disconnect"
              onConfirm={() => void disconnect(app.clientId)}
            >
              Disconnect
            </ConfirmButton>
          </li>
        ))}
      </ul>
      {me.features.mcp && <McpSetup url={mcpUrl} />}
    </section>
  );
}

/**
 * Ready-made setup for the common assistants, one tab each. The editors install from a link and open the browser to
 * sign in on their own. Claude Code's native HTTP transport waits for `/mcp`; mcp-remote runs the sign-in itself and
 * opens the browser on first start. The server only registers public (PKCE) clients, so mcp-remote must be told to be
 * one.
 */
function McpSetup({ url }: { url: string }) {
  const vscode = `vscode:mcp/install?${encodeURIComponent(JSON.stringify({ name: NAME, type: "http", url }))}`;
  const cursor = `cursor://anysphere.cursor-deeplink/mcp/install?name=${NAME}&config=${btoa(JSON.stringify({ url }))}`;
  const claudeCode = `claude mcp add --transport http ${NAME} ${url}`;
  const claudeCodeAutoSignIn = `claude mcp add ${NAME} -- npx -y mcp-remote ${url} --static-oauth-client-metadata '{"token_endpoint_auth_method":"none"}'`;

  return (
    <>
      <SectionTitle>Connect an assistant</SectionTitle>
      <p className="mb-3 max-w-2xl text-sm text-muted-foreground">
        Pick yours. Each one asks you to sign in and allow it the first time. <GuideLink section="ai-assistants-mcp" />
      </p>
      <Tabs defaultValue="claude-code" className="max-w-2xl">
        <TabsList variant="line" className="mb-3 max-w-full overflow-x-auto">
          <TabsTrigger value="claude-code">Claude Code</TabsTrigger>
          <TabsTrigger value="claude-app">Claude Desktop & claude.ai</TabsTrigger>
          <TabsTrigger value="editors">VS Code & Cursor</TabsTrigger>
          <TabsTrigger value="other">Other apps</TabsTrigger>
        </TabsList>
        <TabsContent value="claude-code" className="space-y-4">
          <Step text="Run this, then type /mcp in Claude Code and sign in.">
            <CopyField value={claudeCode} />
          </Step>
          <Step text="Or, to have your browser open to sign in the first time Claude Code starts (needs Node.js):">
            <CopyField value={claudeCodeAutoSignIn} />
          </Step>
        </TabsContent>
        <TabsContent value="claude-app">
          <Step text="In Settings → Connectors, add a custom connector with this address:">
            <CopyField value={url} />
          </Step>
        </TabsContent>
        <TabsContent value="editors">
          <Step text="Install with one click; your editor opens your browser to sign in.">
            <div className="flex flex-wrap gap-2">
              <Button variant="outline" size="sm" nativeButton={false} render={<a href={vscode} />}>
                <ExternalLink data-icon="inline-start" />
                Add to VS Code
              </Button>
              <Button variant="outline" size="sm" nativeButton={false} render={<a href={cursor} />}>
                <ExternalLink data-icon="inline-start" />
                Add to Cursor
              </Button>
            </div>
          </Step>
        </TabsContent>
        <TabsContent value="other">
          <Step text="Any app that supports MCP: add this server address, then sign in and allow it.">
            <CopyField value={url} />
          </Step>
        </TabsContent>
      </Tabs>
    </>
  );
}

function Step({ text, children }: { text: string; children: ReactNode }) {
  return (
    <div className="space-y-2">
      <p className="text-muted-foreground">{text}</p>
      {children}
    </div>
  );
}

/**
 * The review helper (client/apps/review, installed with Pinmeld's Claude Code plugin): Claude Code tries pages in a
 * browser and leaves comments with screenshots and recordings. It signs in as a built-in app, not through MCP, so it's
 * offered whether or not AI assistants are on.
 */
export function BrowserReviews() {
  const install = `claude plugin marketplace add KanyeS/pinmeld && claude plugin install pinmeld@pinmeld --config server_url=${publicOrigin()}`;
  const browser = "npx -y playwright-core@1.66.0 install chromium";
  return (
    <section>
      <SectionTitle>Browser reviews</SectionTitle>
      <p className="mb-4 max-w-2xl text-sm text-muted-foreground">
        Claude Code tries a page or feature in a browser and leaves comments on what it finds, as you, with screenshots,
        page details and recordings. The plugin also sets up the extension's Improve button.
      </p>
      <ol className="max-w-2xl space-y-4 text-sm">
        <li>
          <Step text="1. Install Pinmeld's Claude Code plugin:">
            <CopyField value={install} />
          </Step>
        </li>
        <li>
          <Step text="2. Install the browser it drives:">
            <CopyField value={browser} />
          </Step>
        </li>
        <li>
          <p className="text-muted-foreground">
            3. Restart Claude Code. The first time Claude comments, your browser opens to sign in and allow it.
          </p>
        </li>
      </ol>
    </section>
  );
}

/** A one-line value with a copy button. */
function CopyField({ value, className = "" }: { value: string; className?: string }) {
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await navigator.clipboard.writeText(value);
    setCopied(true);
    window.setTimeout(() => setCopied(false), 1500);
  };
  return (
    <div className={`flex items-center gap-2 rounded-xl border bg-muted/40 px-3 py-2 ${className}`}>
      <code className="min-w-0 flex-1 truncate text-sm" title={value}>
        {value}
      </code>
      <Button variant="ghost" size="sm" onClick={() => void copy()}>
        {copied ? <Check data-icon="inline-start" /> : <Copy data-icon="inline-start" />}
        {copied ? "Copied" : "Copy"}
      </Button>
    </div>
  );
}
