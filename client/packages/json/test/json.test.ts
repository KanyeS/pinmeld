import { describe, expect, it } from "vitest";
import {
  asList,
  asNumber,
  asObject,
  asString,
  defined,
  isString,
  parseJson,
  problemText,
  readJson,
} from "../src/index";

describe("reading data from outside", () => {
  it("parses JSON, and answers undefined for anything else", () => {
    expect(parseJson('{"a":1}')).toEqual({ a: 1 });
    expect(parseJson("null")).toBeNull();
    for (const bad of ["", "{", "<html>", null, undefined]) expect(parseJson(bad)).toBeUndefined();
  });

  it("reads an object's fields only from an object", () => {
    expect(asObject({ a: 1 })).toEqual({ a: 1 });
    for (const other of [null, undefined, 3, "text", [1, 2]]) expect(asObject(other)).toEqual({});
  });

  it("keeps only values of the right type", () => {
    expect([asString("a"), asString(1), asString(null)]).toEqual(["a", undefined, undefined]);
    expect([asNumber(1.5), asNumber("1"), asNumber(Number.NaN), asNumber(parseJson("1e999"))]).toEqual([
      1.5,
      undefined,
      undefined,
      undefined,
    ]);
    expect(asList(["a", 1, null, "b"], isString)).toEqual(["a", "b"]);
    expect(asList({ length: 1, 0: "a" }, isString)).toEqual([]);
  });

  it("reads a response's body, whatever it is", async () => {
    expect(await readJson(new Response('{"ok":true}'))).toEqual({ ok: true });
    expect(await readJson(new Response("<h1>502</h1>"))).toBeUndefined();
    expect(await readJson(new Response(null, { status: 204 }))).toBeUndefined();
  });

  it("finds the server's message in a refused request", async () => {
    expect(await problemText(new Response('{"title":"No","detail":"Because"}'))).toBe("Because");
    expect(await problemText(new Response('{"title":"No"}'))).toBe("No");
    expect(await problemText(new Response('{"title":5}'))).toBeUndefined();
    expect(await problemText(new Response("Bad gateway"))).toBeUndefined();
  });
});

it("defined leaves out the keys that hold undefined, and only those", () => {
  const given = { a: 1, b: undefined, c: null, d: "", e: false };
  expect(Object.keys(defined(given))).toEqual(["a", "c", "d", "e"]);
  expect(Object.keys(given)).toHaveLength(5);
});
