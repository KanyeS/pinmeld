import { EditorSelection, EditorState, Text } from "@codemirror/state";
import { describe, expect, it } from "vitest";
import {
  animateArrows,
  cleanLabel,
  type DiagramGraph,
  hasAnimatedArrows,
  isFlowchartSource,
  layoutGraph,
  stopArrowAnimation,
} from "../src/diagramGraph";
import { describeError } from "../src/diagrams";
import { findDiagramBlocks } from "../src/editor/diagramPreview";
import { DIAGRAM_TEMPLATES, diagramSpec } from "../src/formatting";

describe("finding diagrams in the editor's text", () => {
  const blocks = (text: string) => findDiagramBlocks(Text.of(text.split("\n")));

  it("finds closed mermaid blocks, with their text and lines", () => {
    const doc = "Intro\n\n```mermaid\nflowchart LR\n  A --> B\n```\n\nAfter";
    const [block] = blocks(doc);
    expect(block).toMatchObject({ line: 3, source: "flowchart LR\n  A --> B\n" });
    expect(doc.slice(block!.from, block!.to)).toBe("```mermaid\nflowchart LR\n  A --> B\n```");
  });

  it("skips unclosed blocks, other code, and mermaid inside other code", () => {
    expect(blocks("```mermaid\nflowchart LR")).toEqual([]);
    expect(blocks("```js\nlet a\n```")).toEqual([]);
    expect(blocks("````md\n```mermaid\ngraph TD\n```\n````")).toEqual([]);
  });

  it("closes on a fence at least as long, with the same character", () => {
    expect(blocks("````mermaid\ngraph TD\n```\nA-->B\n````")[0]?.source).toBe("graph TD\n```\nA-->B\n");
    expect(blocks("~~~mermaid\ngraph TD\n~~~")).toHaveLength(1);
  });
});

describe("mermaid's errors, made readable", () => {
  it("finds the line and shortens the list of what was expected", () => {
    const e = describeError(
      new Error(
        "Parse error on line 3:\n...B{Can reproduce?\n---------^\nExpecting 'SQE', 'DOUBLECIRCLEEND', 'PE', '-)', 'STADIUMEND', 'SUBROUTINEEND', 'PIPE', 'CYLINDEREND', got 'PS'",
      ),
    );
    expect(e.line).toBe(3);
    expect(e.message).toBe('didn\'t expect "(" here');
    expect(e.detail).toContain(
      "Expecting one of 'SQE', 'DOUBLECIRCLEEND', 'PE', '-)', 'STADIUMEND', 'SUBROUTINEEND' …, got 'PS'",
    );
  });

  it("explains a diagram without a kind", () => {
    const e = describeError(new Error("No diagram type detected matching given configuration for text: A --> B"));
    expect(e.line).toBe(1);
    expect(e.message).toMatch(/Start with the kind of diagram/);
  });

  it("reads lines from mermaid's newer parsers too", () => {
    expect(describeError(new Error("Parsing failed: Lexer error on line 2, column 5: unexpected character")).line).toBe(
      2,
    );
    expect(describeError(new Error("Something else")).line).toBeNull();
  });
});

