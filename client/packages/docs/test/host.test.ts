import { afterEach, describe, expect, it } from "vitest";
import { commentUrlPattern } from "../src/docMarkdown";
import { isDesktop, publicOrigin } from "../src/host";

describe("host", () => {
  afterEach(() => {
    globalThis.__PINMELD_DESKTOP__ = undefined;
  });

  it("is the page's own origin in a browser", () => {
    expect(isDesktop()).toBe(false);
    expect(publicOrigin()).toBe(location.origin);
  });

  it("is the server's origin in the desktop app", () => {
    globalThis.__PINMELD_DESKTOP__ = { serverOrigin: "https://pinmeld.example", platform: "linux", version: "0.1.0" };
    expect(isDesktop()).toBe(true);
    expect(publicOrigin()).toBe("https://pinmeld.example");
  });

  it("recognises comment links to the server, not to the app's own origin, in the desktop app", () => {
    globalThis.__PINMELD_DESKTOP__ = { serverOrigin: "https://pinmeld.example", platform: "windows", version: "0.1.0" };
    const id = "0193d000-0000-7000-8000-00000000de01";
    expect(commentUrlPattern().exec(`https://pinmeld.example/comments/${id}`)?.[1]).toBe(id);
    expect(commentUrlPattern().exec(`${location.origin}/comments/${id}`)).toBeNull();
  });
});
