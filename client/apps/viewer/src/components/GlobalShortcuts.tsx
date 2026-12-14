import { isDesktop } from "@pinmeld/docs/host";
import { useState } from "react";
import { useMe } from "@/App";
import { toggleClaude } from "@/claude/desktop-chat";
import { moveInList } from "@/lib/listNavigation";
import { homeGraph, useCurrentOrg } from "@/lib/orgs";
import { navigate, usePath } from "@/lib/router";
import { isTyping, type Shortcut, useShortcuts } from "@/lib/shortcuts";
import { zoom } from "@/lib/zoom";
import { sectionOf, switchOrg } from "./AppHeader";
import { CommandPalette } from "./CommandPalette";
import { ShortcutHelp } from "./ShortcutHelp";

const WINDOW_SHORTCUTS: Shortcut[] = [
  { id: "reload", keys: ["Mod+R"], title: "Reload", group: "Window", run: () => location.reload() },
  { id: "zoom-in", keys: ["Mod+=", "Mod++"], title: "Zoom in", group: "Window", run: () => zoom(1) },
  { id: "zoom-out", keys: ["Mod+-"], title: "Zoom out", group: "Window", run: () => zoom(-1) },
  { id: "zoom-reset", keys: ["Mod+0"], title: "Actual size", group: "Window", run: () => zoom(0) },
];

/** The desktop app's Claude panel, on or off. */
const CLAUDE_SHORTCUT: Shortcut = {
  id: "claude",
  keys: ["Mod+J"],
  title: "Claude",
  group: "General",
  run: toggleClaude,
};

/**
 * The shortcuts that work on every signed-in page, the same in a browser and in the desktop app, and the command
 * palette and shortcut help they open. Pages add their own with useShortcuts.
 */
export function GlobalShortcuts() {
  const { me } = useMe();
  const path = usePath();
  const org = useCurrentOrg(path);
  const [palette, setPalette] = useState(false);
  const [help, setHelp] = useState(false);
  const docsOn = me.features.docs;
  const go = (to: string) => () => navigate(to);
  const goTo = (key: string, title: string, to: string): Shortcut => ({
    id: `go-${key}`,
    keys: [`g ${key}`],
    title: `Go to ${title}`,
    group: "Go to",
    run: go(to),
  });

  const list: Shortcut[] = [
    {
      id: "palette",
      keys: ["Mod+K"],
      title: "Command palette",
      group: "General",
      run: () => setPalette(true),
      notInPalette: true,
    },
    { id: "help", keys: ["?"], title: "Keyboard shortcuts", group: "General", run: () => setHelp(true) },
    {
      id: "leave-field",
      keys: ["Escape"],
      title: "Leave the field you're typing in",
      group: "General",
      whileTyping: true,
      notInPalette: true,
      // Not in a dialog (Esc closes it) or a menu.
      when: () => isTyping(document.activeElement) && !document.activeElement?.closest("[role=dialog], [role=menu]"),
      run: () => (document.activeElement as HTMLElement | null)?.blur(),
    },
    goTo("h", "Home", homeGraph(docsOn, org?.id) ?? "/"),
    ...(org && docsOn ? [goTo("d", "Docs", `/orgs/${org.id}/docs`), goTo("g", "Graph", `/orgs/${org.id}/graph`)] : []),
    goTo("c", "Comments", "/comments"),
    ...(me.features.kanban ? [goTo("t", "Tasks", "/tasks")] : []),
    ...(me.features.sites ? [goTo("w", "Sites", "/hosted-sites")] : []),
    ...(org ? [goTo("o", `${org.name} (products, members, settings)`, `/orgs/${org.id}`)] : []),
    goTo("s", "Settings", "/settings"),
    ...(me.isSystemAdmin ? [goTo("a", "Admin", "/admin")] : []),
    goTo("l", "All organisations", "/"),
    // Organisations by their place in the list; past nine, from the palette.
    ...me.organizations.map(
      (o, i): Shortcut => ({
        id: `org-${o.id}`,
        keys: i < 9 ? [`g ${i + 1}`] : [],
        title: `Switch to ${o.name}`,
        group: "Go to",
        run: () => switchOrg(o.id, sectionOf(path), docsOn),
      }),
    ),
    { id: "back", keys: ["Mod+[", "Alt+ArrowLeft"], title: "Back", group: "Go to", run: () => history.back() },
    {
      id: "forward",
      keys: ["Mod+]", "Alt+ArrowRight"],
      title: "Forward",
      group: "Go to",
      run: () => history.forward(),
    },
    {
      id: "list-next",
      keys: ["j"],
      title: "Next in the list",
      group: "Lists",
      notInPalette: true,
      run: () => moveInList(1),
    },
    {
      id: "list-previous",
      keys: ["k"],
      title: "Previous in the list",
      group: "Lists",
      notInPalette: true,
      run: () => moveInList(-1),
    },
    // A browser does these itself on the same keys; the desktop app's window doesn't.
    ...(isDesktop() ? WINDOW_SHORTCUTS : []),
    ...(isDesktop() ? [CLAUDE_SHORTCUT] : []),
  ];
  useShortcuts(list);

  return (
    <>
      <CommandPalette open={palette} onOpenChange={setPalette} orgId={org?.id} docsOn={docsOn} />
      <ShortcutHelp open={help} onOpenChange={setHelp} />
    </>
  );
}
