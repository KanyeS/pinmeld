import { lookup } from "node:dns/promises";
import http from "node:http";
import { BlockList, connect, isIP, type Socket } from "node:net";

/**
 * The only way out for the crawler's browser: Chromium sends every request through this proxy (pages, images, scripts,
 * fetches, WebSockets, redirects), and it refuses any that would reach a private, loopback, link-local or otherwise
 * special address (the Pinmeld server next door, the cloud's metadata service at 169.254.169.254, the host itself).
 *
 * Names are resolved here, every address they resolve to is checked, and the connection goes to the checked address, so
 * a name can't be pointed somewhere else between the check and the connection (DNS rebinding).
 */

/** Addresses no page may reach. */
const BLOCKED = new BlockList();
for (const [address, prefix] of [
  ["0.0.0.0", 8], // "this network"
  ["10.0.0.0", 8], // private
  ["100.64.0.0", 10], // carrier-grade NAT
  ["127.0.0.0", 8], // loopback
  ["169.254.0.0", 16], // link-local, including the cloud's metadata service
  ["172.16.0.0", 12], // private (Docker's networks)
  ["192.0.0.0", 24], // protocol assignments
  ["192.0.2.0", 24], // documentation
  ["192.88.99.0", 24], // 6to4 relay
  ["192.168.0.0", 16], // private
  ["198.18.0.0", 15], // benchmarking
  ["198.51.100.0", 24], // documentation
  ["203.0.113.0", 24], // documentation
  ["224.0.0.0", 4], // multicast
  ["240.0.0.0", 4], // reserved, and broadcast
] as const) {
  BLOCKED.addSubnet(address, prefix, "ipv4");
}
for (const [address, prefix] of [
  ["::", 128], // unspecified
  ["::1", 128], // loopback
  ["64:ff9b::", 96], // NAT64
  ["64:ff9b:1::", 48], // local NAT64
  ["100::", 64], // discard
  ["2001::", 23], // protocol assignments, Teredo
  ["2001:db8::", 32], // documentation
  ["2002::", 16], // 6to4
  ["fc00::", 7], // unique local
  ["fe80::", 10], // link-local
  ["fec0::", 10], // site-local
  ["ff00::", 8], // multicast
] as const) {
  BLOCKED.addSubnet(address, prefix, "ipv6");
}

/** Whether an IP address is on the public internet. */
export function isPublicAddress(address: string): boolean {
  const family = isIP(address);
  if (family === 0) return false;
  // IPv4-mapped IPv6 addresses (::ffff:a.b.c.d) are refused whatever they map to: names don't resolve to them, and they'd
  // reach IPv4 addresses round the IPv4 rules. (A ::ffff:0:0/96 rule can't say so: BlockList matches every IPv4 address
  // against it.)
  if (family === 6 && new URL(`http://[${address}]`).hostname.startsWith("[::ffff:")) return false;
  return !BLOCKED.check(address, family === 4 ? "ipv4" : "ipv6");
}

export interface ProxyOptions {
  /**
   * `host:port` pairs reachable whatever their address: for tests and local development (a site on localhost). Empty in
   * production.
   */
  allow?: string[];
  /** Called with each refused destination, for the log and tests. */
  onRefused?: (destination: string, reason: string) => void;
  /** How addresses are looked up (tests replace it). */
  resolve?: (host: string) => Promise<string[]>;
}

/** Ports pages may use, besides `allow`. */
const PORTS = new Set([80, 443]);

export class RefusedError extends Error {}

/**
 * Where a connection to `host:port` may go: the address to connect to, checked. Throws {@link RefusedError} when it
 * mustn't be reached.
 */
export async function destination(
  host: string,
  port: number,
  options: Pick<ProxyOptions, "allow" | "resolve"> = {},
): Promise<string> {
  const bare = host.startsWith("[") && host.endsWith("]") ? host.slice(1, -1) : host;
  const allowed = (options.allow ?? []).includes(`${bare}:${port}`);
  if (!allowed && !PORTS.has(port)) throw new RefusedError(`port ${port} isn't a web port`);
  const resolve = options.resolve ?? resolveAll;
  const addresses = isIP(bare) ? [bare] : await resolve(bare);
  if (addresses.length === 0) throw new RefusedError(`${bare} has no address`);
  if (!allowed) {
    // Every address must be public: a name that also points inside is refused, whichever address would be used.
    const inside = addresses.find((a) => !isPublicAddress(a));
    if (inside) throw new RefusedError(`${bare} is a private address (${inside})`);
  }
  return addresses[0]!;
}

