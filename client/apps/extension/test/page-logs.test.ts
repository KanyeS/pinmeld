import { afterEach, describe, expect, it, vi } from "vitest";
import { pageLogs } from "../src/live/page-io";

/** A page's own scripts can answer too, with anything: only well-formed entries with this request's nonce count. */
describe("the page's logs", () => {
  let answer: ((e: Event) => void) | null = null;
  const onRequest = (reply: (nonce: string) => unknown[]) => {
    answer = (e) => {
      for (const detail of reply((e as CustomEvent<string>).detail))
        document.dispatchEvent(new CustomEvent("pinmeld:context-response", { detail }));
    };
    document.addEventListener("pinmeld:context-request", answer);
  };
  afterEach(() => {
    if (answer) document.removeEventListener("pinmeld:context-request", answer);
    vi.useRealTimers();
  });

  const error = { level: "error", message: "Boom", at: "2026-12-20T10:00:00Z" };
  const failed = { method: "GET", url: "/api", status: 500, ms: 12, at: "2026-12-20T10:00:00Z" };

  it("keeps the entries that are what they should be, and drops the rest", async () => {
    onRequest((nonce) => [
      JSON.stringify({
        nonce,
        console: [error, null, "text", { ...error, message: { toString: "x" } }],
        network: [failed, { ...failed, status: "500" }, []],
      }),
    ]);
    expect(await pageLogs()).toEqual({ console: [error], network: [failed] });
  });

  it("ignores answers that aren't to this request", async () => {
    vi.useFakeTimers();
    onRequest(() => ["{", "null", JSON.stringify({ nonce: "guess", console: [error] }), undefined]);
    const logs = pageLogs();
    await vi.runAllTimersAsync();
    expect(await logs).toEqual({ console: [], network: [] });
  });

  it("copes with lists that aren't lists", async () => {
    onRequest((nonce) => [JSON.stringify({ nonce, console: 5, network: { length: 1 } })]);
    expect(await pageLogs()).toEqual({ console: [], network: [] });
  });
});
