import { createHash, randomBytes } from "node:crypto";
import { readFile, rm, writeFile } from "node:fs/promises";
import path from "node:path";
import { type BrowserContext, chromium, type Page } from "playwright-core";
import { withSiteAccess, workDir } from "../e2e/driver.ts";

/** One of the showcase's made-up people (showcase/dex.yaml), in a Chromium of their own with the extension loaded. */

export const SERVER = "http://localhost:5058";
export const SHOP = "http://localhost:5181/try/shop/";
const EXTENSION_ID = "ijoiodhgbgfnjaogjhnbfibnagjcbhjg"; // fixed by the manifest's key
const REDIRECT = `https://${EXTENSION_ID}.chromiumapp.org/`;
const PASSWORD = "showcase-password";

export const VIEWPORT = { width: 1280, height: 720 };

export interface Persona {
  name: string;
  email: string;
  context: BrowserContext;
  /** The access token, for seeding through the API. */
  token: string;
  /** An extension page (popup.html in a tab), for sending the background what the popup would. */
  extension: Page;
  /** Sends a popup request to the background, as the popup does. */
  request<T>(type: string, extra?: Record<string, unknown>): Promise<T>;
  /** Calls the Pinmeld API as this person. */
  api<T>(method: string, apiPath: string, body?: unknown): Promise<T>;
  close(): Promise<void>;
}

const base64Url = (bytes: Buffer) => bytes.toString("base64url");

export async function launchPersona(
  name: string,
  email: string,
  options: { videoDir?: string; headed?: boolean } = {},
): Promise<Persona> {
  const extensionDir = await withSiteAccess(path.resolve(import.meta.dirname, "../dist"));
  // Pinmeld's page UI sits in closed shadow roots; this copy opens them, so the script can click inside them by text.
  const live = path.join(extensionDir, "live.js");
  await writeFile(live, (await readFile(live, "utf8")).replaceAll("{mode:`closed`}", "{mode:`open`}"));
  const profile = await workDir("showcase-");
  const context = await chromium.launchPersistentContext(profile, {
    channel: "chromium",
    headless: !options.headed,
    args: [`--disable-extensions-except=${extensionDir}`, `--load-extension=${extensionDir}`],
    viewport: VIEWPORT,
    deviceScaleFactor: 1.5,
    colorScheme: "dark",
    recordVideo: options.videoDir ? { dir: options.videoDir, size: VIEWPORT } : undefined,
  });
  if (!context.serviceWorkers().length) await context.waitForEvent("serviceworker");

  // Sign in the way the extension does (authorization code + PKCE), with the sign-in pages in a tab of this browser:
  // the browser keeps the web app's session too, for opening Pinmeld later.
  const verifier = base64Url(randomBytes(32));
  const challenge = base64Url(createHash("sha256").update(verifier).digest());
  const authorize = new URL("/connect/authorize", SERVER);
  authorize.search = new URLSearchParams({
    client_id: "pinmeld-extension",
    redirect_uri: REDIRECT,
    response_type: "code",
    scope: "openid email profile offline_access",
    code_challenge: challenge,
    code_challenge_method: "S256",
    state: "showcase",
  }).toString();

  const signInPage = await context.newPage();
  let code: string | null = null;
  await context.route(`${REDIRECT}**`, async (route) => {
    code = new URL(route.request().url()).searchParams.get("code");
    await route.fulfill({ status: 200, body: "signed in" });
  });
  await signInPage.goto(authorize.href);
  await signInPage.fill("#login", email);
  await signInPage.fill("#password", PASSWORD);
  await signInPage.click("#submit-login");
  for (let tries = 0; !code && tries < 100; tries++) await signInPage.waitForTimeout(100);
  if (!code) throw new Error(`${name} couldn't sign in: ended on ${signInPage.url()}`);
  await context.unroute(`${REDIRECT}**`);

  const tokenResponse = await fetch(new URL("/connect/token", SERVER), {
    method: "POST",
    headers: { "content-type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({
      grant_type: "authorization_code",
      code,
      redirect_uri: REDIRECT,
      client_id: "pinmeld-extension",
      code_verifier: verifier,
    }),
  });
  if (!tokenResponse.ok) throw new Error(`Token request failed: ${await tokenResponse.text()}`);
  const tokens = (await tokenResponse.json()) as { access_token: string; refresh_token?: string; expires_in: number };

  const extension = signInPage;
  await extension.goto(`chrome-extension://${EXTENSION_ID}/popup.html`);
  await extension.evaluate((settings) => chrome.storage.local.set(settings), {
    serverUrl: SERVER,
    tokens: {
      accessToken: tokens.access_token,
      refreshToken: tokens.refresh_token ?? null,
      expiresAt: Date.now() + tokens.expires_in * 1000,
    },
    // No "Improve with Claude: set up" hint under the comment box: the recording has no helper to set up.
    claudeImproveHintHidden: true,
  });

  const request = async <T>(type: string, extra: Record<string, unknown> = {}): Promise<T> => {
    const response = (await extension.evaluate((message) => chrome.runtime.sendMessage(message), {
      type,
      ...extra,
    })) as { ok: boolean; value?: T; error?: string };
    if (!response.ok) throw new Error(`${type} failed: ${response.error}`);
    return response.value as T;
  };
  // As when the popup opens: registers the page scripts.
  await request("state");

  const api = async <T>(method: string, apiPath: string, body?: unknown): Promise<T> => {
    const response = await fetch(new URL(apiPath, SERVER), {
      method,
      headers: {
        authorization: `Bearer ${tokens.access_token}`,
        ...(body === undefined ? {} : { "content-type": "application/json" }),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    if (!response.ok) throw new Error(`${method} ${apiPath}: ${response.status} ${await response.text()}`);
    const text = await response.text();
    return (text ? JSON.parse(text) : null) as T;
  };

  return {
    name,
    email,
    context,
    token: tokens.access_token,
    extension,
    request,
    api,
    close: async () => {
      await context.close();
      await rm(profile, { recursive: true, force: true });
      await rm(extensionDir, { recursive: true, force: true });
    },
  };
}
