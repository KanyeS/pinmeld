import { useEffect, useRef, useSyncExternalStore } from "react";

/**
 * Every keyboard shortcut in the viewer, in one place: one key listener for the whole app, and a list the shortcut help
 * (?) and the command palette (Mod+K) are built from, so they always show what works on the page you're on.
 *
 * Keys are written like "Mod+K", "Shift+?", "g d" (G, then D), "Alt+ArrowLeft". Mod is ⌘ on a Mac and Ctrl elsewhere.
 * While typing (an input, a textarea, the editor), only shortcuts with Mod or Alt, or that say `whileTyping`, run.
 * Pages register theirs with useShortcuts while they're shown; the newest registration of a key wins, so a page can
 * take over a key from the app while it's open.
 */

export type ShortcutGroup = "General" | "Go to" | "Lists" | "Docs" | "Graph" | "Kanban" | "Window";

export interface Shortcut {
  id: string;
  /** One or more ways to press it, e.g. ["Mod+["] or ["Mod+[", "Alt+ArrowLeft"]. */
  keys: string[];
  title: string;
  group: ShortcutGroup;
  run: () => void;
  /** Runs even while typing in a field (Mod and Alt shortcuts always do). */
  whileTyping?: boolean;
  /** Left out of the command palette (e.g. "move down a list", which needs a list on screen). */
  notInPalette?: boolean;
  /** Only while this is true; otherwise the key is left alone, for the page or the browser. */
  when?: () => boolean;
}

export const isMac = (): boolean => /Mac|iPhone|iPad/.test(globalThis.navigator?.platform ?? "");

/** One key press of a shortcut: its key (lower case for letters) and modifiers. */
interface Chord {
  key: string;
  mod: boolean;
  shift: boolean;
  alt: boolean;
}

export function parseChord(text: string): Chord {
  const parts = text.split("+");
  // "Mod++" means Mod and the + key.
  const key = text.endsWith("++") ? "+" : (parts.pop() ?? "");
  const has = (name: string) => parts.some((p) => p.toLowerCase() === name);
  return { key: key.length === 1 ? key.toLowerCase() : key, mod: has("mod"), shift: has("shift"), alt: has("alt") };
}

/** "g d" → two chords. */
export const parseKeys = (keys: string): Chord[] => keys.trim().split(/\s+/).map(parseChord);

/** The key an event is for: letters in lower case; with Alt on a Mac (which types other characters), the physical key. */
function eventKey(e: KeyboardEvent): string {
  if (e.altKey && /^(Key[A-Z]|Digit\d)$/.test(e.code)) return e.code.slice(-1).toLowerCase();
  return e.key.length === 1 ? e.key.toLowerCase() : e.key;
}

export function matchesChord(e: KeyboardEvent, chord: Chord, mac = isMac()): boolean {
  if (eventKey(e) !== chord.key) return false;
  const mod = mac ? e.metaKey : e.ctrlKey;
  const other = mac ? e.ctrlKey : e.metaKey;
  if (mod !== chord.mod || other || e.altKey !== chord.alt) return false;
  // Shift is part of a letter's identity ("Shift+N" ≠ "N"), but symbols are typed with or without it depending on the
  // keyboard ("?" is Shift+/ on some, a key of its own on others), so it's only checked for letters, digits and named keys.
  const symbol = chord.key.length === 1 && !/[a-z0-9]/.test(chord.key);
  return symbol || e.shiftKey === chord.shift;
}

/** Whether the person is typing in a field, where plain letters must stay letters. */
export function isTyping(target: EventTarget | null): boolean {
  return (
    target instanceof Element &&
    !!target.closest("input, textarea, select, [contenteditable=''], [contenteditable=true], .cm-editor")
  );
}

/** How a shortcut's keys are shown: "⌘K" on a Mac, "Ctrl+K" elsewhere; "G then D" for a sequence. */
export function formatKeys(keys: string, mac = isMac()): string {
  const names: Record<string, string> = {
    ArrowLeft: "←",
    ArrowRight: "→",
    ArrowUp: "↑",
    ArrowDown: "↓",
    Escape: "Esc",
    Enter: "Enter",
    " ": "Space",
  };
  return parseKeys(keys)
    .map((c) => {
      const key = names[c.key] ?? (c.key.length === 1 ? c.key.toUpperCase() : c.key);
      if (mac) return `${c.mod ? "⌘" : ""}${c.alt ? "⌥" : ""}${c.shift ? "⇧" : ""}${key}`;
      return [c.mod && "Ctrl", c.alt && "Alt", c.shift && "Shift", key].filter(Boolean).join("+");
    })
    .join(" then ");
}

/** How long the second key of a sequence ("g d") may take. */
const SEQUENCE_MS = 1200;

/**
 * The registry and its key handling. One instance (`shortcuts`) serves the app; tests make their own.
 */
