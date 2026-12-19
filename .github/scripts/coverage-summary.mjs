/**
 * Prints test coverage as a Markdown table for the CI run's summary: `coverage-summary.mjs server <TestResults>` (the
 * .NET collector's Cobertura files) or `coverage-summary.mjs client <coverage>` (Vitest's JSON summary).
 * It only reports: coverage shows which code no test runs, not whether the tests are any good.
 */
import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";

const [kind, folder] = process.argv.slice(2);
/** Lines and covered lines, by area. */
const areas = new Map();
const add = (area, total, covered) => {
  const sum = areas.get(area) ?? { total: 0, covered: 0 };
  areas.set(area, { total: sum.total + total, covered: sum.covered + covered });
};

if (kind === "server") {
  const files = readdirSync(folder, { recursive: true })
    .map((f) => join(folder, f))
    .filter((f) => f.endsWith("coverage.cobertura.xml"))
    .sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
  if (!files[0]) throw new Error(`No coverage.cobertura.xml in ${folder}.`);
  for (const [, name, body] of readFileSync(files[0], "utf8").matchAll(/<package name="([^"]+)"(.*?)<\/package>/gs)) {
    // A line is listed again for each class and method it's in: count it once per file.
    for (const [, file, lines] of body.matchAll(/<class [^>]*filename="([^"]+)"(.*?)<\/class>/gs)) {
      if (/[/\\](Migrations|obj)[/\\]/.test(file)) continue;
      for (const [, line, hits] of lines.matchAll(/<line number="(\d+)" hits="(\d+)"/g)) {
        const key = `${name}|${file}|${line}`;
        areas.set(key, (areas.get(key) ?? 0) || Number(hits));
      }
    }
  }
  const lines = [...areas];
  areas.clear();
  for (const [key, hits] of lines) add(key.split("|")[0], 1, hits > 0 ? 1 : 0);
} else {
  const { total: _, ...files } = JSON.parse(readFileSync(join(folder, "coverage-summary.json"), "utf8"));
  for (const [file, { lines }] of Object.entries(files))
    add(relative(process.cwd(), file).split(/[/\\]/).slice(0, 2).join("/"), lines.total, lines.covered);
}

const percent = ({ total, covered }) => (total ? `${((covered / total) * 100).toFixed(1)}%` : "–");
const all = [...areas.values()].reduce((a, b) => ({ total: a.total + b.total, covered: a.covered + b.covered }));
console.log(`### ${kind === "server" ? "Server" : "Client"} lines run by tests: ${percent(all)}\n`);
console.log("| Project | Lines | Run by tests |\n| --- | ---: | ---: |");
for (const [area, sum] of [...areas].sort()) console.log(`| ${area} | ${sum.total} | ${percent(sum)} |`);
