/**
 * Recordings: Leo records the tab while he shows a bug. Each click gets a ring, as the extension's recorder draws them;
 * he circles the total with the fading pen; he moves on to checkout and the recording carries on; then he stops, and the
 * comment is saved with the video, a screenshot and a full-page screenshot. Everything sits inside a fixed-size page, so
 * nothing around it moves while the demo plays.
 */
import { $, h } from "../lib/dom";
import { LEO } from "../lib/people";
import { type Ctx, scene } from "../lib/scene";
import { Stage } from "../lib/stage";

const MAX = "1:00";

export function record(): void {
  const page = $("#rec-page");
  const url = $("#rec-url");
  const cart = $("#rec-cart");
  const pay = $("#rec-pay");
  const ink = $<SVGSVGElement>("#rec-ink" as string);
  const bar = $("#rec-bar");
  const time = $("#rec-time");
  const draw = $("#rec-draw");
  const comment = $("#rec-comment");
  const progress = $("#rec-progress");
  const stage = new Stage(page);
  const leo = stage.person(LEO);

  let seconds = 0;
  let ticking = 0;
  const setTime = (s: number) => (time.textContent = `0:${String(s).padStart(2, "0")} / ${MAX}`);
  const stopClock = () => clearInterval(ticking);
  /** The recorder's clock counts while the section is on screen (the scene's own clock), not in the background. */
  const startClock = (ctx: Ctx) => {
    stopClock();
    ticking = window.setInterval(() => {
      if (!ctx.scene.visible) return;
      setTime(++seconds);
    }, 1000);
  };

  /** A click ring at the middle of `el`, as the recorder draws one where the pointer clicks. */
  const ring = (el: Element) => {
    const p = page.getBoundingClientRect();
    const r = el.getBoundingClientRect();
    const dot = h("span", { className: "rec-ring" });
    dot.style.left = `${r.left - p.left + r.width / 2}px`;
    dot.style.top = `${r.top - p.top + r.height / 2}px`;
    page.append(dot);
    dot.addEventListener("animationend", () => dot.remove());
  };
  const click = async (ctx: Ctx, el: Element, ms = 900) => {
    await leo.moveTo(ctx, { el }, ms);
    el.classList.add("press");
    ring(el);
    await ctx.sleep(180);
    el.classList.remove("press");
  };

  /** Freehand ink around `el`, in page coordinates, that fades a moment after the pen lifts, like the recorder's pen. */
  const circle = async (ctx: Ctx, el: Element) => {
    const p = page.getBoundingClientRect();
    const r = el.getBoundingClientRect();
    const cx = r.left - p.left + r.width / 2;
    const cy = r.top - p.top + r.height / 2;
    const rx = r.width / 2 + 16;
    const ry = r.height / 2 + 9;
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    ink.append(path);
    const points: string[] = [];
    await ctx.animate(
      1100,
      (t) => {
        const steps = Math.round(t * 46);
        while (points.length <= steps) {
          const a = -Math.PI * 0.9 + (points.length / 40) * Math.PI * 2;
          const wobble = 1 + Math.sin(points.length * 0.9) * 0.04;
          const x = cx + Math.cos(a) * rx * wobble;
          const y = cy + Math.sin(a) * ry * wobble;
          points.push(`${x.toFixed(1)} ${y.toFixed(1)}`);
        }
        path.setAttribute("d", `M${points.join(" L")}`);
        const [x, y] = points[points.length - 1]!.split(" ").map(Number);
        leo.place({ x: x! + p.left + scrollX, y: y! + p.top + scrollY });
      },
      true,
    );
    await ctx.sleep(700);
    path.classList.add("fade");
  };

  const reset = () => {
    stopClock();
    seconds = 0;
    setTime(0);
    url.textContent = "shop.example/cart";
    cart.hidden = false;
    pay.hidden = true;
    $("#rec-coupon").classList.remove("gone");
    bar.classList.remove("on", "gone");
    draw.classList.remove("on");
    comment.hidden = true;
    comment.classList.remove("in");
    progress.style.width = "0";
    ink.replaceChildren();
    leo.hide();
  };
  reset();

  scene(
    $("#record"),
    async (ctx) => {
      reset();
      await ctx.sleep(500);
      bar.classList.add("on");
      startClock(ctx);
      await ctx.sleep(700);
      await click(ctx, $("#rec-remove"), 1000);
      $("#rec-coupon").classList.add("gone");
      await ctx.sleep(900);
      // The total should have gone back up to $218.00. It didn't: circle it.
      await click(ctx, draw, 900);
      draw.classList.add("on");
      await circle(ctx, $("#rec-total"));
      draw.classList.remove("on");
      await ctx.sleep(400);
      await click(ctx, $("#rec-checkout"), 900);
      await ctx.sleep(250);
      url.textContent = "shop.example/checkout";
      cart.hidden = true;
      pay.hidden = false;
      await ctx.sleep(900);
      await circle(ctx, $("#rec-pay-total"));
      await ctx.sleep(500);
      await click(ctx, $("#rec-stop"), 1000);
      stopClock();
      bar.classList.add("gone");
      await ctx.sleep(500);
      leo.hide();
      comment.hidden = false;
      void comment.offsetWidth;
      comment.classList.add("in");
      await ctx.sleep(900);
      await leo.moveTo(ctx, { el: $("#rec-video") }, 900);
      await ctx.animate(3200, (t) => (progress.style.width = `${t * 100}%`), true);
      await ctx.sleep(2600);
    },
    { gap: 600, reset },
  );
}
