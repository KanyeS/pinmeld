import { createHash, randomBytes } from "node:crypto";
import type { Persona } from "./persona.ts";
import { SERVER } from "./persona.ts";

/**
 * Pinmeld's MCP tools as one person, the way an AI assistant reaches them: the app registers itself, the person signs
 * in and allows it (in their browser, which is already signed in), and the tools are called over streamable HTTP. The
 * showcase writes its docs, board and kanban with them, since a doc's text has no plain REST endpoint.
 */

const RESOURCE = `${SERVER}/api/mcp`;
const REDIRECT = "http://127.0.0.1:47123/callback";

export interface Mcp {
  call<T = string>(tool: string, args: Record<string, unknown>): Promise<T>;
}

const base64Url = (bytes: Buffer) => bytes.toString("base64url");

export async function connectMcp(persona: Persona): Promise<Mcp> {
  const registered = await fetch(`${SERVER}/connect/register`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({
      client_name: "Showcase script",
      redirect_uris: [REDIRECT],
      token_endpoint_auth_method: "none",
      grant_types: ["authorization_code", "refresh_token"],
      response_types: ["code"],
    }),
  });
  if (!registered.ok) throw new Error(`Registering the MCP client failed: ${await registered.text()}`);
  const { client_id: clientId } = (await registered.json()) as { client_id: string };

  const verifier = base64Url(randomBytes(32));
  const authorize = new URL("/connect/authorize", SERVER);
  authorize.search = new URLSearchParams({
    client_id: clientId,
    redirect_uri: REDIRECT,
    response_type: "code",
    scope: "mcp offline_access",
    resource: RESOURCE,
    code_challenge: base64Url(createHash("sha256").update(verifier).digest()),
    code_challenge_method: "S256",
    state: "showcase",
  }).toString();

  const page = await persona.context.newPage();
  let code: string | null = null;
  await page.route(`${REDIRECT}**`, async (route) => {
    code = new URL(route.request().url()).searchParams.get("code");
    await route.fulfill({ status: 200, body: "allowed" });
  });
  if (process.env.SHOWCASE_DEBUG) {
    page.on("request", (r) => process.stdout.write(`MCP req: ${r.method()} ${r.url().slice(0, 100)}\n`));
    page.on("response", (r) => process.stdout.write(`MCP res: ${r.status()} ${r.url().slice(0, 100)}\n`));
    page.on("console", (m) => process.stdout.write(`MCP console: ${m.text().slice(0, 200)}\n`));
  }
  await page.goto(authorize.href);
  // Pinmeld asks the person to allow the app.
  for (let tries = 0; !code && tries < 50; tries++) {
    const allow = page.locator("button.allow");
    if (await allow.isVisible().catch(() => false)) {
      await allow.click();
      if (process.env.SHOWCASE_DEBUG) process.stdout.write("MCP clicked Allow\n");
    }
    await page.waitForTimeout(200);
  }
  if (!code) {
    const shot = "showcase-work/mcp-sign-in.png";
    await page.screenshot({ path: shot }).catch(() => undefined);
    throw new Error(`The MCP sign-in didn't come back with a code (ended on ${page.url()}; see ${shot}).`);
  }
  await page.close();

  const tokenResponse = await fetch(`${SERVER}/connect/token`, {
    method: "POST",
    headers: { "content-type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({
      grant_type: "authorization_code",
      code,
      redirect_uri: REDIRECT,
      client_id: clientId,
      code_verifier: verifier,
      resource: RESOURCE,
    }),
  });
  if (!tokenResponse.ok) throw new Error(`MCP token request failed: ${await tokenResponse.text()}`);
  const { access_token: token } = (await tokenResponse.json()) as { access_token: string };

  let session: string | null = null;
  let id = 0;
  const rpc = async (method: string, params: Record<string, unknown>, notification = false) => {
    const response = await fetch(RESOURCE, {
      method: "POST",
      headers: {
        authorization: `Bearer ${token}`,
        "content-type": "application/json",
        accept: "application/json, text/event-stream",
        ...(session ? { "mcp-session-id": session } : {}),
      },
      body: JSON.stringify(
        notification ? { jsonrpc: "2.0", method, params } : { jsonrpc: "2.0", id: ++id, method, params },
      ),
    });
    session = response.headers.get("mcp-session-id") ?? session;
    if (!response.ok) throw new Error(`MCP ${method}: ${response.status} ${await response.text()}`);
    if (notification) return null;
    const text = await response.text();
    // Either plain JSON or server-sent events with the answer in a data: line.
    const json = text.trimStart().startsWith("{")
      ? text
      : text
          .split("\n")
          .filter((line) => line.startsWith("data:"))
          .map((line) => line.slice(5).trim())
          .at(-1);
    const message = JSON.parse(json ?? "null") as { result?: unknown; error?: { message: string } };
    if (message.error) throw new Error(`MCP ${method}: ${message.error.message}`);
    return message.result;
  };

  await rpc("initialize", {
    protocolVersion: "2025-06-18",
    capabilities: {},
    clientInfo: { name: "pinmeld-showcase", version: "1.0.0" },
  });
  await rpc("notifications/initialized", {}, true);

  return {
    call: async <T>(tool: string, args: Record<string, unknown>) => {
      const result = (await rpc("tools/call", { name: tool, arguments: args })) as {
        content?: { type: string; text?: string }[];
        structuredContent?: unknown;
        isError?: boolean;
      };
      const text = result.content?.map((c) => c.text ?? "").join("\n") ?? "";
      if (result.isError) throw new Error(`${tool}: ${text}`);
      if (result.structuredContent !== undefined) return result.structuredContent as T;
      try {
        return JSON.parse(text) as T;
      } catch {
        return text as T;
      }
    },
  };
}
