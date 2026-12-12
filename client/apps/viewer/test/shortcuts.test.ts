import { afterEach, describe, expect, it, vi } from "vitest";
import { commandItems, rankItems } from "../src/components/CommandPalette";
import { moveInList } from "../src/lib/listNavigation";
import { formatKeys, isTyping, matchesChord, parseChord, type Shortcut, ShortcutRegistry } from "../src/lib/shortcuts";

const press = (key: string, init: KeyboardEventInit = {}, target?: Element) => {
  const e = new KeyboardEvent("keydown", { key, cancelable: true, ...init });
  if (target) Object.defineProperty(e, "target", { value: target });
  return e;
};

function registry(list: Partial<Shortcut>[], mac = false) {
  let now = 0;
  const r = new ShortcutRegistry(
    () => now,
    () => mac,
  );
  const runs: string[] = [];
  r.register(
    list.map((s, i) => ({
      id: `s${i}`,
      title: `S${i}`,
      group: "General",
      keys: [],
      ...s,
      run: () => runs.push(s.id ?? `s${i}`),
    })),
  );
  return { r, runs, wait: (ms: number) => (now += ms) };
}

describe("keys", () => {
  it("reads and matches Mod, Shift and Alt, as ⌘ on a Mac and Ctrl elsewhere", () => {
    expect(parseChord("Mod+Shift+K")).toEqual({ key: "k", mod: true, shift: true, alt: false });
    expect(matchesChord(press("k", { ctrlKey: true }), parseChord("Mod+K"), false)).toBe(true);
    expect(matchesChord(press("k", { metaKey: true }), parseChord("Mod+K"), true)).toBe(true);
    expect(matchesChord(press("k", { ctrlKey: true }), parseChord("Mod+K"), true)).toBe(false);
    expect(matchesChord(press("K", { ctrlKey: true, shiftKey: true }), parseChord("Mod+K"), false)).toBe(false);
    // Symbols are typed with or without Shift depending on the keyboard.
    expect(matchesChord(press("?", { shiftKey: true }), parseChord("?"), false)).toBe(true);
    expect(matchesChord(press("+", { ctrlKey: true, shiftKey: true }), parseChord("Mod++"), false)).toBe(true);
  });

  it("shows keys the way each platform writes them", () => {
    expect(formatKeys("Mod+K", true)).toBe("⌘K");
    expect(formatKeys("Mod+K", false)).toBe("Ctrl+K");
    expect(formatKeys("g d", false)).toBe("G then D");
    expect(formatKeys("Alt+ArrowLeft", false)).toBe("Alt+←");
  });
});

describe("the registry", () => {
  it("runs single keys and two-key sequences, within a moment", () => {
    const { r, runs, wait } = registry([
      { id: "help", keys: ["?"] },
      { id: "docs", keys: ["g d"] },
    ]);
    expect(r.handle(press("?"))).toBe(true);
    r.handle(press("g"));
    r.handle(press("d"));
    expect(runs).toEqual(["help", "docs"]);

    r.handle(press("g"));
    wait(5000);
    expect(r.handle(press("d"))).toBe(false);
    expect(runs).toEqual(["help", "docs"]);
  });

  it("leaves letters to a field being typed in, but not Mod shortcuts", () => {
    const input = document.createElement("input");
    const { r, runs } = registry([
      { id: "next", keys: ["j"] },
      { id: "palette", keys: ["Mod+K"] },
    ]);
    expect(r.handle(press("j", {}, input))).toBe(false);
    expect(r.handle(press("k", { ctrlKey: true }, input))).toBe(true);
    expect(runs).toEqual(["palette"]);
    expect(isTyping(input)).toBe(true);
  });

  it("lets the newest registration of a key win, and gives the key back when it goes", () => {
    const { r, runs } = registry([{ id: "app", keys: ["/"] }]);
    const unregister = r.register([
      { id: "page", title: "Page", group: "Docs", keys: ["/"], run: () => runs.push("page") },
    ]);
    r.handle(press("/"));
    unregister();
    r.handle(press("/"));
    expect(runs).toEqual(["page", "app"]);
  });

  it("skips a shortcut whose condition is false, and a key a field already handled", () => {
    const { r, runs } = registry([{ id: "close", keys: ["Escape"], when: () => false }]);
    expect(r.handle(press("Escape"))).toBe(false);
    const handled = press("?");
    handled.preventDefault();
    expect(r.handle(handled)).toBe(false);
    expect(runs).toEqual([]);
  });
});

describe("the command palette", () => {
  const run = () => {};
  const items = [
    ...commandItems([
      { id: "docs", keys: ["g d"], title: "Go to Docs", group: "Go to", run },
      { id: "next", keys: ["j"], title: "Next in the list", group: "Lists", run, notInPalette: true },
    ]),
    { key: "doc:1", kind: "doc" as const, title: "Launch plan", detail: "Marketing", run },
    { key: "product:1", kind: "product" as const, title: "Docs site", run },
  ];

  it("lists commands, with their keys, but not list movement", () => {
    expect(items.filter((i) => i.kind === "command").map((i) => [i.title, i.keys])).toEqual([
      ["Go to Docs", "G then D"],
    ]);
  });

  it("finds anything by title, commands only after >, and puts recent choices first", () => {
    expect(rankItems(items, "launch", []).map((i) => i.key)).toEqual(["doc:1"]);
    expect(rankItems(items, ">docs", []).map((i) => i.key)).toEqual(["command:docs"]);
    expect(rankItems(items, "", ["doc:1"]).map((i) => i.key)).toEqual(["doc:1", "command:docs"]);
    expect(rankItems(items, "marketing", []).map((i) => i.key)).toEqual(["doc:1"]);
  });
});

describe("moving through lists", () => {
  afterEach(() => {
    document.body.innerHTML = "";
  });

  it("moves focus to the next and previous row's link, from outside the list to its ends", () => {
    document.body.innerHTML = `
      <ul><li data-list-item><a href="/a">A</a></li><li data-list-item><a href="/b">B</a></li></ul>
      <div hidden><a data-list-item href="/hidden">Hidden</a></div>`;
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    moveInList(1);
    expect(document.activeElement?.textContent).toBe("A");
    moveInList(1);
    moveInList(1);
    expect(document.activeElement?.textContent).toBe("B");
    moveInList(-1);
    expect(document.activeElement?.textContent).toBe("A");
  });
});
