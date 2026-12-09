/**
 * Improve with Claude: Rosie types a rough comment, presses Improve, and the box locks with a shimmer while Claude
 * rewrites it; the rewrite keeps her @mention and #tag, and the line under it says what it used, as the extension's
 * (apps/extension/src/live/views/improve.tsx). Undo and Improve work for the visitor afterwards.
 *
 * The box is sized for the longer text from the start (a hidden copy in the same grid cell), so it never grows.
 */
import { $, h } from "../lib/dom";
import { MICHAEL, ROSIE } from "../lib/people";
import { type Ctx, random, scene } from "../lib/scene";
import { Stage } from "../lib/stage";

/** Pieces of a comment: plain text, bold text, an @mention, or a #tag. */
type Piece = string | { strong: string } | { mention: string } | { tag: string };

const ROUGH: Piece[] = ["apply buton does nothing w/ code ", { tag: "checkout" }];
const REWRITE: Piece[] = [
  "The ",
  { strong: "Apply" },
  " button does nothing when the promo code SUMMER15 is entered: no message appears and the total stays at $218.00. I expected the 15% discount. ",
  { mention: MICHAEL.name },
  " ",
  { tag: "checkout" },
];
const USAGE = "Sonnet 5.5 · 2,184 tokens · ≈$0.012 at API prices · 3.4 s";

/** The comment's text as nodes, so mentions and tags show as chips. */
function render(pieces: Piece[]): Node[] {
  return pieces.map((p) => {
    if (typeof p === "string") return document.createTextNode(p);
    if ("mention" in p) return h("span", { className: "mention", textContent: `@${p.mention}` });
    if ("tag" in p) return h("span", { className: "tag", textContent: `#${p.tag}` });
    return h("b", { textContent: p.strong });
  });
}

export function improve(): void {
  const area = $("#improve-area");
  const box = $("#improve-ta");
  const note = $("#improve-note");
  const button = $<HTMLButtonElement>("#improve-btn");
  $(".improve-sizer", area).replaceChildren(...render(REWRITE));
  const stage = new Stage($("#improve-stage"));
  const rosie = stage.person(ROSIE);

  let improved = false;
  const show = (rewritten: boolean) => {
    improved = rewritten;
    box.replaceChildren(...render(rewritten ? REWRITE : ROUGH));
    note.replaceChildren();
    if (rewritten) {
      const undo = h("button", { type: "button", className: "link", textContent: "Undo" });
      undo.addEventListener("click", () => show(false));
      note.append(`Rewritten by Claude · ${USAGE}. `, undo);
    }
    button.disabled = rewritten;
  };
  /** The box locked with a shimmer while Claude works, as the extension shows it. */
  const busy = (on: boolean) => {
    area.classList.toggle("improving", on);
    button.classList.toggle("busy", on);
    button.textContent = on ? "Improving…" : "Improve";
    if (on) note.replaceChildren("✨ Claude is rewriting your comment…");
  };
  const reset = () => {
    busy(false);
    box.replaceChildren();
    note.replaceChildren();
    button.disabled = false;
    rosie.hide();
  };

  // After the demo (or while it's paused), the visitor can flip between the two.
  button.addEventListener("click", async () => {
    if (improved || area.classList.contains("improving")) return;
    busy(true);
    await new Promise((resolve) => setTimeout(resolve, 1400));
    busy(false);
    show(true);
  });

  /** Types the rewrite in quickly, piece by piece, as the helper streams it back. */
  const streamIn = async (ctx: Ctx) => {
    const done: Piece[] = [];
    for (const piece of REWRITE) {
      if (typeof piece === "string") {
        await ctx.type(piece, (s) => box.replaceChildren(...render([...done, s])), random(120, 160));
      }
      done.push(piece);
      box.replaceChildren(...render(done));
    }
  };

  scene(
    $("#improve"),
    async (ctx) => {
      reset();
      await ctx.sleep(500);
      await rosie.moveTo(ctx, { el: box, x: 0.2 }, 1000);
      box.classList.add("typing");
      await ctx.type(ROUGH[0] as string, (s) => box.replaceChildren(s), random(20, 26));
      box.replaceChildren(...render(ROUGH));
      box.classList.remove("typing");
      await ctx.sleep(600);
      await rosie.moveTo(ctx, { el: button }, 900);
      button.classList.add("press");
      await ctx.sleep(150);
      button.classList.remove("press");
      busy(true);
      await ctx.sleep(2600);
      busy(false);
      box.replaceChildren();
      await streamIn(ctx);
      show(true);
      await rosie.moveTo(ctx, { el: note, x: 0.6 }, 1000);
      await ctx.sleep(4200);
      rosie.hide();
    },
    { gap: 800, once: true },
  );
}