export class ShortcutRegistry {
  #entries: { shortcut: Shortcut; order: number }[] = [];
  #order = 0;
  #pending: { chords: Chord[]; at: number }[] = [];
  #listeners = new Set<() => void>();
  #snapshot: Shortcut[] = [];

  constructor(
    private readonly now: () => number = () => Date.now(),
    private readonly mac: () => boolean = isMac,
  ) {}

  register(list: Shortcut[]): () => void {
    const added = list.map((shortcut) => ({ shortcut, order: ++this.#order }));
    this.#entries.push(...added);
    this.#changed();
    return () => {
      this.#entries = this.#entries.filter((e) => !added.includes(e));
      this.#changed();
    };
  }

  /** What's registered now, the newest of any key first; for the help and the palette. */
  all(): Shortcut[] {
    return this.#snapshot;
  }

  subscribe = (onChange: () => void): (() => void) => {
    this.#listeners.add(onChange);
    return () => this.#listeners.delete(onChange);
  };

  #changed() {
    const seen = new Set<string>();
    this.#snapshot = [...this.#entries]
      .sort((a, b) => b.order - a.order)
      .map((e) => e.shortcut)
      .filter((s) => !seen.has(s.id) && seen.add(s.id));
    for (const listener of this.#listeners) listener();
  }

  /** Handles a key press: true if a shortcut took it (or it started a sequence). */
  handle(e: KeyboardEvent): boolean {
    if (e.defaultPrevented || e.isComposing || ["Shift", "Control", "Alt", "Meta"].includes(e.key)) return false;
    const typing = isTyping(e.target);
    const mac = this.mac();
    const now = this.now();
    const pending = this.#pending.filter((p) => now - p.at <= SEQUENCE_MS);
    this.#pending = [];

    const candidates = this.#snapshot
      .filter((shortcut) => shortcut.when?.() !== false)
      .flatMap((shortcut) => shortcut.keys.map((keys) => ({ shortcut, chords: parseKeys(keys) })));
    const allowed = (s: Shortcut, chords: Chord[]) => !typing || s.whileTyping || chords.every((c) => c.mod || c.alt);

    // The second key of a sequence first, then single keys; the first registered (newest) wins.
    for (const p of pending) {
      for (const { shortcut, chords } of candidates) {
        if (chords.length === p.chords.length + 1 && p.chords.every((c, i) => sameChord(c, chords[i]!))) {
          if (matchesChord(e, chords.at(-1)!, mac) && allowed(shortcut, chords)) return this.#run(e, shortcut);
        }
      }
    }
    for (const { shortcut, chords } of candidates) {
      if (chords.length === 1 && matchesChord(e, chords[0]!, mac) && allowed(shortcut, chords))
        return this.#run(e, shortcut);
    }
    const starts = candidates.filter(
      ({ shortcut, chords }) => chords.length > 1 && matchesChord(e, chords[0]!, mac) && allowed(shortcut, chords),
    );
    if (starts.length) {
      this.#pending = [{ chords: [starts[0]!.chords[0]!], at: now }];
      e.preventDefault();
      return true;
    }
    return false;
  }

  #run(e: KeyboardEvent, shortcut: Shortcut): boolean {
    e.preventDefault();
    shortcut.run();
    return true;
  }
}

const sameChord = (a: Chord, b: Chord) => a.key === b.key && a.mod === b.mod && a.shift === b.shift && a.alt === b.alt;

export const shortcuts = new ShortcutRegistry();

let listening = false;
function listen() {
  if (listening || typeof window === "undefined") return;
  listening = true;
  // Bubbling, so a field or dialog that handles a key itself (and calls preventDefault) keeps it.
  window.addEventListener("keydown", (e) => shortcuts.handle(e));
}

/**
 * Registers shortcuts while the component is shown. `run`s always see the latest props: the list is read through a
 * ref, so it can be written inline without memoising.
 */
export function useShortcuts(list: Shortcut[]): void {
  const latest = useRef(list);
  latest.current = list;
  const signature = list.map((s) => `${s.id}:${s.keys.join(",")}:${s.title}`).join("|");
  // biome-ignore lint/correctness/useExhaustiveDependencies: re-registered only when the shortcuts themselves change
  useEffect(() => {
    listen();
    return shortcuts.register(
      latest.current.map((s) => ({ ...s, run: () => latest.current.find((x) => x.id === s.id)?.run() })),
    );
  }, [signature]);
}

/** The shortcuts registered now, kept up to date. */
export function useRegisteredShortcuts(): Shortcut[] {
  return useSyncExternalStore(shortcuts.subscribe, () => shortcuts.all());
}

/** The keys a shortcut is shown with in the palette and on buttons ("⌘K"), or "" if it isn't registered. */
export function shortcutLabel(id: string): string {
  const s = shortcuts.all().find((x) => x.id === id);
  return s?.keys[0] ? formatKeys(s.keys[0]) : "";
}
