/**
 * Products and access: Leo gives the Contractors team access to the Shop product, and "Who can see this" says who that
 * lets in and why; then Sam's access request arrives and is granted in one click.
 *
 * Every row is in the tables from the start, hidden until it's given, so the tables never change height.
 */
import { $, h } from "../lib/dom";
import { LEO } from "../lib/people";
import { scene } from "../lib/scene";
import { Stage } from "../lib/stage";

interface Row {
  cells: (string | HTMLElement)[];
  /** Hidden until the demo gives it. */
  later?: "team" | "sam";
}

const tag = (text: string) => h("span", { className: "ac-tag", textContent: text });
const face = (name: string, color: string) =>
  h(
    "span",
    { className: "ac-person" },
    h("span", { className: "face", style: { "--c": color }, textContent: name[0]! }),
    name,
  );

const GRANTS: Row[] = [
  { cells: [h("span", {}, tag("Team"), " Designers"), "Commenter"] },
  { cells: [h("span", {}, tag("Team"), " QA"), "Commenter"] },
  { cells: [h("span", {}, tag("Team"), " Contractors"), "Viewer"], later: "team" },
  { cells: [face("Sam", "#0ea5e9"), "Commenter"], later: "sam" },
];
const PEOPLE: Row[] = [
  { cells: [face("Leo", "var(--leo)"), "Owner", "Organisation Owner"] },
  { cells: [face("John", "var(--john)"), "Commenter", "Team Designers"] },
  { cells: [face("Rosie", "var(--rosie)"), "Commenter", "Team QA"] },
  { cells: [face("Priya", "#db2777"), "Viewer", "Team Contractors"], later: "team" },
  { cells: [face("Sam", "#0ea5e9"), "Commenter", "Given to Sam"], later: "sam" },
];

export function access(): void {
  const grants = $("#ac-grants");
  const people = $("#ac-people");
  const who = $("#ac-who");
  const role = $("#ac-role");
  const give = $("#ac-give");
  const request = $("#ac-request");
  const grant = $("#ac-grant");
  const stage = new Stage($("#access-stage"));
  const leo = stage.person(LEO);

  const rows = (into: HTMLElement, list: Row[]) =>
    into.replaceChildren(
      ...list.map((row) => {
        const tr = h(
          "tr",
          {},
          ...row.cells.map((cell) => h("td", {}, typeof cell === "string" ? cell : cell.cloneNode(true))),
        );
        if (row.later) tr.dataset.later = row.later;
        return tr;
      }),
    );
  rows(grants, GRANTS);
  rows(people, PEOPLE);

  const show = (which: "team" | "sam", on: boolean) => {
    for (const tr of [...grants.children, ...people.children] as HTMLElement[]) {
      if (tr.dataset.later === which) tr.classList.toggle("given", on);
    }
  };
  const press = (el: HTMLElement) => {
    el.classList.add("press");
    setTimeout(() => el.classList.remove("press"), 160);
  };

  const reset = () => {
    show("team", false);
    show("sam", false);
    who.textContent = "Choose a team or person… ▾";
    role.textContent = "Viewer ▾";
    who.classList.remove("chosen");
    request.classList.remove("in", "granted");
    $("p", request).textContent = "Contractor · asked 2 minutes ago";
    leo.hide();
  };
  reset();

  scene(
    $("#access"),
    async (ctx) => {
      reset();
      await ctx.sleep(600);
      await leo.moveTo(ctx, { el: who, x: 0.4 }, 1000);
      press(who);
      await ctx.sleep(400);
      who.textContent = "Team · Contractors ▾";
      who.classList.add("chosen");
      await ctx.sleep(500);
      await leo.moveTo(ctx, { el: give }, 800);
      press(give);
      show("team", true);
      await ctx.sleep(1800);
      request.classList.add("in");
      await ctx.sleep(1200);
      await leo.moveTo(ctx, { el: grant }, 1100);
      press(grant);
      request.classList.add("granted");
      $("p", request).textContent = "Sam can now comment on Shop.";
      show("sam", true);
      await ctx.sleep(1200);
      leo.hide();
      await ctx.sleep(3600);
    },
    { gap: 600, reset },
  );
}

/** Accent colours offered on the page, as Admin → Appearance offers them for the app and the extension. */
const ACCENTS: [name: string, color: string | null][] = [
  ["Violet", null],
  ["Blue", "#2563eb"],
  ["Teal", "#0d9488"],
  ["Green", "#16a34a"],
  ["Orange", "#ea580c"],
  ["Rose", "#e11d48"],
];

/** The admin section's accent picker: it recolours this page, as the setting recolours the app. Not remembered. */
export function appearance(): void {
  const root = document.documentElement;
  const box = $("#accents");
  const base = getComputedStyle(root).getPropertyValue("--primary").trim();
  const buttons = ACCENTS.map(([name, color]) => {
    const b = h("button", { type: "button", className: "accent", title: name, ariaLabel: name });
    b.setAttribute("role", "radio");
    b.setAttribute("aria-checked", "false");
    b.style.setProperty("--a", color ?? base);
    b.addEventListener("click", () => {
      for (const other of buttons) other.setAttribute("aria-checked", String(other === b));
      if (color) {
        root.style.setProperty("--primary", color);
        // As text on the dark theme the accent needs to be lighter, as the theme's own --primary-text is.
        root.style.setProperty(
          "--primary-text",
          root.classList.contains("dark") ? `color-mix(in oklch, ${color} 55%, white)` : color,
        );
      } else {
        root.style.removeProperty("--primary");
        root.style.removeProperty("--primary-text");
      }
    });
    return b;
  });
  buttons[0]!.setAttribute("aria-checked", "true");
  box.replaceChildren(...buttons);
}
