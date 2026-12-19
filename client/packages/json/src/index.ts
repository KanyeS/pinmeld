/**
 * Reading data from outside the program (a response, a file, localStorage, a web page): it's `unknown` until it has been
 * looked at. A cast on parsed JSON would only tell the compiler to believe it; these check. The architecture tests keep
 * such casts out. Unit-tested: test/json.test.ts.
 */

export type JsonObject = Record<string, unknown>;

export const isObject = (value: unknown): value is JsonObject =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/** The value as an object to read fields from; empty when it isn't one, so every field reads as undefined. */
export const asObject = (value: unknown): JsonObject => (isObject(value) ? value : {});

export const asString = (value: unknown): string | undefined => (typeof value === "string" ? value : undefined);

/** A finite number (JSON has no others, but a parsed "1e999" is Infinity). */
export const asNumber = (value: unknown): number | undefined =>
  typeof value === "number" && Number.isFinite(value) ? value : undefined;

/** The items of a list that pass `check`; empty when it isn't a list. */
export const asList = <T>(value: unknown, check: (item: unknown) => item is T): T[] =>
  Array.isArray(value) ? value.filter(check) : [];

export const isString = (value: unknown): value is string => typeof value === "string";

/** Parses JSON, or undefined when the text isn't JSON (or there's none). */
export function parseJson(text: string | null | undefined): unknown {
  if (text === null || text === undefined) return undefined;
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

/** A response's JSON body, or undefined when it has none. */
export async function readJson(response: Response): Promise<unknown> {
  return parseJson(await response.text().catch(() => undefined));
}

/** The server's message for a refused request (a problem's detail or title), if it gave one. */
export async function problemText(response: Response): Promise<string | undefined> {
  const problem = asObject(await readJson(response));
  return asString(problem.detail) ?? asString(problem.title);
}

/** An object's type once the keys holding undefined are gone: each key that could hold it may be missing instead. */
type Defined<T> = T extends unknown
  ? { [K in keyof T as undefined extends T[K] ? never : K]: T[K] } & {
      [K in keyof T as undefined extends T[K] ? K : never]?: Exclude<T[K], undefined>;
    }
  : never;

/**
 * The object without the keys that hold undefined, for code that isn't ours and tells "missing" from "undefined"
 * (exactOptionalPropertyTypes has the compiler say where).
 */
export const defined = <T extends object>(value: T): Defined<T> =>
  Object.fromEntries(Object.entries(value).filter(([, v]) => v !== undefined)) as Defined<T>;