describe("flowcharts as boards", () => {
  it("knows a flowchart, past front matter and comments", () => {
    expect(isFlowchartSource("flowchart LR\nA-->B")).toBe(true);
    expect(isFlowchartSource("---\ntitle: Flow\n---\n%% a note\ngraph TD\nA-->B")).toBe(true);
    expect(isFlowchartSource("sequenceDiagram\nA->>B: hi")).toBe(false);
  });

  it("cleans labels to plain text", () => {
    expect(cleanLabel("Can<br/>reproduce?")).toBe("Can\nreproduce?");
    expect(cleanLabel("<b>Fix</b> &amp; ship")).toBe("Fix & ship");
    expect(cleanLabel("**Bold** and *italic*")).toBe("Bold and italic");
  });

  const graph = (direction: DiagramGraph["direction"], edges: [string, string][]): DiagramGraph => {
    const ids = [...new Set(edges.flat())];
    return {
      direction,
      nodes: ids.map((id) => ({ id, label: id })),
      edges: edges.map(([from, to]) => ({ from, to, label: "" })),
    };
  };

  it("lays nodes out in layers along the flow", () => {
    const at = layoutGraph(
      graph("TB", [
        ["A", "B"],
        ["B", "C"],
        ["B", "D"],
      ]),
      { w: 200, h: 100 },
      { along: 50, across: 20 },
    );
    expect(at.get("A")!.y).toBe(0);
    expect(at.get("B")!.y).toBe(150);
    expect(at.get("C")!.y).toBe(300);
    expect(at.get("D")!.y).toBe(300);
    expect(at.get("C")!.x).not.toBe(at.get("D")!.x);
    // A single node is centred against the widest layer.
    expect(at.get("A")!.x).toBe(110);
  });

  it("goes across for LR, backwards for BT, and survives loops", () => {
    const lr = layoutGraph(graph("LR", [["A", "B"]]), { w: 200, h: 100 }, { along: 50, across: 20 });
    expect(lr.get("B")).toEqual({ x: 250, y: 0 });
    const bt = layoutGraph(graph("BT", [["A", "B"]]), { w: 200, h: 100 }, { along: 50, across: 20 });
    expect(bt.get("A")!.y).toBeGreaterThan(bt.get("B")!.y);
    const loop = layoutGraph(
      graph("TB", [
        ["A", "B"],
        ["B", "C"],
        ["C", "A"],
      ]),
    );
    expect(loop.size).toBe(3);
    expect(loop.get("A")!.y).toBeLessThan(loop.get("B")!.y);
    expect(loop.get("B")!.y).toBeLessThan(loop.get("C")!.y);
  });
});

describe("diagram templates", () => {
  it("inserts a template as a mermaid block, with its text selected", () => {
    const state = EditorState.create({ doc: "" });
    for (const t of DIAGRAM_TEMPLATES) {
      const after = state.update(diagramSpec(state, t.id)).state;
      expect(after.doc.toString()).toBe(`\`\`\`mermaid\n${t.source}\n\`\`\``);
      const sel = after.selection.main;
      expect(after.sliceDoc(sel.from, sel.to)).toBe(t.source);
    }
  });

  it("wraps selected lines instead", () => {
    const state = EditorState.create({ doc: "graph TD\nA-->B", selection: EditorSelection.range(0, 14) });
    expect(state.update(diagramSpec(state, "sequence")).state.doc.toString()).toBe("```mermaid\ngraph TD\nA-->B\n```");
  });
});

describe("animating a flowchart's arrows", () => {
  it("gives every arrow an id and animates it", () => {
    const source =
      "flowchart LR\n  A[Report] --> B{Can reproduce?}\n  B -- Yes --> C[Fix]\n  B -->|No| D([Ask -- later])\n";
    expect(animateArrows(source)).toBe(
      "flowchart LR\n  A[Report] e1@--> B{Can reproduce?}\n  B e2@-- Yes --> C[Fix]\n  B e3@-->|No| D([Ask -- later])\n" +
        "  e1@{ animate: true }\n  e2@{ animate: true }\n  e3@{ animate: true }\n",
    );
  });

  it("keeps ids already given, skips taken names, chains and invisible links", () => {
    const source = "graph TD\n  e1 --> B\n  B x@==> C --- D\n  C ~~~ D\n  x@{ animation: slow }";
    const out = animateArrows(source);
    expect(out).toContain("  e1 e2@--> B");
    expect(out).toContain("  B x@==> C e3@--- D");
    expect(out).toContain("  C ~~~ D");
    expect(out).not.toContain("x@{ animate: true }");
    expect(out.trimEnd().split("\n").slice(-2)).toEqual(["  e2@{ animate: true }", "  e3@{ animate: true }"]);
  });

  it("leaves node text, quotes and styles alone", () => {
    const source = 'flowchart LR\n  A["a --> b"] -.-> B\n  linkStyle 0 stroke:red\n  classDef x fill:#f00\n';
    expect(animateArrows(source)).toBe(
      'flowchart LR\n  A["a --> b"] e1@-.-> B\n  linkStyle 0 stroke:red\n  classDef x fill:#f00\n  e1@{ animate: true }\n',
    );
  });

  it("stops the animation again, keeping other settings", () => {
    const animated = animateArrows("flowchart LR\n  A --> B\n  e9@{ curve: linear, animation: slow }\n");
    expect(hasAnimatedArrows(animated)).toBe(true);
    const stopped = stopArrowAnimation(animated);
    expect(hasAnimatedArrows(stopped)).toBe(false);
    expect(stopped).toBe("flowchart LR\n  A e1@--> B\n  e9@{ curve: linear }\n");
  });
});

