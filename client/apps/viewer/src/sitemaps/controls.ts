import type { PageControl } from "@pinmeld/api";
import type { CheckTarget } from "./checklists";

/** The groups a page's controls are listed in, in order, with the roles in each. */
export const CONTROL_GROUPS: { id: string; label: string; roles: string[] }[] = [
  { id: "links", label: "Links", roles: ["link"] },
  { id: "buttons", label: "Buttons", roles: ["button", "disclosure"] },
  {
    id: "fields",
    label: "Form fields",
    roles: ["textbox", "searchbox", "spinbutton", "combobox", "listbox", "option", "slider", "file", "editable"],
  },
  { id: "choices", label: "Checkboxes, radios and switches", roles: ["checkbox", "radio", "switch"] },
  {
    id: "menus",
    label: "Tabs, menus and trees",
    roles: ["tab", "menuitem", "menuitemcheckbox", "menuitemradio", "treeitem"],
  },
  { id: "media", label: "Video and audio", roles: ["media"] },
  { id: "focusable", label: "Other focusable elements", roles: ["focusable"] },
  { id: "clickable", label: "Look clickable, can't be reached", roles: ["clickable"] },
];

/** What a role is called next to a control. */
export const ROLE_LABELS: Record<string, string> = {
  link: "link",
  button: "button",
  disclosure: "summary (opens details)",
  textbox: "text field",
  searchbox: "search field",
  spinbutton: "number field",
  combobox: "dropdown",
  listbox: "list box",
  option: "option",
  slider: "slider",
  file: "file picker",
  editable: "editable area",
  checkbox: "checkbox",
  radio: "radio button",
  switch: "switch",
  tab: "tab",
  menuitem: "menu item",
  menuitemcheckbox: "menu checkbox",
  menuitemradio: "menu radio",
  treeitem: "tree item",
  media: "player controls",
  focusable: "tabindex only",
  clickable: "pointer or click handler",
};

export const CONTROL_ISSUES: Record<string, string> = {
  "no-name": "No name for screen readers",
  "no-label": "No label",
  "placeholder-label": "Labelled by its placeholder only",
  keyboard: "A keyboard can't reach it",
  "positive-tabindex": "tabindex above 0 changes the tab order",
};

/** The kind of element a checklist on a control is kept as (as the server keeps it). */
export function checkKindOf(role: string): string {
  if (role === "link" || role === "media") return role;
  if (role === "focusable" || role === "clickable") return "clickable";
  if (CONTROL_GROUPS.some((g) => (g.id === "fields" || g.id === "choices") && g.roles.includes(role))) return "field";
  return "button";
}

export function controlTarget(control: PageControl): CheckTarget {
  return { selector: control.s, kind: checkKindOf(control.k), label: control.n || null };
}

export interface ControlGroup {
  id: string;
  label: string;
  controls: PageControl[];
  problems: number;
}

/**
 * The page's controls by group, keeping page order within each, narrowed to those whose name, role or selector has
 * the query in it, or to those with problems.
 */
export function groupControls(controls: readonly PageControl[], query = "", onlyProblems = false): ControlGroup[] {
  const q = query.trim().toLowerCase();
  const kept = controls.filter(
    (c) =>
      (!onlyProblems || (c.i?.length ?? 0) > 0) &&
      (!q || [c.n, c.k, ROLE_LABELS[c.k] ?? "", c.t ?? "", c.s].some((v) => v.toLowerCase().includes(q))),
  );
  return CONTROL_GROUPS.map((g) => {
    const list = kept.filter((c) => g.roles.includes(c.k));
    return { id: g.id, label: g.label, controls: list, problems: list.filter((c) => c.i?.length).length };
  }).filter((g) => g.controls.length > 0);
}
