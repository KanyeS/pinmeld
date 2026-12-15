import type { PageControl } from "@pinmeld/api";
import { describe, expect, it } from "vitest";
import { checkKindOf, controlTarget, groupControls } from "../src/sitemaps/controls";

const control = (k: string, n: string, extra: Partial<PageControl> = {}): PageControl => ({
  k,
  n,
  t: null,
  s: `#${n || k}`,
  ...extra,
});

describe("a page's controls", () => {
  const controls = [
    control("link", "Home"),
    control("button", "Save"),
    control("checkbox", "Gift"),
    control("textbox", "", { i: ["no-label"] }),
    control("link", "Shop"),
    control("tab", "One"),
    control("clickable", "Fake", { i: ["keyboard"] }),
  ];

  it("are grouped in a fixed order, keeping page order, with empty groups left out", () => {
    const groups = groupControls(controls);
    expect(groups.map((g) => g.id)).toEqual(["links", "buttons", "fields", "choices", "menus", "clickable"]);
    expect(groups[0]?.controls.map((c) => c.n)).toEqual(["Home", "Shop"]);
    expect(groups.find((g) => g.id === "fields")?.problems).toBe(1);
  });

  it("are filtered by name, role or selector, or to those with problems", () => {
    expect(groupControls(controls, "sho").flatMap((g) => g.controls.map((c) => c.n))).toEqual(["Shop"]);
    expect(groupControls(controls, "radio").length).toBe(0);
    expect(groupControls(controls, "text field").flatMap((g) => g.controls.map((c) => c.k))).toEqual(["textbox"]);
    expect(groupControls(controls, "", true).flatMap((g) => g.controls.map((c) => c.k))).toEqual([
      "textbox",
      "clickable",
    ]);
  });

  it("keep checklists as the kind of element they are", () => {
    expect(["link", "button", "checkbox", "combobox", "tab", "media", "focusable"].map(checkKindOf)).toEqual([
      "link",
      "button",
      "field",
      "field",
      "button",
      "media",
      "clickable",
    ]);
    expect(controlTarget(control("textbox", ""))).toEqual({ selector: "#textbox", kind: "field", label: null });
  });
});