describe("pictures that mark their own steps", () => {
  it("shows a step at a time from data-step, ghosting what's to come", async () => {
    const { markedSteps, GHOST_OPACITY } = await import("../src/diagramSteps");
    const svg = new DOMParser().parseFromString(
      `<svg xmlns="http://www.w3.org/2000/svg"><g data-step="0" id="a"/><g data-step="2" id="c"/><g data-step="1" id="b"/><g id="always"/></svg>`,
      "image/svg+xml",
    ).documentElement;
    const plan = markedSteps(svg)!;
    expect(plan.count).toBe(3);
    plan.show(0);
    const opacity = (id: string) => (svg.querySelector(`#${id}`) as unknown as SVGElement).style.opacity;
    expect([opacity("a"), opacity("b"), opacity("c"), opacity("always")]).toEqual([
      "",
      GHOST_OPACITY,
      GHOST_OPACITY,
      "",
    ]);
    plan.show(null);
    expect(opacity("c")).toBe("");
    expect(markedSteps(new DOMParser().parseFromString("<svg/>", "image/svg+xml").documentElement)).toBeNull();
  });
});

describe("pictures playing in the page", () => {
  it("steps through over and over while on screen, and pauses on request", async () => {
    const { vi } = await import("vitest");
    const { addPictureTools } = await import("../src/diagramTools");
    vi.useFakeTimers();
    let onScreen: (entries: { isIntersecting: boolean }[]) => void = () => {};
    vi.stubGlobal(
      "IntersectionObserver",
      class {
        constructor(callback: typeof onScreen) {
          onScreen = callback;
        }
        observe() {}
        disconnect() {}
      },
    );
    const shown: (number | null)[] = [];
    const frame = document.createElement("div");
    frame.innerHTML = "<svg></svg>";
    document.body.append(frame);
    addPictureTools(frame, {
      noun: "board",
      fileName: "board",
      text: { label: "Copy", get: () => "" },
      exportSvg: async () => "<svg/>",
      background: () => "#fff",
      canStep: true,
      steps: async () => ({ count: 2, show: (step) => shown.push(step) }),
      canAnimate: true,
    });
    await vi.advanceTimersByTimeAsync(0); // the steps are found
    expect(frame.classList.contains("diagram-stepping")).toBe(true);

    await vi.advanceTimersByTimeAsync(10_000);
    expect(shown).toEqual([]); // not on screen yet
    onScreen([{ isIntersecting: true }]);
    await vi.advanceTimersByTimeAsync(0);
    expect(shown).toEqual([0]);
    await vi.advanceTimersByTimeAsync(1300);
    expect(shown).toEqual([0, 1]); // the last step: the whole picture, held a while
    await vi.advanceTimersByTimeAsync(4000);
    expect(shown).toEqual([0, 1, 0]);

    const pause = frame.querySelector<HTMLButtonElement>('button[aria-label="Pause"]')!;
    pause.click();
    expect(shown.at(-1)).toBeNull();
    expect(pause.getAttribute("aria-label")).toBe("Play step by step");
    await vi.advanceTimersByTimeAsync(10_000);
    expect(shown.at(-1)).toBeNull();

    frame.remove();
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });
});