async function resolveAll(host: string): Promise<string[]> {
  // IPv4 first: a server listening on IPv4 only is reached at its first address.
  const found = await lookup(host, { all: true, order: "ipv4first" });
  return found.map((f) => f.address);
}

export interface RunningProxy {
  port: number;
  close(): Promise<void>;
}

/** Starts the proxy on a loopback port of its own. */
export async function startProxy(options: ProxyOptions = {}): Promise<RunningProxy> {
  const refuse = (where: string, error: unknown) => {
    const reason = error instanceof Error ? error.message : String(error);
    options.onRefused?.(where, reason);
  };
  const sockets = new Set<Socket>();
  const track = (socket: Socket) => {
    sockets.add(socket);
    socket.once("close", () => sockets.delete(socket));
  };

  const server = http.createServer(async (request, response) => {
    // Plain http: the request line has the whole address.
    let target: URL;
    try {
      target = new URL(request.url ?? "");
      if (target.protocol !== "http:") throw new RefusedError("only http goes through without a tunnel");
    } catch {
      response.writeHead(400).end();
      return;
    }
    const port = Number(target.port || 80);
    let address: string;
    try {
      address = await destination(target.hostname, port, options);
    } catch (error) {
      refuse(`${target.hostname}:${port}`, error);
      response.writeHead(error instanceof RefusedError ? 403 : 502, { "content-type": "text/plain" });
      response.end("Pinmeld's crawler doesn't visit this address.");
      return;
    }
    const headers = { ...request.headers };
    delete headers["proxy-connection"];
    delete headers["proxy-authorization"];
    const upstream = http.request(
      { host: address, port, method: request.method, path: target.pathname + target.search, headers, setHost: false },
      (answer) => {
        response.writeHead(answer.statusCode ?? 502, answer.statusMessage, answer.headers);
        answer.pipe(response);
      },
    );
    upstream.setTimeout(30_000, () => upstream.destroy(new Error("timed out")));
    upstream.on("error", () => {
      if (!response.headersSent) response.writeHead(502);
      response.end();
    });
    request.pipe(upstream);
  });

  // https and WebSockets: a tunnel to host:port.
  server.on("connect", async (request: http.IncomingMessage, client: Socket, head: Buffer) => {
    track(client);
    client.on("error", () => client.destroy());
    const match = /^(\[[^\]]+\]|[^:]+):(\d{1,5})$/.exec(request.url ?? "");
    if (!match) {
      client.end("HTTP/1.1 400 Bad Request\r\n\r\n");
      return;
    }
    const host = match[1]!;
    const port = Number(match[2]);
    let address: string;
    try {
      address = await destination(host, port, options);
    } catch (error) {
      refuse(`${host}:${port}`, error);
      client.end(`HTTP/1.1 ${error instanceof RefusedError ? "403 Forbidden" : "502 Bad Gateway"}\r\n\r\n`);
      return;
    }
    const upstream = connect({ host: address, port });
    track(upstream);
    upstream.setTimeout(60_000, () => upstream.destroy());
    upstream.once("connect", () => {
      upstream.setTimeout(0);
      client.write("HTTP/1.1 200 Connection Established\r\n\r\n");
      if (head.length > 0) upstream.write(head);
      upstream.pipe(client);
      client.pipe(upstream);
    });
    upstream.on("error", () => {
      if (client.writable) client.end("HTTP/1.1 502 Bad Gateway\r\n\r\n");
      client.destroy();
    });
  });
  server.on("connection", track);

  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const port = (server.address() as { port: number }).port;
  return {
    port,
    close: () =>
      new Promise<void>((resolve) => {
        for (const socket of sockets) socket.destroy();
        server.close(() => resolve());
      }),
  };
}
