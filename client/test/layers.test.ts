import { describe, expect, it } from "vitest";
import { LIB_IMPORTS, LONG_FILES, WRONG_WAY } from "./known-violations";
import { cyclesIn, noLongerNeeded } from "./layers";
import { importsOf, importTarget, lineCount, sourceFiles } from "./source";

/**
 * Keeps the parts of each app apart, so one can be changed without the others. What broke these rules already is in
 * known-violations.ts, so only new code fails.
 */

const files = sourceFiles();

/** What an app's files import from the app itself, by paths inside its src/. */
function importsWithin(app: string) {
  const inside = `${app}/src/`;
  return files
    .filter((file) => file.startsWith(inside))
    .flatMap((file) =>
      importsOf(file)
        .map((specifier) => importTarget(file, specifier))
        .filter((target) => target?.startsWith(inside))
        .map((target) => ({ file: file.slice(inside.length), target: target?.slice(inside.length) ?? "" })),
    );
}

/** The folder of src/ a path is in; null for the files that put the app together (App.tsx, main.tsx). */
const folderOf = (path: string) => (path.includes("/") ? (path.split("/")[0] ?? null) : null);

describe.each(Object.entries(WRONG_WAY))("the folders of %s", (app, known) => {
  /** "from -> to", with the imports that make it so. lib/ is left out: it has a rule of its own below. */
  const edges = new Map<string, string[]>();
  for (const { file, target } of importsWithin(app)) {
    const [from, to] = [folderOf(file), folderOf(target)];
    if (!from || !to || from === to || from === "lib" || to === "lib") continue;
    const edge = `${from} -> ${to}`;
    edges.set(edge, [...(edges.get(edge) ?? []), `${file} imports ${target}`]);
  }

  it("finds the imports it checks", () => {
    expect(edges.size).toBeGreaterThan(2);
  });

  it("have no cycles", () => {
    const cycles = cyclesIn([...edges.keys()].filter((edge) => !known.includes(edge)));
    // One new import can close many: the shortest say it best.
    const shortest = cycles.sort((a, b) => a.split(" -> ").length - b.split(" -> ").length).slice(0, 3);
    const why = shortest.map((cycle) => {
      const parts = cycle.split(" -> ");
      const imports = parts.slice(1).map((to, i) => {
        const edge = `${parts[i]} -> ${to}`;
        return `  ${edge}: ${edges.get(edge)?.slice(0, 3).join("; ")}`;
      });
      return [cycle, ...imports].join("\n");
    });
    expect(why, "Move what both need to lib/ or a package, or pass it in").toEqual([]);
  });

  it("need every known wrong-way dependency on the list", () => {
    const fixed = noLongerNeeded(edges.keys(), known);
    expect(fixed, "Fixed: take these off WRONG_WAY in known-violations.ts").toEqual([]);
  });
});

describe("lib/", () => {
  it.each(Object.keys(WRONG_WAY))("of %s imports nothing from the rest of the app", (app) => {
    const found = importsWithin(app)
      .filter(({ file, target }) => folderOf(file) === "lib" && folderOf(target) !== "lib")
      .map(({ file, target }) => `${file} imports ${target}`);
    const known = app === "apps/viewer" ? LIB_IMPORTS : [];
    expect(
      found.filter((i) => !known.includes(i)),
      "Everything uses lib/, so it can't use them: move this to the folder it's about",
    ).toEqual([]);
    expect(
      known.filter((i) => !found.includes(i)),
      "Fixed: take these off LIB_IMPORTS in known-violations.ts",
    ).toEqual([]);
  });
});

describe("file size", () => {
  /** Not proof that something is wrong: a prompt to ask whether the file still does one job. */
  const WORTH_A_LOOK = 600;
  /** Room for small changes to a file that's already long. */
  const STEP = 50;

  it(`no more files grow past ${WORTH_A_LOOK} lines, and the long ones don't grow`, () => {
    const problems = files.flatMap((file) => {
      const lines = lineCount(file);
      const limit = LONG_FILES[file];
      if (lines > (limit ?? WORTH_A_LOOK)) return [`${file}: ${lines} lines. Does it do more than one job? Split it`];
      if (limit === undefined) return [];
      if (lines <= WORTH_A_LOOK) return [`${file}: ${lines} lines now. Take it off LONG_FILES`];
      const lower = Math.ceil(lines / STEP) * STEP;
      return limit - lower > STEP ? [`${file}: ${lines} lines now. Lower it to ${lower} in LONG_FILES`] : [];
    });
    const gone = Object.keys(LONG_FILES).filter((file) => !files.includes(file));
    expect([...problems, ...gone.map((file) => `${file}: gone. Take it off LONG_FILES`)]).toEqual([]);
  });
});

describe("the checks above", () => {
  it("find a cycle, and say where it goes", () => {
    expect(cyclesIn(["a -> b", "b -> c"])).toEqual([]);
    expect(cyclesIn(["a -> b", "b -> a"])).toEqual(["a -> b -> a"]);
    expect(cyclesIn(["a -> b", "b -> c", "c -> a", "d -> a"])).toEqual(["a -> b -> c -> a"]);
  });

  it("say when a known wrong-way dependency is fixed", () => {
    expect(noLongerNeeded(["a -> b", "b -> a"], ["b -> a"])).toEqual([]);
    expect(noLongerNeeded(["a -> b"], ["b -> a"])).toEqual(["b -> a"]);
    expect(noLongerNeeded(["b -> a"], ["b -> a"])).toEqual(["b -> a"]);
    // Either one can go, but not both.
    expect(noLongerNeeded(["a -> b", "b -> a"], ["a -> b", "b -> a"])).toEqual(["a -> b"]);
  });
});
