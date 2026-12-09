/**
 * Reviews by Claude: Claude Code, with Pinmeld's plugin, opens the settings page in a browser, fills it in, presses
 * Save, sees it fail, and leaves a Pinmeld comment pinned to the button, with a screenshot and a recording. Tool names
 * are the plugin's (claude-plugin/…/review: open_page, page_outline, fill, click, comment…).
 *
 * The terminal is a fixed height and shows its last lines, so nothing around the section moves.
 */
import { $, h, replay } from "../lib/dom";
import { MICHAEL } from "../lib/people";
import { type Ctx, random, scene } from "../lib/scene";
import { marks, Stage } from "../lib/stage";

type Piece = [className: string, text: string];

export function review(): void {
  const terminal = $("#review-term");
  const page = $("#review-page");
  const name = $("#rv-name");
  const save = $("#rv-save");
  const message = $("#rv-msg");
  const badge = $("#review-badge");
  const stage = new Stage($("#review-browser"), { cardsOpen: true });

  const line = (...pieces: Piece[]) =>
    terminal.append(h("div", {}, ...pieces.map(([className, text]) => h("span", { className, textContent: text }))));
  const tool = (name: string, args: string) => line(["tool", `⏺ pinmeld-review · ${name}`], ["dim", `(${args})`]);
  const result = (text: string) => line(["dim", `  ⎿  ${text}`]);
  const typed = async (ctx: Ctx, prompt: string, text: string) => {
    const input = h("span", { className: "usr" });
    const cursor = h("span", { className: "cur" });
    terminal.append(h("div", {}, h("span", { className: "p", textContent: `${prompt} ` }), input, cursor));
    await ctx.type(text, (s) => (input.textContent = s), random(28, 40));
    cursor.remove();
  };
  /** A click ring where Claude's browser clicks, as the review helper draws them in its recordings. */
  const ring = (el: Element) => {
    const p = page.getBoundingClientRect();
    const r = el.getBoundingClientRect();
    const dot = h("span", { className: "rec-ring" });
    dot.style.left = `${r.left - p.left + r.width / 2}px`;
    dot.style.top = `${r.top - p.top + r.height / 2}px`;
    page.append(dot);
    dot.addEventListener("animationend", () => dot.remove());
  };

  const reset = () => {
    terminal.replaceChildren();
    stage.clear();
    name.textContent = "Alex Rivera";
    message.textContent = "";
    message.className = "rv-msg";
    badge.hidden = true;
    page.classList.remove("recording");
  };
  reset();

  scene(
    $("#review"),
    async (ctx) => {
      reset();
      await ctx.sleep(500);
      await typed(ctx, ">", "review the settings page on staging and comment on anything broken");
      await ctx.sleep(700);
      tool("open_page", '"https://staging.northwind.example/settings"');
      await ctx.sleep(500);
      result("Opened Account settings");
      await ctx.sleep(500);
      tool("page_outline", "");
      await ctx.sleep(400);
      result('textbox "Display name" · switch "Email notifications" · button "Save changes"');
      await ctx.sleep(600);
      tool("start_recording", "");
      page.classList.add("recording");
      await ctx.sleep(500);
      tool("fill", '"Display name", "Alex 🏔 Rivera"');
      await ctx.type("Alex 🏔 Rivera", (s) => (name.textContent = s), 18);
      await ctx.sleep(400);
      tool("click", '"Save changes"');
      ring(save);
      replay(save, "press");
      await ctx.sleep(600);
      message.textContent = "Something went wrong";
      message.classList.add("bad");
      result("The page shows “Something went wrong”. Console: 500 from PUT /api/profile");
      await ctx.sleep(800);
      tool("stop_recording", "");
      page.classList.remove("recording");
      await ctx.sleep(400);
      line(["", "⏺ Saving fails when the name has an emoji. I'll leave a comment on the button."]);
      await ctx.sleep(700);
      tool("comment", '"Save changes", "Saving fails with an emoji in the display name…"');
      await ctx.sleep(300);
      stage.add(
        MICHAEL,
        marks.pin(save, 0.85, 0.3),
        "Saving fails when the display name has an emoji (500 from PUT /api/profile). Recording attached. · via Claude Code",
      );
      badge.hidden = false;
      await ctx.sleep(500);
      result("Comment #7 left on staging.northwind.example/settings, with a screenshot and the recording");
      await ctx.sleep(600);
      line(["okc", "⏺ One problem found and commented on."]);
      await ctx.sleep(6000);
    },
    { gap: 400, reset },
  );
}
