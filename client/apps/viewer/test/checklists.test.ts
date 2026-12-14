import type { SiteMapCheckResponse } from "@pinmeld/api";
import { describe, expect, it } from "vitest";
import {
  bySelector,
  countByRoute,
  countBySelector,
  elementName,
  openItems,
  suggestionsFor,
} from "../src/sitemaps/checklists";

const person = { id: "u1", displayName: "Ana" };
let n = 0;
function check(route: string, selector: string, text: string, done = false, position = n): SiteMapCheckResponse {
  n++;
  return {
    id: `c${n}`,
    route,
    selector,
    kind: selector === "body" ? "page" : "field",
    label: selector === "body" ? null : "Email (email)",
    text,
    position,
    createdBy: person,
    createdAt: "2026-12-14T00:00:00Z",
    done: done ? { by: person, at: "2026-12-14T01:00:00Z" } : null,
  };
}

describe("site map checklists", () => {
  const checks = [
    check("/sign-in", "#email", "Error is read out", false, 1),
    check("/sign-in", "#email", "Label stays visible", true, 0),
    check("/sign-in", "body", "Skip link", true),
    check("/search", "#q", "Enter searches"),
  ];

  it("counts by route and by element", () => {
    expect(countByRoute(checks).get("/sign-in")).toEqual({ done: 2, total: 3 });
    expect(countByRoute(checks).get("/search")).toEqual({ done: 0, total: 1 });
    const onPage = bySelector(checks, "/sign-in");
    expect(onPage.get("#email")?.map((c) => c.text)).toEqual(["Label stays visible", "Error is read out"]);
    expect(countBySelector(onPage).get("body")).toEqual({ done: 1, total: 1 });
    expect(bySelector(checks, "/search").has("#email")).toBe(false);
  });

  it("lists what's still open, by route and element", () => {
    const open = openItems(checks);
    expect(open.map((g) => [g.route, g.selector, g.items.length, g.total])).toEqual([
      ["/search", "#q", 1, 1],
      ["/sign-in", "#email", 1, 2],
    ]);
  });

  it("names elements and leaves out suggestions already on the list", () => {
    expect(elementName("field", "Email (email)", "#email")).toBe("Field: Email (email)");
    expect(elementName("link", null, "a#more")).toBe("Link (a#more)");
    expect(elementName("page", null, "body")).toBe("The whole page");
    const existing = [check("/", "#e", "the label stays visible while typing")];
    expect(suggestionsFor("field", existing)).not.toContain("The label stays visible while typing");
    expect(suggestionsFor("field", []).length).toBeGreaterThan(3);
    expect(suggestionsFor("spaceship", [])).toEqual([]);
  });
});
