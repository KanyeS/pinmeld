import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { PanelMover } from "../src/live/panel-mover";

/** Dragging the panel by its header: to the right-hand edge to dock it, and a docked one off the edge to float it. */

let stored: Record<string, unknown>;

beforeEach(() => {
  stored = {};
  vi.stubGlobal("chrome", {
    storage: {
      local: {
        set: vi.fn(async (values: Record<string, unknown>) => {
          Object.assign(stored, values);
        }),
      },
    },
  });
  vi.stubGlobal("innerWidth", 1200);
  vi.stubGlobal("innerHeight", 800);
});
afterEach(() => {
  vi.unstubAllGlobals();
  document.body.innerHTML = "";
});

function setUp(docked: boolean) {
  const host = document.createElement("div");
  host.getBoundingClientRect = () =>
    ({ left: 840, right: 1184, top: 400, bottom: 784, width: 344, height: 384 }) as DOMRect;
  const header = document.createElement("div");
  header.className = "header";
  header.setPointerCapture = vi.fn();
  host.append(header);
  document.body.append(host);
  const onChange = vi.fn();
  const mover = new PanelMover(host, vi.fn(), onChange);
  mover.restore({ panelPinned: false, panelDocked: docked });
  mover.place(docked);
  return { host, header, mover, onChange };
}

const pointer = (type: string, clientX: number, clientY: number) =>
  new PointerEvent(type, { clientX, clientY, button: 0, bubbles: true });

function drag(header: HTMLElement, mover: PanelMover, from: [number, number], to: [number, number]) {
  const down = pointer("pointerdown", ...from);
  Object.defineProperty(down, "currentTarget", { value: header });
  Object.defineProperty(down, "target", { value: header });
  mover.startDrag(down);
  window.dispatchEvent(pointer("pointermove", ...to));
  return () => window.dispatchEvent(pointer("pointerup", ...to));
}

describe("PanelMover", () => {
  it("shows where it will dock at the right-hand edge, and docks there when let go of", async () => {
    const { host, header, mover } = setUp(false);
    const letGo = drag(header, mover, [900, 410], [1190, 300]);
    expect(host.hasAttribute("data-dock-target")).toBe(true);
    letGo();
    expect(host.hasAttribute("data-dock-target")).toBe(false);
    expect(mover.docked).toBe(true);
    expect(stored.panelDocked).toBe(true);
  });

  it("just moves when let go of away from the edge", () => {
    const { header, mover } = setUp(false);
    drag(header, mover, [900, 410], [700, 300])();
    expect(mover.docked).toBe(false);
    expect(stored.panelPosition).toBeDefined();
  });

  it("floats a docked panel dragged far enough off the edge, where it's let go of", () => {
    const { host, header, mover } = setUp(true);
    const letGo = drag(header, mover, [1000, 20], [700, 200]);
    expect(host.hasAttribute("data-undock-target")).toBe(true);
    letGo();
    expect(mover.docked).toBe(false);
    expect(stored.panelDocked).toBe(false);
    expect(stored.panelPosition).toEqual({ right: 1200 - 700 - 40, bottom: 800 - 200 - 420 });
  });

  it("stays docked after a small drag, which is still a click on the header", () => {
    const { header, mover } = setUp(true);
    drag(header, mover, [1000, 20], [970, 25])();
    expect(mover.docked).toBe(true);
    expect(mover.justDragged).toBe(false);
  });
});
