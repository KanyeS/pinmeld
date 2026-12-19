import { createServer, type IncomingMessage, type Server } from "node:http";
import type { AddressInfo } from "node:net";

/**
 * A pretend staging site behind single sign-on, for the review browser's tests. One server answers two sites by the
 * Host it's asked for: the app on http://localhost:<port> and the sign-in provider on http://127.0.0.1:<port>, which the
 * browser treats as different sites (different cookies and storage), as with a real SSO provider on its own domain.
 *
 * - app /admin needs the session cookie; without it, it redirects to /login.
 * - app /support-login always sends the browser to the provider and back (like the real one: it never stays put).
 * - provider /authorize shows a password form that submits itself after `personMs`, standing in for the person, unless
 *   the provider already knows them; either way it returns to app /callback, which sets the session cookie.
 * Both sites keep something in local storage, so the browser has storage on both.
 */
export interface SsoSite {
  app: string;
  provider: string;
  /** Requests to app /support-login: each one is a fresh round trip through the provider. */
  supportLogins: number;
  /** Requests for app pages without the session cookie (as a signed-out tab would make). */
  signedOutPageLoads: number;
  close(): Promise<void>;
}

export async function ssoSite(personMs = 1500): Promise<SsoSite> {
  const site = { supportLogins: 0, signedOutPageLoads: 0 } as SsoSite;
  const server: Server = createServer((req, res) => {
    const host = req.headers.host ?? "";
    const url = new URL(req.url ?? "/", `http://${host}`);
    const html = (body: string, headers: Record<string, string | string[]> = {}) => {
      res.writeHead(200, { "content-type": "text/html", ...headers });
      res.end(`<!doctype html><html><head><title>${url.pathname}</title></head><body>${body}</body></html>`);
    };
    const go = (to: string, headers: Record<string, string | string[]> = {}) => {
      res.writeHead(302, { location: to, ...headers });
      res.end();
    };
    if (host.startsWith("127.0.0.1")) return provider(req, url, site, personMs, html, go);
    // The app.
    const signedIn = cookie(req, "sid") === "valid";
    switch (url.pathname) {
      case "/support-login":
        site.supportLogins++;
        return go(`${site.provider}/authorize?return=${encodeURIComponent(`${site.app}/callback`)}`);
      case "/callback":
        return go("/admin", { "set-cookie": "sid=valid; Path=/; HttpOnly; SameSite=Lax" });
      case "/login":
        return html(
          `<h1>Log in</h1><form><input name="email"><input type="password" name="pw"></form><a href="/support-login">Sign in with SSO</a>`,
        );
      case "/admin":
        if (!signedIn) {
          site.signedOutPageLoads++;
          return go("/login?next=/admin");
        }
        return html(`<script>localStorage.setItem("app-theme", "dark")</script><h1>Admin</h1><p>Signed in.</p>`);
      case "/":
        if (!signedIn) site.signedOutPageLoads++;
        return html(signedIn ? "<h1>Home</h1><p>Signed in.</p>" : '<h1>Home</h1><a href="/login">Log in</a>');
      default:
        return html(`<h1>${url.pathname}</h1>`);
    }
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address() as AddressInfo;
  site.app = `http://localhost:${port}`;
  site.provider = `http://127.0.0.1:${port}`;
  site.close = () =>
    new Promise((resolve) => {
      server.closeAllConnections();
      server.close(() => resolve());
    });
  return site;
}

type Answer = (body: string, headers?: Record<string, string | string[]>) => void;

/** The sign-in provider's pages. */
function provider(req: IncomingMessage, url: URL, site: SsoSite, personMs: number, html: Answer, go: Answer): void {
  // Like a real provider, it returns only to the address it knows the app by.
  const back = `${site.app}/callback`;
  if ((url.searchParams.get("return") ?? back) !== back) html("Unknown return address");
  else if (req.method === "POST") go(`${back}?code=ok`, { "set-cookie": "idp=1; Path=/; HttpOnly" });
  else if (url.pathname !== "/authorize") html("provider");
  else if (cookie(req, "idp") === "1") go(`${back}?code=ok`);
  else
    html(
      `<script>localStorage.setItem("idp-seen", "1")</script>
     <h1>Provider sign-in</h1>
     <form method="post" action="/authorize?return=${encodeURIComponent(back)}">
       <input name="user" value="person@example.com"><input type="password" name="password" value="secret">
       <button>Sign in</button>
     </form>
     <script>setTimeout(() => document.forms[0].submit(), ${personMs})</script>`,
    );
}

function cookie(req: IncomingMessage, name: string): string | undefined {
  for (const part of (req.headers.cookie ?? "").split(";")) {
    const [key, ...value] = part.trim().split("=");
    if (key === name) return value.join("=");
  }
  return undefined;
}
