/**
 * "Check on the page" from a site map's checklist: the page was opened to go through the checklist kept on one of its
 * elements (outlined by showElement) or on the page as a whole. The checklist sits in a corner, to tick as you try
 * things; ticks are saved to the map straight away (on its latest run, when the map unticks everything for each run).
 * Drawn in a shadow root of its own, so the page's styles don't reach it. The background only answers on the map's
 * own site.
 */
import type { PageChecklist } from "../lib/live-types";
import { call, messageOf } from "./call";
import checklistCss from "./styles/checklist.css?inline";

const PAGE_SELECTOR = "body";

export async function showChecklist(docId: string, route: string, selector: string | null): Promise<void> {
  const { host, root } = layer();
  const box = document.createElement("section");
  box.className = "box";
  box.setAttribute("aria-label", "Pinmeld checklist");
  const head = document.createElement("header");
  const title = document.createElement("h2");
  title.textContent = "Checklist";
  const close = document.createElement("button");
  close.type = "button";
  close.className = "close";
  close.setAttribute("aria-label", "Close the checklist");
  close.textContent = "×";
  close.addEventListener("click", () => host.remove());
  head.append(title, close);
  const status = document.createElement("p");
  status.className = "status";
  status.textContent = "Loading…";
  const list = document.createElement("ul");
  box.append(head, status, list);
  root.append(box);

  let data: PageChecklist;
  try {
    data = await call<PageChecklist>({ type: "live.siteMapChecks", docId, route, selector: selector ?? PAGE_SELECTOR });
  } catch (e) {
    status.textContent = messageOf(e);
    return;
  }
  const first = data.checks[0];
  title.textContent =
    selector === null ? "Checklist: the whole page" : first?.label ? `Checklist: ${first.label}` : "Checklist";
  if (data.checks.length === 0) {
    status.textContent = "This element has no checklist any more.";
    return;
  }

  const count = () => {
    const done = data.checks.filter((c) => c.done).length;
    status.textContent = `${done} of ${data.checks.length} ticked${data.resetEachRun ? " on the latest run" : ""}${data.canEdit ? "" : " · you can only look"}`;
  };
  count();

  for (const check of data.checks) {
    const item = document.createElement("li");
    const label = document.createElement("label");
    const box = document.createElement("input");
    box.type = "checkbox";
    box.checked = check.done !== null;
    box.disabled = !data.canEdit;
    const text = document.createElement("span");
    text.textContent = check.text;
    label.append(box, text);
    item.append(label);
    list.append(item);
    box.addEventListener("change", async () => {
      const done = box.checked;
      box.disabled = true;
      try {
        const saved = await call<PageChecklist["checks"][number]>({
          type: "live.siteMapCheckDone",
          docId,
          checkId: check.id,
          done,
        });
        check.done = saved.done;
        count();
      } catch (e) {
        box.checked = !done;
        status.textContent = messageOf(e);
      } finally {
        box.disabled = false;
      }
    });
  }
}

function layer(): { host: HTMLElement; root: ShadowRoot } {
  document.querySelector("pinmeld-checklist")?.remove();
  const host = document.createElement("pinmeld-checklist");
  host.style.cssText = "all: initial; position: fixed; z-index: 2147483647; left: 16px; bottom: 16px;";
  const root = host.attachShadow({ mode: "closed" });
  const style = document.createElement("style");
  style.textContent = checklistCss;
  root.append(style);
  document.documentElement.append(host);
  addEventListener("keydown", (e) => e.key === "Escape" && host.remove(), { once: true });
  return { host, root };
}
