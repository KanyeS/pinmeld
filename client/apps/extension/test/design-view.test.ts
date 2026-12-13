import { afterEach, describe, expect, it } from "vitest";
import { type DesignLayout, DesignView } from "../src/live/design-view";

const LAYOUT: DesignLayout = { mode: "onion", opacity: 0.5, split: 0.5, fit: true, offsetX: 0, offsetY: 0 };

/** A 720×1800 frame, rendered at 2x as Pinmeld renders them. */
const bitmap = () => ({ width: 1440, height: 3600 }) as ImageBitmap;

function pageWidth(width: number): void {
  Object.defineProperty(document.documentElement, "clientWidth", { value: width, configurable: true });
}

describe("the design view (a Figma frame over the page)", () => {
  let view: DesignView | null = null;
  afterEach(() => {
    view?.destroy();
    view = null;
  });

  it("is fitted to the page's width, so a point on the page maps to the same place in the frame", () => {
    pageWidth(1440);
    view = new DesignView(bitmap(), 720, LAYOUT);
    expect(view.designPoint(720, 400)).toEqual({ x: 360, y: 200 });
  });

  it("at its own size is centred, and moved by hand", () => {
    pageWidth(1000);
    view = new DesignView(bitmap(), 720, { ...LAYOUT, fit: false, offsetX: 10, offsetY: -20 });
    expect(view.designPoint(150, 80)).toEqual({ x: 0, y: 100 });
  });

  it("takes no clicks and leaves the page when it's put away", () => {
    pageWidth(1440);
    view = new DesignView(bitmap(), 720, { ...LAYOUT, mode: "difference" });
    const host = document.querySelector("pinmeld-design") as HTMLElement;
    expect(host.style.getPropertyValue("pointer-events")).toBe("none");
    expect(host.style.getPropertyValue("mix-blend-mode")).toBe("difference");
    view.layout = { ...LAYOUT, mode: "side" };
    expect(view.designPoint(1, 1)).toBeNull();
    view.destroy();
    view = null;
    expect(document.querySelector("pinmeld-design")).toBeNull();
  });
});
