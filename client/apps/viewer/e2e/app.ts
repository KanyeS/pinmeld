import { type ChildProcess, spawn } from "node:child_process";
import { mkdtempSync, rmSync } from "node:fs";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { type Browser, type BrowserContext, chromium, type Page } from "playwright-core";
import { CLIENT_ID, IdentityProvider, PEOPLE, type Person } from "./identity-provider";

const SERVER = resolve(import.meta.dirname, "../../../../server/src/Pinmeld.Api");
/** Where `pnpm --filter @pinmeld/viewer build:e2e` puts the viewer: not the server's own wwwroot, which its tests need empty. */
const VIEWER = resolve(import.meta.dirname, "../e2e-work/viewer");
const START_TIMEOUT_MS = 60_000;

const freePort = () =>
  new Promise<number>((done, fail) => {
    const probe = createServer().on("error", fail);
    probe.listen(0, "127.0.0.1", () => {
      const address = probe.address();
      probe.close(() => done(typeof address === "object" && address ? address.port : 0));
    });
  });

/** The real server with the built viewer and an empty database, and a browser to use it with. */
export class App {
  readonly #provider = new IdentityProvider();
  readonly #data = mkdtempSync(join(tmpdir(), "pinmeld-e2e-"));
  #server: ChildProcess | undefined;
  #browser: Browser | undefined;
  #log = "";
  url = "";

  async start(): Promise<void> {
    await this.#provider.start();
    this.url = `http://localhost:${await freePort()}`;
    const settings = {
      urls: this.url,
      webroot: VIEWER,
      environment: "Production",
      "ConnectionStrings:Database": `Data Source=${join(this.#data, "pinmeld.db")}`,
      "Pinmeld:Auth:AllowInsecureHttp": "true",
      "Pinmeld:Auth:AuthRequestsPerMinute": "1000",
      "Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore": "Error",
      // The tours open over the page; they have tests of their own.
      "Pinmeld:Features:WelcomeGuide": "false",
      "Pinmeld:Auth:BootstrapAdmins": PEOPLE.ada.email,
      "Pinmeld:Auth:Oidc:0:Id": "e2e",
      "Pinmeld:Auth:Oidc:0:DisplayName": "the test provider",
      "Pinmeld:Auth:Oidc:0:Authority": this.#provider.url,
      "Pinmeld:Auth:Oidc:0:ClientId": CLIENT_ID,
      "Pinmeld:Auth:Oidc:0:ClientSecret": "not-a-secret",
    };
    // PINMELD_E2E_DOTNET: another way to run `dotnet`, such as a script that runs it in a container.
    this.#server = spawn(
      process.env.PINMELD_E2E_DOTNET ?? "dotnet",
      ["bin/Release/net10.0/Pinmeld.Api.dll", ...Object.entries(settings).map(([key, value]) => `--${key}=${value}`)],
      { cwd: SERVER, env: { ...process.env, TMPDIR: this.#data } },
    );
    for (const stream of [this.#server.stdout, this.#server.stderr])
      stream?.on("data", (text: Buffer) => {
        this.#log += text.toString();
      });
    let stopped: string | undefined;
    this.#server.on("error", (error) => {
      stopped = error.message;
    });
    this.#server.on("exit", (code) => {
      stopped ??= `exit code ${code}`;
    });

    for (const until = Date.now() + START_TIMEOUT_MS; ; ) {
      if (stopped) throw new Error(`The server stopped (${stopped}). Build it first (see e2e/README.md).\n${this.log}`);
      if (
        await fetch(`${this.url}/health/ready`).then(
          (r) => r.ok,
          () => false,
        )
      )
        break;
      if (Date.now() > until) throw new Error(`The server didn't start in time.\n${this.log}`);
      await new Promise((again) => setTimeout(again, 200));
    }
    this.#browser = await chromium.launch();
  }

  /** The end of the server's log, for failures. */
  get log(): string {
    return this.#log.slice(-6000);
  }

  async stop(): Promise<void> {
    await this.#browser?.close();
    const server = this.#server;
    if (server && server.exitCode === null) {
      const gone = new Promise((done) => server.once("exit", done));
      server.kill("SIGTERM");
      await Promise.race([gone, new Promise((done) => setTimeout(done, 10_000))]);
      server.kill("SIGKILL");
    }
    this.#provider.stop();
    rmSync(this.#data, { recursive: true, force: true });
  }

  /** A browser of its own, signed out. */
  async visitor(): Promise<BrowserContext> {
    if (!this.#browser) throw new Error("The app isn't running.");
    const context = await this.#browser.newContext({ baseURL: this.url, viewport: { width: 1400, height: 900 } });
    context.setDefaultTimeout(15_000);
    return context;
  }

  /** Signs someone in by hand, on the sign-in page, and returns their page. */
  async signIn(person: Person, path = "/"): Promise<Page> {
    const page = await (await this.visitor()).newPage();
    await page.goto(path);
    await page.getByRole("link", { name: "Sign in with the test provider" }).click();
    await page.getByRole("link", { name: PEOPLE[person].name }).click();
    await page.waitForURL(`${this.url}${path}`);
    return page;
  }
}

/** Calls the API as the person whose page it is, to set up what a test isn't about. */
export async function call<T>(
  page: Page,
  method: "GET" | "POST" | "PUT" | "DELETE",
  path: string,
  data?: unknown,
): Promise<T> {
  const response = await page.request.fetch(path, {
    method,
    headers: { "X-Pinmeld-Csrf": "1" },
    ...(data === undefined ? {} : { data }),
  });
  if (!response.ok()) throw new Error(`${method} ${path}: ${response.status()} ${await response.text()}`);
  return (response.status() === 204 ? undefined : await response.json()) as T;
}
