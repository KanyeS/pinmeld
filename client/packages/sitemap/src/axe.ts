/** Runs the axe accessibility checks in a page. */

/** One accessibility rule axe-core found broken on a page, with up to five of the elements. */
export interface AxeViolation {
  id: string;
  /** minor, moderate, serious or critical. */
  impact: string;
  help: string;
  url: string;
  /** How many elements break it in all. */
  count: number;
  nodes: { s: string; html: string; r: [number, number, number, number] | null }[];
}

/**
 * Runs axe-core in the crawled page, after its script has been injected: WCAG 2 A and AA rules and best practices. Like
 * collectPage, it must not use anything from outside its own body.
 */
export async function runAxe(): Promise<AxeViolation[] | string> {
  const axe = (globalThis as unknown as { axe?: { run: (ctx: unknown, options: unknown) => Promise<unknown> } }).axe;
  if (!axe) return "axe-core didn't load in the page.";
  const short = (s: string, n: number) => {
    const t = s.replace(/\s+/g, " ").trim();
    return t.length > n ? `${t.slice(0, n - 1)}…` : t;
  };
  try {
    const results = (await axe.run(document, {
      runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] },
      resultTypes: ["violations"],
    })) as {
      violations: {
        id: string;
        impact: string | null;
        help: string;
        helpUrl: string;
        nodes: { target: unknown[]; html: string }[];
      }[];
    };
    return results.violations.slice(0, 40).map((v) => ({
      id: v.id,
      impact: v.impact ?? "minor",
      help: short(v.help, 200),
      url: v.helpUrl,
      count: v.nodes.length,
      nodes: v.nodes.slice(0, 5).map((n) => {
        const selector = n.target.filter((t): t is string => typeof t === "string").at(-1) ?? "";
        let r: [number, number, number, number] | null = null;
        try {
          const b = selector ? document.querySelector(selector)?.getBoundingClientRect() : null;
          if (b && b.width > 0 && b.height > 0) {
            r = [Math.round(b.left + scrollX), Math.round(b.top + scrollY), Math.round(b.width), Math.round(b.height)];
          }
        } catch {
          // A selector this document can't parse (inside a shadow root): no box.
        }
        return { s: short(selector, 300), html: short(n.html, 200), r };
      }),
    }));
  } catch (error) {
    return error instanceof Error ? error.message : String(error);
  }
}
