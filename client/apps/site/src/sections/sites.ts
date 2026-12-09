/**
 * Hosted sites: John drops a built prototype's zip, Pinmeld checks the files and makes it the live version, the site
 * opens behind its warning page, and he comments on it with the extension like any other page.
 *
 * The upload card's lists are sized for their longest state, so nothing around the section moves.
 */
import { $, h } from "../lib/dom";
import { JOHN } from "../lib/people";
import { type Ctx, scene } from "../lib/scene";
import { marks, Stage } from "../lib/stage";

const CHECKS: [string, "ok" | "warn"][] = [
  ["index.html at the top", "ok"],
  ["41 files, 1.3 MB", "ok"],
  ["Runs as plain files, no server code", "ok"],
  ["Loads fonts from fonts.gstatic.com", "warn"],
];

export function sites(): void {
  const drop = $("#su-drop");
  const dropText = $("#su-drop-text");
  const checks = $("#su-checks");
  const versions = $("#su-versions");
  const live = $("#su-live");
  const warn = $("#sites-warn");
  const proto = $("#sites-proto");
  const url = $("#sites-url");
  const stage = new Stage($("#sites-stage"), { cardsOpen: true });
  const john = stage.person(JOHN);

  const version = (n: number, note: string, isLive = false) =>
    h(
      "li",
      { className: isLive ? "live" : "" },
      h("b", { textContent: `v${n}` }),
      h("span", { textContent: note }),
      isLive ? h("em", { textContent: "Live" }) : "",
    );

  const reset = () => {
    stage.clear();
    drop.classList.remove("over", "done");
    dropText.textContent = "Drop the built site here, as a zip";
    checks.replaceChildren(...CHECKS.map(() => h("li", { className: "wait" })));
    versions.replaceChildren(version(2, "Tue · John · 2 checks"), version(1, "Mon · Rosie"));
    versions.firstElementChild!.classList.add("live");
    versions.firstElementChild!.append(h("em", { textContent: "Live" }));
    live.textContent = "v2 live";
    warn.hidden = false;
    proto.hidden = true;
    url.textContent = "pinmeld.your-company.com/sites/onboarding/";
    john.hide();
  };
  reset();

  const zip = h("span", { className: "su-zip" }, h("i"), "onboarding-dist.zip");

  const upload = async (ctx: Ctx) => {
    // The zip arrives from outside the card, with John's pointer on it.
    zip.style.opacity = "0";
    drop.append(zip);
    await ctx.animate(1000, (t) => {
      zip.style.opacity = String(Math.min(1, t * 3));
      zip.style.transform = `translate(${(1 - t) * -120}px, ${(1 - t) * -60}px)`;
      const z = zip.getBoundingClientRect();
      john.place({ x: z.left + 20 + scrollX, y: z.top + 10 + scrollY });
      drop.classList.toggle("over", t > 0.5);
    });
    await ctx.sleep(300);
    zip.remove();
    drop.classList.remove("over");
    drop.classList.add("done");
    dropText.textContent = "onboarding-dist.zip · checking…";
    for (const [i, [text, level]] of CHECKS.entries()) {
      await ctx.sleep(450);
      const li = checks.children[i]!;
      li.className = level;
      li.textContent = text;
    }
    await ctx.sleep(400);
    dropText.textContent = "onboarding-dist.zip · v3 is live";
    for (const li of versions.children) {
      li.classList.remove("live");
      li.querySelector("em")?.remove();
    }
    versions.prepend(version(3, "Just now · John · 1 warning", true));
    versions.lastElementChild?.remove();
    live.textContent = "v3 live";
  };

  scene(
    $("#sites"),
    async (ctx) => {
      reset();
      await ctx.sleep(600);
      await upload(ctx);
      await ctx.sleep(900);
      // A new version asks again before it opens.
      const open = $("#sites-continue");
      await john.moveTo(ctx, { el: open }, 1100);
      open.classList.add("press");
      await ctx.sleep(180);
      open.classList.remove("press");
      warn.hidden = true;
      proto.hidden = false;
      await ctx.sleep(900);
      const next = $("#sp-next");
      await john.moveTo(ctx, { el: next, x: 0.8, y: 0.5 }, 900);
      stage.add(JOHN, marks.pin(next, 0.85, 0.5), "Make Continue sticky on small screens?");
      await ctx.sleep(1200);
      await john.moveTo(ctx, { el: $("#sp-title"), x: 0.6 }, 900);
      await ctx.sleep(3800);
      john.hide();
    },
    { gap: 600, reset },
  );
}
