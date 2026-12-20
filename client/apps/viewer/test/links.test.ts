import { describe, expect, it } from "vitest";
import { resolveLink, spaceOf, summaryDocs } from "../src/docs/links";
import type { DocSummary } from "../src/lib/docsApi";

const doc = (id: string, title: string, folder = "", projectId: string | null = null): DocSummary => ({
  id,
  title,
  folder,
  projectId,
  tags: [],
  updatedAt: "2026-12-04T00:00:00Z",
});

const link = (target: string) =>
  ({ target, heading: null, alias: null, commentId: null, taskKey: null, embed: false }) as Parameters<
    typeof resolveLink
  >[1];

describe("resolveLink across spaces", () => {
  const docs = [
    doc("g", "Spec"),
    doc("p", "Spec", "", "checkout"),
    doc("q", "Spec", "", "billing"),
    doc("n", "Notes", "", "checkout"),
  ];

  it("prefers the linking doc's own space, then General, then other products", () => {
    expect(resolveLink(docs, link("Spec"), "checkout")?.id).toBe("p");
    expect(resolveLink(docs, link("Spec"), null)?.id).toBe("g");
    expect(resolveLink(docs, link("Spec"), "design")?.id).toBe("g");
    expect(resolveLink(docs, link("Notes"), null)?.id).toBe("n");
  });

  it("does the same for links by path", () => {
    const byPath = [doc("g", "Roadmap", "Plans"), doc("p", "Roadmap", "Plans", "checkout")];
    expect(resolveLink(byPath, link("Plans/Roadmap"), "checkout")?.id).toBe("p");
    expect(resolveLink(byPath, link("plans/roadmap"))?.id).toBe("g");
  });

  it("finds a doc's space in the tree", () => {
    expect(spaceOf({ docs }, "p")).toBe("checkout");
    expect(spaceOf({ docs }, "g")).toBeNull();
    expect(spaceOf({ docs }, "missing")).toBeNull();
  });
});

describe("summaryDocs", () => {
  it("names only General's docs and the container's own product's", () => {
    const docs = [doc("g", "Spec"), doc("p", "Plan", "", "checkout"), doc("q", "Bills", "", "billing")];
    expect([...summaryDocs({ docs }, null).keys()]).toEqual(["g"]);
    expect([...summaryDocs({ docs }, "checkout").keys()]).toEqual(["g", "p"]);
  });
});
