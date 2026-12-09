import { afterEach, describe, expect, it } from "vitest";
import { followPages, isRememberable, LAST_PAGE_KEY, rememberPage, restoreLastPage } from "../src/lib/lastPage";
import { navigate } from "../src/lib/router";

describe("remembering the last page (desktop app)", () => {
  afterEach(() => {
    localStorage.clear();
    window.history.replaceState(null, "", "/");
  });

  it("remembers the viewer's pages, not share links or server addresses", () => {
    expect(isRememberable("/orgs/1/docs/2?diagram=3#intro")).toBe(true);
    expect(isRememberable("/")).toBe(true);
    expect(isRememberable("/s/token")).toBe(false);
    expect(isRememberable("/auth/login")).toBe(false);
    expect(isRememberable("/api/me")).toBe(false);
    expect(isRememberable("/sites/demo/")).toBe(false);
    expect(isRememberable("//evil.example/x")).toBe(false);
    expect(isRememberable("https://evil.example/")).toBe(false);
  });

  it("goes back to the remembered page when the app opens at its start page", () => {
    window.history.replaceState(null, "", "/orgs/1/docs/2?x=1#h");
    rememberPage();
    expect(localStorage.getItem(LAST_PAGE_KEY)).toBe("/orgs/1/docs/2?x=1#h");

    window.history.replaceState(null, "", "/");
    restoreLastPage();
    expect(window.location.pathname + window.location.search + window.location.hash).toBe("/orgs/1/docs/2?x=1#h");
  });

  it("leaves a deep link alone, and ignores anything unsafe that was stored", () => {
    localStorage.setItem(LAST_PAGE_KEY, "/orgs/1/docs/2");
    window.history.replaceState(null, "", "/comments/5");
    restoreLastPage();
    expect(window.location.pathname).toBe("/comments/5");

    localStorage.setItem(LAST_PAGE_KEY, "//evil.example/");
    window.history.replaceState(null, "", "/");
    restoreLastPage();
    expect(window.location.pathname).toBe("/");
  });

  it("follows the person around the app", () => {
    followPages();
    navigate("/tasks");
    expect(localStorage.getItem(LAST_PAGE_KEY)).toBe("/tasks");
    window.history.replaceState(null, "", "/tasks?task=WEB-1");
    window.dispatchEvent(new Event("blur"));
    expect(localStorage.getItem(LAST_PAGE_KEY)).toBe("/tasks?task=WEB-1");
  });
});
