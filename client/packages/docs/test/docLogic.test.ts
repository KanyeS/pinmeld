import { describe, expect, it } from "vitest";
import { evaluate, type LogicSources, MAX_WORK, Pending, type Value, withRef } from "../src/docExpressions";
import { applyLogic, MAX_ITERATIONS, parseHeader } from "../src/docLogic";
import { renderMarkdown } from "../src/reading";

const NOW = new Date(2026, 11, 13);
const render = (text: string, extra: Partial<Parameters<typeof renderMarkdown>[1]> = {}) =>
  renderMarkdown(text, { doc: (l) => (l.target ? { href: `/d/${l.target}` } : null), ...extra });
const ev = (src: string, vars: Record<string, Value> = {}) => evaluate(src, (n) => vars[n]);
/** The lines a doc comes to, with what each {{ }} came to. */
const shown = (text: string) => {
  const out = applyLogic(text, { now: NOW });
  return out.text
    .replace(/\uE000(\d+)\uE000/g, (_, n: string) => {
      const mark = out.marks[Number(n)]!;
      return mark.kind === "value" ? String(mark.value) : `!${mark.kind}`;
    })
    .split("\n")
    .filter((l) => l !== "");
};

describe("the header", () => {
  it("reads key: value lines", () => {
    expect(parseHeader('---\nplan: pro\nseats: 12\nbeta: true\nname: "A: b"\ntags: [1, "x"]\n---\n# Hi')).toEqual({
      vars: { plan: "pro", seats: 12, beta: true, name: "A: b", tags: [1, "x"] },
      lines: 7,
    });
  });

  it("isn't one when a line isn't key: value (a divider and a heading)", () => {
    expect(parseHeader("---\nSome text\n---")).toBeNull();
    expect(parseHeader("text\n---\na: b\n---")).toBeNull();
  });

  it("is hidden when the doc is shown", () => {
    expect(render("---\nplan: pro\n---\nOn {{ plan }}.")).toBe("<p>On pro.</p>\n");
  });
});

describe("expressions", () => {
  it("does sums without float noise", () => {
    expect(render("{{ 0.1 + 0.2 }} {{ 2 * (3 + 4) }} {{ 7 % 3 }} {{ -2 }}")).toBe("<p>0.3 14 1 -2</p>\n");
  });

  it("compares, and/or/not, ?:", () => {
    expect(ev('plan == "pro" and seats > 10', { plan: "pro", seats: 12 })).toBe(true);
    expect(ev("not beta || false", { beta: true })).toBe(false);
    expect(ev('x ? "yes" : "no"', { x: 0 })).toBe("no");
    expect(ev('"b" in ["a", "b"]')).toBe(true);
    expect(ev('"ell" in "hello"')).toBe(true);
    expect(ev('name or "nobody"', { name: "" })).toBe("nobody");
  });

  it("only works out what it needs", () => {
    expect(ev("false and missing")).toBe(false);
    expect(ev("true ? 1 : missing")).toBe(1);
  });

  it("reads fields and indexes", () => {
    const vars = { o: { a: { b: [10, 20, 30] } } };
    expect(ev("o.a.b[1]", vars)).toBe(20);
    expect(ev("o.a.b[-1]", vars)).toBe(30);
    expect(ev('o["a"].b.size', vars)).toBe(3);
    expect(ev("o.nope", vars)).toBeNull();
  });

  it("has functions", () => {
    expect(ev("round(2.456, 2)")).toBe(2.46);
    expect(ev("sum([1, 2, 3])")).toBe(6);
    expect(ev('join(map(where(xs, "on"), "n"), "+")', { xs: [{ n: 1, on: true }, { n: 2 }, { n: 3, on: 1 }] })).toBe(
      "1+3",
    );
    expect(ev('sort_by(xs, "n")', { xs: [{ n: 3 }, { n: 1 }] })).toEqual([{ n: 1 }, { n: 3 }]);
    expect(
      evaluate('days_until("2026-12-25")', () => undefined, { noSources: "", now: NOW, work: { left: MAX_WORK } }),
    ).toBe(12);
  });

  it("says what's wrong, in the doc", () => {
    const html = render("Hi {{ nmae }}");
    expect(html).toContain('class="doc-logic-error"');
    expect(html).toContain("Nothing is called nmae");
    expect(render("{{ a = 1 }}")).toContain("Use == to compare.");
    expect(render("{{ 1 / 0 }}")).toContain("divide by zero");
  });

  it("shows data as text, never as Markdown or HTML", () => {
    const html = render('---\nx: "<b>*hi*</b> [[Secret]]"\n---\n{{ x }}');
    expect(html).toContain("&lt;b&gt;*hi*&lt;/b&gt; [[Secret]]");
    expect(html).not.toContain("<b>");
    expect(html).not.toContain("doc-wikilink");
  });
});

