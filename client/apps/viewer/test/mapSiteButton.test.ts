import { describe, expect, it } from "vitest";
import { EXTENSION_ID } from "../src/lib/extension";
import { mapperUrl } from "../src/sitemaps/OpenMapper";

describe("opening the extension's mapper", () => {
  it("for a hosted site: kept to its folder, a new map in the site's space", () => {
    const url = new URL(
      mapperUrl({
        url: "https://pinmeld.example.com/sites/proto/",
        scope: "https://pinmeld.example.com/sites/proto/",
        title: "Proto map",
        orgId: "o1",
        projectId: "p1",
      }),
    );
    expect(url.protocol).toBe("chrome-extension:");
    expect(url.host).toBe(EXTENSION_ID);
    expect(url.pathname).toBe("/sitemap.html");
    expect(Object.fromEntries(url.searchParams)).toEqual({
      url: "https://pinmeld.example.com/sites/proto/",
      scope: "https://pinmeld.example.com/sites/proto/",
      title: "Proto map",
      org: "o1",
      project: "p1",
    });
  });

  it("to run a map again: the map chosen", () => {
    const url = new URL(
      mapperUrl({ url: "https://www.youtube.com/", orgId: "o1", map: { docId: "m1", title: "www.youtube.com" } }),
    );
    expect(Object.fromEntries(url.searchParams)).toEqual({
      url: "https://www.youtube.com/",
      org: "o1",
      map: "m1",
      mapTitle: "www.youtube.com",
    });
  });
});
