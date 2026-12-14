import { describe, expect, it } from "vitest";
import { DOCKED_WIDTH, narrowPage } from "../src/live/dock";

describe("narrowPage", () => {
  it("makes room for the docked panel and puts the page's own margin back after", () => {
    const root = document.createElement("div");
    root.style.setProperty("margin-right", "12px");
    narrowPage(true, root);
    expect(root.style.getPropertyValue("margin-right")).toBe(`${DOCKED_WIDTH}px`);
    expect(root.style.getPropertyPriority("margin-right")).toBe("important");
    narrowPage(true, root); // already narrowed: nothing changes
    narrowPage(false, root);
    expect(root.style.getPropertyValue("margin-right")).toBe("12px");
    expect(root.style.getPropertyPriority("margin-right")).toBe("");
  });

  it("leaves no margin behind on a page that had none", () => {
    const root = document.createElement("div");
    narrowPage(true, root);
    narrowPage(false, root);
    expect(root.getAttribute("style") ?? "").toBe("");
  });
});
