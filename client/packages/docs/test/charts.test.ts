import { describe, expect, it } from "vitest";
import { type ExportContext, portableMarkdown } from "../src/docExport";
import { extractLinks, parseLink } from "../src/docMarkdown";
import { renderMarkdown } from "../src/reading";

const SNAPSHOT = "5f0e3c49-7f15-4a8e-9c1e-2d6a1b3c4d5e";

describe("charts in docs", () => {
  it("reads ![[metric:Name@range]] and ![[snapshot:id]], and nothing that isn't one", () => {
    const live = parseLink("metric: Weekly signups @30D", true, 0, 1);
    expect(live).toMatchObject({ metric: "Weekly signups", range: "30d", target: null, embed: true });
    expect(parseLink("metric:Signups", true, 0, 1)).toMatchObject({ metric: "Signups", range: null });
    expect(parseLink("metric:Signups@soon", true, 0, 1)).toBeNull();
    expect(parseLink("metric:", true, 0, 1)).toBeNull();
    expect(parseLink(`snapshot:${SNAPSHOT.toUpperCase()}|Q3`, true, 0, 1)).toMatchObject({
      snapshotId: SNAPSHOT,
      alias: "Q3",
    });
    expect(parseLink("snapshot:last-week", true, 0, 1)).toBeNull();
    // Never links to docs, so they make no backlinks.
    expect(extractLinks("![[metric:Signups]] [[Roadmap]]").map((l) => l.target)).toEqual([null, "Roadmap"]);
  });

  it("leaves a place for each chart; guests get only frozen ones", () => {
    const text = `![[metric:Signups@7d]]\n\n![[snapshot:${SNAPSHOT}]]`;
    const member = renderMarkdown(text, { doc: () => null });
    expect(member).toContain('data-metric="Signups" data-range="7d" data-raw="![[metric:Signups@7d]]"');
    expect(member).toContain(`data-snapshot-id="${SNAPSHOT}"`);
    const guest = renderMarkdown(text, { doc: () => null, guest: true });
    expect(guest).not.toContain("data-metric");
    expect(guest).toContain("Signups (chart)");
    expect(guest).toContain(`data-snapshot-id="${SNAPSHOT}"`);
  });

  it("exports a chart as its own block, or its name when it can't be looked up", () => {
    const context: ExportContext = {
      doc: () => null,
      comment: (id) => ({ label: "", url: id }),
      task: () => null,
      person: () => undefined,
      chart: (link) => (link.metric === "Signups" ? "**Signups** · Last 7 days\n\n| Time | Signups |" : null),
    };
    expect(portableMarkdown("Look: ![[metric:Signups]] and ![[metric:Gone]]", context)).toBe(
      "Look: \n\n**Signups** · Last 7 days\n\n| Time | Signups |\n\n and Gone",
    );
  });
});
