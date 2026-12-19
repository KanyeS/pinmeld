import { createHash, createSign, generateKeyPairSync, randomUUID } from "node:crypto";
import { createServer, type IncomingMessage, type Server } from "node:http";
import type { AddressInfo } from "node:net";

/** The people these tests sign in as. Ada is the server's first administrator. */
export const PEOPLE = {
  ada: { sub: "ada", name: "Ada Admin", email: "ada@e2e.test" },
  grace: { sub: "grace", name: "Grace Guest", email: "grace@e2e.test" },
} as const;
export type Person = keyof typeof PEOPLE;

export const CLIENT_ID = "pinmeld-e2e";

const json = (value: unknown) => Buffer.from(JSON.stringify(value)).toString("base64url");

const body = async (req: IncomingMessage) => {
  let text = "";
  for await (const chunk of req) text += chunk;
  return new URLSearchParams(text);
};

/**
 * A stand-in OpenID Connect provider: its sign-in page is a list of people to pick from. The server signs people in
 * through its ordinary OIDC code (redirect, code with PKCE, ID token, userinfo), so it needs no test-only way in.
 */
export class IdentityProvider {
  readonly #keys = generateKeyPairSync("rsa", { modulusLength: 2048 });
  readonly #codes = new Map<string, { person: Person; nonce: string; challenge: string }>();
  readonly #tokens = new Map<string, Person>();
  readonly #server: Server = createServer((req, res) => void this.#answer(req).then((r) => r(res)));
  url = "";

  async start(): Promise<void> {
    await new Promise<void>((resolve) => this.#server.listen(0, "127.0.0.1", resolve));
    this.url = `http://localhost:${(this.#server.address() as AddressInfo).port}`;
  }

  stop(): void {
    this.#server.closeAllConnections();
    this.#server.close();
  }

  async #answer(req: IncomingMessage): Promise<(res: import("node:http").ServerResponse) => void> {
    const url = new URL(req.url ?? "/", this.url);
    const send =
      (value: unknown, status = 200) =>
      (res: import("node:http").ServerResponse) =>
        void res.writeHead(status, { "content-type": "application/json" }).end(JSON.stringify(value));

    switch (url.pathname) {
      case "/.well-known/openid-configuration":
        return send({
          issuer: this.url,
          authorization_endpoint: `${this.url}/authorize`,
          token_endpoint: `${this.url}/token`,
          userinfo_endpoint: `${this.url}/userinfo`,
          jwks_uri: `${this.url}/jwks`,
          response_types_supported: ["code"],
          subject_types_supported: ["public"],
          id_token_signing_alg_values_supported: ["RS256"],
        });
      case "/jwks":
        return send({
          keys: [{ ...this.#keys.publicKey.export({ format: "jwk" }), use: "sig", alg: "RS256", kid: "e2e" }],
        });
      case "/authorize": {
        const links = Object.entries(PEOPLE).map(([person, { name }]) => {
          const code = randomUUID();
          this.#codes.set(code, {
            person: person as Person,
            nonce: url.searchParams.get("nonce") ?? "",
            challenge: url.searchParams.get("code_challenge") ?? "",
          });
          const back = new URL(url.searchParams.get("redirect_uri") ?? "");
          back.searchParams.set("code", code);
          back.searchParams.set("state", url.searchParams.get("state") ?? "");
          return `<li><a href="${back.href.replaceAll("&", "&amp;")}">${name}</a></li>`;
        });
        return (res) =>
          void res
            .writeHead(200, { "content-type": "text/html" })
            .end(`<h1>Who are you?</h1><ul>${links.join("")}</ul>`);
      }
      case "/token": {
        const form = await body(req);
        const grant = this.#codes.get(form.get("code") ?? "");
        this.#codes.delete(form.get("code") ?? "");
        const proof = createHash("sha256")
          .update(form.get("code_verifier") ?? "")
          .digest("base64url");
        if (!grant || proof !== grant.challenge) return send({ error: "invalid_grant" }, 400);
        const token = randomUUID();
        this.#tokens.set(token, grant.person);
        return send({ access_token: token, token_type: "Bearer", expires_in: 300, id_token: this.#idToken(grant) });
      }
      case "/userinfo": {
        const person = this.#tokens.get(req.headers.authorization?.replace("Bearer ", "") ?? "");
        return person ? send({ ...PEOPLE[person], email_verified: true }) : send({}, 401);
      }
      default:
        return send({}, 404);
    }
  }

  #idToken({ person, nonce }: { person: Person; nonce: string }): string {
    const now = Math.floor(Date.now() / 1000);
    const claims = {
      iss: this.url,
      aud: CLIENT_ID,
      sub: PEOPLE[person].sub,
      nonce,
      iat: now,
      nbf: now - 5,
      exp: now + 300,
    };
    const unsigned = `${json({ alg: "RS256", typ: "JWT", kid: "e2e" })}.${json(claims)}`;
    return `${unsigned}.${createSign("RSA-SHA256").update(unsigned).sign(this.#keys.privateKey, "base64url")}`;
  }
}