describe("{% if %}", () => {
  const doc = (plan: string) =>
    `---\nplan: ${plan}\n---\n{% if plan == "pro" %}\nPro\n{% elif plan == "team" %}\nTeam\n{% else %}\nFree\n{% endif %}\nEnd`;

  it("shows one branch", () => {
    expect(shown(doc("pro"))).toEqual(["Pro", "End"]);
    expect(shown(doc("team"))).toEqual(["Team", "End"]);
    expect(shown(doc("free"))).toEqual(["Free", "End"]);
  });

  it("nests", () => {
    const text = "{% if true %}\nA\n{% if false %}\nB\n{% endif %}\nC\n{% endif %}";
    expect(shown(text)).toEqual(["A", "C"]);
  });

  it("joins the lines around it, as if it weren't there", () => {
    expect(render("One\n{% if false %}\nTwo\n{% endif %}\nThree")).toBe("<p>One<br>\nThree</p>\n");
  });

  it("says when one isn't closed or is in the wrong place", () => {
    expect(render("{% if true %}\nA")).toContain("has no {% endif %}");
    expect(render("{% endif %}")).toContain("without a {% if %}");
    expect(render("A {% if x %} B")).toContain("goes on a line of its own");
    expect(render("{% if nope %}\nA\n{% endif %}")).toContain("Nothing is called nope");
  });

  it("leaves code alone", () => {
    const html = render("```\n{% if false %}\n{{ 1 + 1 }}\n```\n`{{ 2 }}` and \\{{ 3 }}");
    expect(html).toContain("{% if false %}\n{{ 1 + 1 }}");
    expect(html).toContain("<code>{{ 2 }}</code>");
    expect(html).toContain("{{ 3 }}");
  });
});

describe("{% for %}", () => {
  it("repeats lines for each item, with loop.index", () => {
    const text =
      '---\nsteps: ["Design", "Build", "Ship"]\n---\n{% for s in steps %}\n1. {{ s }} ({{ loop.index }} of {{ loop.length }})\n{% endfor %}';
    expect(render(text)).toBe(
      "<ol>\n<li>Design (1 of 3)</li>\n<li>Build (2 of 3)</li>\n<li>Ship (3 of 3)</li>\n</ol>\n",
    );
    // What {{ }} comes to is never Markdown, so it can't start a list.
    expect(render("{% for s in [1] %}\n{{ loop.index }}. x\n{% endfor %}")).toBe("<p>1. x</p>\n");
  });

  it("takes limit, offset and reversed, and an else for nothing", () => {
    const text = "{% for n in [1,2,3,4,5] offset: 1 limit: 2 reversed %}\n{{ n }}\n{% endfor %}";
    expect(shown(text)).toEqual(["3", "2"]);
    expect(shown("{% for n in [] %}\n{{ n }}\n{% else %}\nNone\n{% endfor %}")).toEqual(["None"]);
  });

  it("walks an object's keys and values", () => {
    const text =
      '```json data=prices\n{"basic": 5, "pro": 12}\n```\n{% for p in prices %}\n{{ p.key }} {{ p.value }}\n{% endfor %}';
    expect(render(text)).toContain("<p>basic 5<br>\npro 12</p>");
  });

  it("stops after so many times round", () => {
    const vars = Array.from({ length: 50 }, (_, i) => i);
    const text = `---\nxs: ${JSON.stringify(vars)}\n---\n{% for a in xs %}\n{% for b in xs %}\n.\n{% endfor %}\n{% endfor %}`;
    const out = applyLogic(text);
    expect(out.text.split("\n").filter((l) => l === ".").length).toBeLessThan(MAX_ITERATIONS);
    expect(render(text)).toContain(`Loops stop after ${MAX_ITERATIONS}`);
  });

  it("maps its lines back to the doc's, and its checkboxes can't be ticked", () => {
    const text = "# T\n{% for t in [1, 2] %}\n- [ ] Item {{ t }}\n{% endfor %}\n- [ ] Own";
    const html = render(text, { sourceLines: true, tickable: true });
    expect(html.match(/data-line="2" disabled/g)?.length).toBe(2);
    expect(html).toContain('data-line="4" aria-label');
    expect(html).toContain('<h1 data-src-line="0" data-src-end="1">T</h1>');
  });
});

