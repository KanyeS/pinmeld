import http from "node:http";
import { connect } from "node:net";
import { afterAll, beforeAll, describe, expect, it } from "vitest";
import { destination, isPublicAddress, RefusedError, startProxy } from "../src/proxy";
import { publishes } from "../src/run";
import { base32, totp } from "../src/totp";

describe("which addresses pages may reach", () => {
  it("only public ones", () => {
    for (const inside of [
      "127.0.0.1",
      "10.1.2.3",
      "172.17.0.2",
      "192.168.1.1",
      "169.254.169.254",
      "100.64.0.1",
      "0.0.0.0",
      "224.0.0.1",
      "255.255.255.255",
      "::1",
      "::",
      "fd00::1",
      "fe80::1",
      "::ffff:127.0.0.1",
      "::ffff:169.254.169.254",
      "0:0:0:0:0:ffff:7f00:1",
      "::FFFF:10.0.0.1",
      "64:ff9b::a9fe:a9fe",
      "not an address",
    ])
      expect(isPublicAddress(inside), inside).toBe(false);
    for (const outside of ["93.184.216.34", "1.1.1.1", "15.135.205.76", "2606:4700::1111"])
      expect(isPublicAddress(outside), outside).toBe(true);
  });

  it("refuses names that point inside, even when another of their addresses is public", async () => {
    const resolve = async (host: string) =>
      ({
        "public.example": ["93.184.216.34"],
        "sneaky.example": ["93.184.216.34", "10.0.0.5"],
        "meta.example": ["169.254.169.254"],
      })[host] ?? [];
    expect(await destination("public.example", 443, { resolve })).toBe("93.184.216.34");
    await expect(destination("sneaky.example", 443, { resolve })).rejects.toBeInstanceOf(RefusedError);
    await expect(destination("meta.example", 80, { resolve })).rejects.toBeInstanceOf(RefusedError);
    await expect(destination("nowhere.example", 443, { resolve })).rejects.toBeInstanceOf(RefusedError);
    await expect(destination("[::1]", 443)).rejects.toBeInstanceOf(RefusedError);
    // Web ports only.
    await expect(destination("public.example", 22, { resolve })).rejects.toBeInstanceOf(RefusedError);
    // Unless allowed by host and port (local development).
    expect(await destination("127.0.0.1", 5173, { allow: ["127.0.0.1:5173"] })).toBe("127.0.0.1");
    await expect(destination("127.0.0.1", 8080, { allow: ["127.0.0.1:5173"] })).rejects.toBeInstanceOf(RefusedError);
  });
});

describe("the proxy", () => {
  let internal: http.Server;
  let internalPort = 0;
  let hits = 0;
  beforeAll(async () => {
    internal = http.createServer((_, response) => {
      hits++;
      response.end("secret");
    });
    await new Promise<void>((resolve) => internal.listen(0, "127.0.0.1", resolve));
    internalPort = (internal.address() as { port: number }).port;
  });
  afterAll(() => new Promise<void>((resolve) => internal.close(() => resolve())));

  const viaProxy = (proxyPort: number, url: string) =>
    new Promise<number>((resolve, reject) => {
      const request = http.request({ host: "127.0.0.1", port: proxyPort, method: "GET", path: url }, (response) => {
        response.resume();
        resolve(response.statusCode ?? 0);
      });
      request.on("error", reject);
      request.end();
    });

  const tunnel = (proxyPort: number, target: string) =>
    new Promise<string>((resolve, reject) => {
      const socket = connect(proxyPort, "127.0.0.1", () =>
        socket.write(`CONNECT ${target} HTTP/1.1\r\nHost: ${target}\r\n\r\n`),
      );
      socket.once("data", (data) => {
        resolve(data.toString().split("\r\n")[0]!);
        socket.destroy();
      });
      socket.on("error", reject);
    });

  it("refuses the machine's own services, by plain http and by tunnel", async () => {
    const refused: string[] = [];
    const proxy = await startProxy({ onRefused: (where) => refused.push(where) });
    try {
      expect(await viaProxy(proxy.port, `http://127.0.0.1:${internalPort}/`)).toBe(403);
      expect(await viaProxy(proxy.port, "http://169.254.169.254/latest/meta-data/")).toBe(403);
      expect(await viaProxy(proxy.port, `http://localhost:${internalPort}/`)).toBe(403);
      expect(await tunnel(proxy.port, `127.0.0.1:${internalPort}`)).toMatch(/^HTTP\/1\.1 403/);
      expect(await tunnel(proxy.port, `[::1]:${internalPort}`)).toMatch(/^HTTP\/1\.1 403/);
      // The proxy itself is on loopback too.
      expect(await viaProxy(proxy.port, `http://127.0.0.1:${proxy.port}/`)).toBe(403);
      expect(hits).toBe(0);
      expect(refused).toContain(`127.0.0.1:${internalPort}`);
    } finally {
      await proxy.close();
    }
  });

  it("lets through what's allowed", async () => {
    const proxy = await startProxy({ allow: [`127.0.0.1:${internalPort}`] });
    try {
      expect(await viaProxy(proxy.port, `http://127.0.0.1:${internalPort}/`)).toBe(200);
      expect(await tunnel(proxy.port, `127.0.0.1:${internalPort}`)).toBe("HTTP/1.1 200 Connection Established");
    } finally {
      await proxy.close();
    }
  });
});

describe("one-time codes", () => {
  it("match RFC 6238's examples", () => {
    // RFC 6238 appendix B, SHA-1, with the last 6 of its 8 digits.
    const secret = Buffer.from("12345678901234567890");
    expect(totp(secret, 59_000)).toBe("287082");
    expect(totp(secret, 1_111_111_109_000)).toBe("081804");
    expect(totp(secret, 2_000_000_000_000)).toBe("279037");
    expect(totp(secret, 59_000, 8)).toBe("94287082");
  });

  it("read base32 secrets as authenticator apps show them", () => {
    expect(base32("GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ")?.toString()).toBe("12345678901234567890");
    expect(base32("not base32!")).toBeNull();
  });
});

describe("verification", () => {
  it("needs the map's own line in pinmeld.txt", () => {
    expect(publishes("# Pinmeld\npinmeld-site-map: abc123\n", "abc123")).toBe(true);
    expect(publishes("pinmeld-site-map: abc1234", "abc123")).toBe(false);
    expect(publishes(null, "abc123")).toBe(false);
  });
});
