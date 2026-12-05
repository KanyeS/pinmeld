import { afterEach, describe, expect, it, vi } from "vitest";
import { followColorScheme, parseThemeChoice, setThemeChoice } from "../src/theme";

function systemDark(matches: boolean) {
  const listeners = new Set<() => void>();
  const media = {
    matches,
    addEventListener: (_: string, l: () => void) => listeners.add(l),
    removeEventListener: (_: string, l: () => void) => listeners.delete(l),
  };
  vi.stubGlobal("matchMedia", () => media);
  return (next: boolean) => {
    media.matches = next;
    for (const l of listeners) l();
  };
}

afterEach(() => {
  setThemeChoice("system");
  vi.unstubAllGlobals();
});

describe("theme", () => {
  it("follows the system's dark mode by default", () => {
    const change = systemDark(true);
    const host = document.createElement("div");
    followColorScheme(host);
    expect(host.classList.contains("dark")).toBe(true);
    change(false);
    expect(host.classList.contains("dark")).toBe(false);
  });

  it("keeps to a chosen theme whatever the system says", () => {
    const change = systemDark(false);
    const host = document.createElement("div");
    followColorScheme(host);
    setThemeChoice("dark");
    expect(host.classList.contains("dark")).toBe(true);
    change(false);
    expect(host.classList.contains("dark")).toBe(true);
    setThemeChoice("light");
    change(true);
    expect(host.classList.contains("dark")).toBe(false);
    setThemeChoice("system");
    expect(host.classList.contains("dark")).toBe(true);
  });

  it("stops following when asked", () => {
    systemDark(false);
    const host = document.createElement("div");
    const stop = followColorScheme(host);
    stop();
    setThemeChoice("dark");
    expect(host.classList.contains("dark")).toBe(false);
  });

  it("reads anything unknown as system", () => {
    expect(parseThemeChoice("dark")).toBe("dark");
    expect(parseThemeChoice("light")).toBe("light");
    expect(parseThemeChoice(undefined)).toBe("system");
    expect(parseThemeChoice("purple")).toBe("system");
  });
});