describe("data blocks", () => {
  it("are folded away and readable by name", () => {
    const html = render('```json data=team\n[{"name": "Ada"}, {"name": "Lin"}]\n```\n{{ join(map(team, "name")) }}');
    expect(html).toContain(
      '<details class="doc-data"><summary>Data: <code>team</code> <span class="doc-data-size">2 items</span>',
    );
    expect(html).toContain("<p>Ada, Lin</p>");
  });

  it("say when they aren't JSON", () => {
    expect(render("```json data=x\n{oops}\n```")).toContain("Not valid JSON");
  });
});

describe("Pinmeld data", () => {
  const sources = (pending = false): LogicSources => ({
    docs: () => [withRef({ title: "Roadmap", folder: "Plans", tags: ["launch"] }, { doc: "Plans/Roadmap" })],
    tasks: () => {
      if (pending) throw new Pending();
      return [withRef({ key: "WEB-1", title: "Fix nav", status: "todo" }, { task: "WEB-1" })];
    },
    board: () => [],
  });

  it("links docs and tasks", () => {
    const html = render('{% for d in docs("#launch") %}\n- {{ d }}\n{% endfor %}\n{{ tasks("Web").first }}', {
      sources: sources(),
    });
    expect(html).toContain('<a class="doc-wikilink" href="/d/Plans/Roadmap">Roadmap</a>');
    expect(html).toContain('data-task-key="WEB-1">WEB-1 Fix nav</a>');
  });

  it("says Loading… until it's there", () => {
    expect(render('{{ len(tasks("Web")) }}', { sources: sources(true) })).toContain("Loading…");
    expect(render('{% for t in tasks("Web") %}\nx\n{% endfor %}', { sources: sources(true) })).toContain("Loading…");
  });

  it("isn't there on shared links", () => {
    const html = render("{{ len(docs()) }}", { sources: sources(), guest: true });
    expect(html).toContain("isn&#39;t shown on shared links");
  });
});

describe("{{ }} in [[links]]", () => {
  it("is part of the link: a countdown's moment and name, a doc, a task", () => {
    const html = render(
      '---\nlaunch: "2027-01-31 17:00 UTC"\nname: Launch\n---\n![[countdown:{{ launch }}|{{ name }}]]',
    );
    expect(html).toContain(
      'data-countdown-at="2027-01-31T17:00:00Z" data-title="Launch">Launch: 2027-01-31 17:00 UTC<',
    );
    expect(render("---\nplan: Roadmap\n---\nSee [[{{ plan }}|the plan]].")).toBe(
      '<p>See <a class="doc-wikilink" href="/d/Roadmap">the plan</a>.</p>\n',
    );
    const list = render('{% for d in ["2027-01-31", "2027-03-01"] %}\n- [[countdown:{{ d }}]]\n{% endfor %}');
    expect(list.match(/class="doc-countdown"/g)).toHaveLength(2);
  });

  it("can't break out of the link, and a value that isn't one leaves it as text", () => {
    const html = render('---\nx: "a]] [[b"\n---\n[[{{ x }}]]');
    expect(html.match(/class="doc-wikilink"/g)).toHaveLength(1);
    expect(html).toContain('href="/d/a     b"');
    expect(render("![[countdown:{{ nope }}]]")).not.toContain("doc-countdown");
  });
});

