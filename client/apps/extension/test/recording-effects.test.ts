import { afterEach, describe, expect, it } from "vitest";
import { FADE_MS, fadeOf, keyPress, RecordingEffects } from "../src/live/recording-effects";

describe("recording effects", () => {
  afterEach(() => {
    for (const el of document.querySelectorAll("pinmeld-effects")) el.remove();
  });

  it("keeps a drawn line solid for a moment, then fades it out", () => {
    expect(fadeOf(0)).toBe(1);
    expect(fadeOf(FADE_MS * 0.4)).toBe(1);
    expect(fadeOf(FADE_MS * 0.7)).toBeCloseTo(0.5, 5);
    expect(fadeOf(FADE_MS)).toBe(0);
    expect(fadeOf(FADE_MS * 2)).toBe(0);
  });

  it("is on the page only while it's being recorded", () => {
    const effects = new RecordingEffects();
    effects.toggleDrawing(); // not recording: nothing
    expect(document.querySelector("pinmeld-effects")).toBeNull();

    effects.setRecording(true);
    const layer = document.querySelector("pinmeld-effects") as HTMLElement;
    expect(layer).not.toBeNull();
    // Under Pinmeld's panel, and out of the way of the page unless drawing.
    expect(layer.getAttribute("style")).toContain("z-index:2147483646");
    expect(layer.getAttribute("style")).toContain("pointer-events:none");

    effects.setRecording(false);
    expect(document.querySelector("pinmeld-effects")).toBeNull();
  });

  it("labels key presses: typing as text, shortcuts as keys, password typing as dots", () => {
    const key = (k: string, mods: KeyboardEventInit = {}) => new KeyboardEvent("keydown", { key: k, ...mods });
    expect(keyPress(key("a"))).toEqual({ text: "a", typed: true });
    expect(keyPress(key("A", { shiftKey: true }))).toEqual({ text: "A", typed: true });
    expect(keyPress(key(" "))).toEqual({ text: " ", typed: true });
    expect(keyPress(key("k", { ctrlKey: true, shiftKey: true }))).toEqual({ text: "Ctrl + Shift + K", typed: false });
    expect(keyPress(key("Enter"))).toEqual({ text: "Enter ⏎", typed: false });
    expect(keyPress(key("Tab", { shiftKey: true }))).toEqual({ text: "Shift + Tab ⇥", typed: false });
    expect(keyPress(key("Shift", { shiftKey: true }))).toBeNull();
    expect(keyPress(key("x"), true)).toEqual({ text: "•", typed: true });
  });
});
