import { renderMarkdown } from "@pinmeld/docs/reading";
import { describe, expect, it } from "vitest";
import type { DocTree } from "../src/docs/docsApi";
import { linkTarget, linkTitles } from "../src/docs/links";

const link = (target: string, embed = false) =>
  ({ target, heading: null, alias: null, commentId: null, taskKey: null, embed }) as Parameters<typeof linkTarget>[2];

const own = (id: string, title: string) => ({
  id,
  title,
  folder: "",
  projectId: null,
  tags: [],
  updatedAt: "2026-12-13T00:00:00Z",
});

const elsewhere = (id: string, title: string, org: { id: string; name: string }, projectId: string | null = null) => ({
  id,
  title,
  folder: "",
  projectId,
  organization: org,
  kind: "doc" as const,
  updatedAt: "2026-12-13T00:00:00Z",
});

describe("a vault's links", () => {
  const acme = { id: "acme", name: "Acme" };
  const zeta = { id: "zeta", name: "Zeta" };
  const tree: Pick<DocTree, "docs" | "elsewhere"> = {
    docs: [own("v1", "Diary")],
    elsewhere: [
      elsewhere("a1", "Roadmap", acme, "checkout"),
      elsewhere("a2", "Roadmap", acme),
      elsewhere("z1", "Roadmap", zeta),
      elsewhere("z2", "Pricing", zeta),
    ],
  };

  it("mean the vault's own doc first", () => {
    expect(linkTarget(tree, "vault", link("Diary"))).toEqual({ id: "v1", orgId: "vault", kind: "doc", title: "Diary" });
  });

  it("then a doc in the first organisation (by name) that has one, General first", () => {
    expect(linkTarget(tree, "vault", link("Roadmap"))).toEqual({
      id: "a2",
      orgId: "acme",
      kind: "doc",
      title: "Roadmap",
      elsewhere: "Acme",
    });
    expect(linkTarget(tree, "vault", link("Pricing"))?.orgId).toBe("zeta");
    expect(linkTarget(tree, "vault", link("Nowhere"))).toBeNull();
  });

  it("find boards and kanbans by name the same way, for doc logic", () => {
    const kanban = { ...elsewhere("k1", "Launch", zeta), kind: "kanban" as const };
    const withKanban = { docs: tree.docs, elsewhere: [...tree.elsewhere!, kanban] };
    expect(linkTarget(withKanban, "vault", link("Launch"))).toMatchObject({ id: "k1", orgId: "zeta", kind: "kanban" });
  });

  it("don't reach anywhere from an ordinary organisation", () => {
    expect(linkTarget({ docs: tree.docs }, "org", link("Roadmap"))).toBeNull();
  });

  it("suggest the organisations' docs after the vault's", () => {
    expect(linkTitles(tree).map((d) => d.title)).toEqual(["Diary", "Roadmap", "Roadmap", "Roadmap", "Pricing"]);
  });
});

describe("![[Doc]] in the reading view", () => {
  it("is a placeholder for the doc's text, naming the organisation when it's another", () => {
    const html = renderMarkdown("![[Roadmap]]\n\n[[Roadmap]]\n\n![[Here]]", {
      doc: (l) =>
        l.target === "Roadmap"
          ? { href: "/orgs/acme/docs/a2", embed: "a2", elsewhere: "Acme" }
          : { href: "/orgs/v/docs/v2", embed: "v2" },
    });
    expect(html).toContain(
      '<span class="doc-doc-embed" data-embed-id="a2" data-title="Roadmap" data-elsewhere="Acme">',
    );
    expect(html).toContain(
      '<a class="doc-wikilink doc-wikilink-elsewhere" href="/orgs/acme/docs/a2" title="In Acme">Roadmap</a>',
    );
    expect(html).toContain('<span class="doc-doc-embed" data-embed-id="v2" data-title="Here">');
  });

  it("is only a link for guests, so a shared doc never shows another", () => {
    const html = renderMarkdown("![[Roadmap]]", { guest: true, doc: () => ({ href: "/x", embed: "a2" }) });
    expect(html).not.toContain("data-embed-id");
  });
});
