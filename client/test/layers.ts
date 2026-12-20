/**
 * Which part of a codebase may depend on which, for the architecture tests: finding cycles, and telling when a known one
 * is gone. A dependency is written "from -> to".
 */

const parse = (edge: string): [string, string] => {
  const [from = "", to = ""] = edge.split(" -> ");
  return [from, to];
};

/** A way from one part to another along the edges, both ends included, or null. */
function pathBetween(edges: Iterable<string>, from: string, to: string): string[] | null {
  const next = new Map<string, string[]>();
  for (const edge of edges) {
    const [a, b] = parse(edge);
    next.set(a, [...(next.get(a) ?? []), b]);
  }
  const paths = [[from]];
  const seen = new Set([from]);
  for (let path = paths.shift(); path; path = paths.shift()) {
    const last = path.at(-1) ?? "";
    if (last === to) return path;
    for (const part of next.get(last) ?? []) {
      if (seen.has(part)) continue;
      seen.add(part);
      paths.push([...path, part]);
    }
  }
  return null;
}

/** The shortest cycle through each edge that's in one, each cycle once: ["a -> b -> a"]. */
export function cyclesIn(edges: Iterable<string>): string[] {
  const all = [...edges];
  const cycles = new Map<string, string>();
  for (const edge of all) {
    const [from, to] = parse(edge);
    const back = pathBetween(all, to, from);
    if (!back) continue;
    const parts = [...back].sort().join();
    if (!cycles.has(parts)) cycles.set(parts, [from, ...back].join(" -> "));
  }
  return [...cycles.values()];
}

/** The known wrong-way dependencies that are gone, or that no longer close a cycle: they can come off the list. */
export function noLongerNeeded(edges: Iterable<string>, known: readonly string[]): string[] {
  const present = new Set(edges);
  const kept = new Set([...present].filter((edge) => !known.includes(edge)));
  return known.filter((edge) => {
    const [from, to] = parse(edge);
    if (present.has(edge) && pathBetween(kept, to, from)) return false;
    if (present.has(edge)) kept.add(edge);
    return true;
  });
}