describe("long or broken input", () => {
  /** Ran in quadratic time before: each would take seconds at this length. */
  const fast = (run: () => unknown) => {
    const started = performance.now();
    run();
    expect(performance.now() - started).toBeLessThan(500);
  };

  it("reads lines of unclosed tags, spaces and header keys in one pass", () => {
    fast(() => applyLogic(`${"{{{{a".repeat(20_000)}\n${"{%a".repeat(20_000)}`));
    fast(() => applyLogic(`{% for x in a${" ".repeat(50_000)}!%}\n{% endfor %}`));
    fast(() => applyLogic(`{% for x in list${" ".repeat(50_000)}limit:%}\n{% endfor %}`));
    fast(() => parseHeader(`---\nA:${"\t".repeat(50_000)}x\n---`));
  });

  it("still reads loops' options and header keys", () => {
    expect(parseHeader("---\nname :   Ana  \n---")?.vars).toEqual({ name: "Ana" });
    const spaced = "{% for n in   [1,2,3,4,5]   offset: 1    limit: 2   reversed   %}\n{{ n }}\n{% endfor %}";
    const tight = "{% for n in [1,2,3,4,5] offset: 1 limit: 2 reversed %}\n{{ n }}\n{% endfor %}";
    expect(shown(spaced)).toEqual(["3", "2"]);
    expect(shown(tight)).toEqual(["3", "2"]);
  });
});

describe("docs that ask for too much", () => {
  const block = (json: string) => `\`\`\`json data=d\n${json}\n\`\`\`\n`;
  const errors = (text: string) => applyLogic(text).marks.flatMap((m) => (m.kind === "error" ? [m.message] : []));
  const numbers = (n: number) => JSON.stringify(Array.from({ length: n }, (_, i) => i));

  it("stops at blocks nested too deep, rather than failing to show the doc", () => {
    const nested = (open: string, close: string) => `${`${open}\n`.repeat(20_000)}x\n${`${close}\n`.repeat(20_000)}`;
    expect(errors(nested("{% if true %}", "{% endif %}"))).toEqual(["Too deep: at most 100 blocks inside each other."]);
    expect(errors(nested("{% for a in [1] %}", "{% endfor %}"))).toEqual([
      "Too deep: at most 100 blocks inside each other.",
    ]);
  });

  it("refuses data nested too deep", () => {
    const { dataErrors } = applyLogic(`${block("[".repeat(50_000) + "]".repeat(50_000))}{{ d }}`);
    expect(dataErrors.d).toBe("Too deep: at most 100 lists or objects inside each other.");
  });

  it("works out the size and limits of a big list", () => {
    expect(applyLogic(`${block(numbers(40_000))}{{ min(d) }} {{ max(d) }} {{ len(unique(d)) }}`).marks).toMatchObject([
      { value: 0 },
      { value: 39_999 },
      { value: 40_000 },
    ]);
  });

  it("gives up on going over a big list again and again", () => {
    const text = `${block(numbers(20_000))}{% for i in d limit: 900 %}\n{{ sum(d) }}\n{% endfor %}`;
    expect(errors(text)).toContain("This doc stops here: there's too much in it to work out.");
  });

  it("has only its own functions, not the ones every JavaScript object comes with", () => {
    for (const name of ["constructor", "valueOf", "toString", "hasOwnProperty"])
      expect(errors(`{{ ${name}() }}`)).toEqual([`There's no function called ${name}.`]);
  });
});
