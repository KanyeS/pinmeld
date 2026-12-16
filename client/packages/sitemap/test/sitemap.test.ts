import { describe, expect, it } from "vitest";
import type { CollectedPage } from "../src";
import {
  type CrawlDeps,
  crawl,
  hostedScope,
  LEFT_SITE,
  looksLikeSignIn,
  openUrl,
  type PageReport,
  pageUrl,
  parseRobots,
  parseSitemap,
  RouteLearner,
  routeOf,
} from "../src";

const SITE = "https://shop.example.com";

describe("which links a site map follows", () => {
  it("keeps pages on the same site, without query or fragment", () => {
    expect(pageUrl("/products?page=2#reviews", `${SITE}/`, SITE)).toBe(`${SITE}/products`);
    expect(pageUrl("https://elsewhere.example.org/", `${SITE}/`, SITE)).toBeNull();
    expect(pageUrl("mailto:hi@example.com", `${SITE}/`, SITE)).toBeNull();
    expect(pageUrl("javascript:void(0)", `${SITE}/`, SITE)).toBeNull();
  });

  it("opens a page at its full address, less tracking parameters", () => {
    expect(openUrl("/watch?v=abc123&utm_source=x&si=share#t=10", `${SITE}/`, SITE)).toBe(`${SITE}/watch?v=abc123`);
    expect(openUrl("/products?utm_campaign=y", `${SITE}/`, SITE)).toBe(`${SITE}/products`);
    expect(openUrl("/logout?next=/", `${SITE}/`, SITE)).toBeNull();
  });

  it("keeps fragment routes for apps that route by fragment", () => {
    expect(pageUrl("#/settings/profile", `${SITE}/app`, SITE)).toBe(`${SITE}/app#/settings/profile`);
    expect(pageUrl("#top", `${SITE}/app`, SITE)).toBe(`${SITE}/app`);
  });

  it("never follows links that look like actions, or files", () => {
    for (const href of ["/logout", "/account/sign-out", "/items/3/delete", "/x?action=remove", "/unsubscribe/abc"]) {
      expect(pageUrl(href, `${SITE}/`, SITE), href).toBeNull();
    }
    for (const href of ["/report.pdf", "/logo.svg", "/data.json", "/app.js"]) {
      expect(pageUrl(href, `${SITE}/`, SITE), href).toBeNull();
    }
    // Words that only contain an action aren't actions.
    expect(pageUrl("/removals-guide", `${SITE}/`, SITE)).toBe(`${SITE}/removals-guide`);
  });

  it("groups addresses that differ only by an id into one route", () => {
    expect(routeOf(`${SITE}/products/42`)).toBe("/products/:id");
    expect(routeOf(`${SITE}/docs/01a24778-c584-7438-91e5-3b4cfaab4da7`)).toBe("/docs/:id");
    expect(routeOf(`${SITE}/sites/0123456789abcdef0123456789abcdef/`)).toBe("/sites/:id");
    expect(routeOf(`${SITE}/blog/2026-12/hello-world`)).toBe("/blog/:id/hello-world");
    expect(routeOf(`${SITE}/shop/blue-widget-12345`)).toBe("/shop/:id");
    expect(routeOf(`${SITE}/u/01HZY3KQ7M8N9P0QRSTVWXYZAB`)).toBe("/u/:id");
    expect(routeOf(`${SITE}/getting-started`)).toBe("/getting-started");
    expect(routeOf(`${SITE}/app#/orders/7`)).toBe("/app#/orders/:id");
    expect(routeOf(`${SITE}/`)).toBe("/");
  });
});

describe("robots.txt", () => {
  const robots = parseRobots(`
User-agent: *
Disallow: /admin
Disallow: /*.php$
Allow: /admin/help

User-agent: OtherBot
Disallow: /

Sitemap: ${SITE}/sitemap-index.xml
`);

  it("follows the rules for every crawler, longest match winning", () => {
    expect(robots.allows("/admin/users")).toBe(false);
    expect(robots.allows("/admin/help/faq")).toBe(true);
    expect(robots.allows("/index.php")).toBe(false);
    expect(robots.allows("/index.php?x=1")).toBe(true);
    expect(robots.allows("/products")).toBe(true);
    expect(robots.sitemaps).toEqual([`${SITE}/sitemap-index.xml`]);
  });

  it("uses its own group when there is one", () => {
    const own = parseRobots("User-agent: *\nDisallow: /\n\nUser-agent: PinmeldSiteMap\nDisallow: /private");
    expect(own.allows("/products")).toBe(true);
    expect(own.allows("/private/x")).toBe(false);
  });

  it("allows everything without a robots.txt", () => {
    expect(parseRobots("").allows("/anything")).toBe(true);
  });
});

describe("sitemap.xml", () => {
  it("reads pages, and the sitemaps an index lists", () => {
    expect(
      parseSitemap(
        `<urlset><url><loc>${SITE}/a</loc></url><url><loc><![CDATA[${SITE}/b?x=1&amp;y=2]]></loc></url></urlset>`,
      ),
    ).toEqual({ pages: [`${SITE}/a`, `${SITE}/b?x=1&y=2`], sitemaps: [] });
    expect(parseSitemap(`<sitemapindex><sitemap><loc>${SITE}/s1.xml</loc></sitemap></sitemapindex>`)).toEqual({
      pages: [],
      sitemaps: [`${SITE}/s1.xml`],
    });
  });
});

/** A small site: pages and their links. */
function fakeSite(pages: Record<string, string[]>, files: Record<string, string> = {}) {
  const opened: string[] = [];
  const sent: PageReport[] = [];
  let clock = 0;
  const deps: CrawlDeps = {
    async open(url) {
      opened.push(url);
      const links = pages[new URL(url).pathname];
      if (!links) return { url, title: "Not found", status: 404, links: [], clickables: [] } satisfies CollectedPage;
      return { url, title: url, status: 200, links: links.map((href) => ({ href, text: href })), clickables: [] };
    },
    fetchText: async (url) => files[url] ?? null,
    send: async (batch) => {
      sent.push(...batch);
    },
    wait: async (ms) => {
      clock += ms;
    },
    now: () => clock,
  };
  return { deps, opened, sent, elapsed: () => clock };
}

describe("which parts of addresses are slugs", () => {
  const Y = "https://www.youtube.com";
  const learn = (learner: RouteLearner, paths: string[]) => {
    for (const p of paths) learner.observe(Y + p);
  };

  it("learns slugs from their siblings: many different names in one place", () => {
    const learner = new RouteLearner();
    learn(learner, ["/c/ThinkSchool", "/c/Veritasium", "/c/Kurzgesagt"]);
    expect(learner.route(`${Y}/c/ThinkSchool`)).toBe("/c/ThinkSchool"); // three could still be sections
    learn(learner, ["/c/MarquesBrownlee"]);
    expect(learner.groups).toEqual(["/c"]);
    expect(learner.route(`${Y}/c/ThinkSchool`)).toBe("/c/:slug");
    expect(learner.route(`${Y}/c/SomeoneNew/videos`)).toBe("/c/:slug/videos");
  });

  it("keeps sections: a few plain words, or names that repeat under every parent", () => {
    const learner = new RouteLearner();
    learn(learner, ["/settings/profile", "/settings/billing", "/settings/team", "/settings/security", "/settings/api"]);
    expect(learner.route(`${Y}/settings/billing`)).toBe("/settings/billing");

    // A channel's tabs: the same few names under each channel.
    learn(learner, ["/c/AlphaOne", "/c/BetaTwo", "/c/GammaThree", "/c/DeltaFour"]);
    for (const c of ["AlphaOne", "BetaTwo", "GammaThree"])
      learn(learner, [`/c/${c}/Videos`, `/c/${c}/Shorts`, `/c/${c}/Playlists`, `/c/${c}/Community`]);
    expect(learner.route(`${Y}/c/AlphaOne/Videos`)).toBe("/c/:slug/Videos");
    expect(learner.groups).toEqual(["/c"]);
  });

  it("never learns at the root, but knows handles", () => {
    const learner = new RouteLearner();
    learn(learner, ["/ThinkSchool", "/Veritasium", "/Kurzgesagt", "/MarquesBrownlee", "/LinusTechTips"]);
    expect(learner.groups).toEqual([]);
    expect(learner.route(`${Y}/@ThinkSchool`)).toBe("/@:handle");
    expect(routeOf(`${Y}/@think.school/videos`)).toBe("/@:handle/videos");
  });

  it("groups anything with enough siblings, and follows people's rules", () => {
    const many = new RouteLearner();
    learn(
      many,
      Array.from(
        { length: 12 },
        (_, i) => `/docs/${["intro", "api", "faq", "cli", "sdk", "auth", "logs", "env", "ci", "cd", "dns", "tls"][i]}`,
      ),
    );
    expect(many.route(`${Y}/docs/api`)).toBe("/docs/:slug");

    const kept = new RouteLearner([{ parent: "/docs", group: false }]);
    learn(
      kept,
      Array.from({ length: 12 }, (_, i) => `/docs/page-${i}-of-many`),
    );
    expect(kept.route(`${Y}/docs/page-1-of-many`)).toBe("/docs/page-1-of-many");
    expect(kept.groups).toEqual([]);

    const root = new RouteLearner([{ parent: "/", group: true }]);
    expect(root.route(`${Y}/ThinkSchool/videos`)).toBe("/:slug/videos");
  });
});

describe("the crawl", () => {
  it("keeps to a hosted site's folder, without the host's robots.txt or sitemap", async () => {
    const site = fakeSite(
      {
        "/sites/proto/": ["/sites/proto/about", "/", "/docs", "/sites/other/"],
        "/sites/proto/about": ["/sites/proto/"],
      },
      { [`${SITE}/robots.txt`]: "User-agent: *\nDisallow: /" },
    );
    await crawl(
      { startUrl: `${SITE}/sites/proto/`, maxPages: 50, delayMs: 0, scope: `${SITE}/sites/proto/` },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(site.opened).toEqual([`${SITE}/sites/proto/`, `${SITE}/sites/proto/about`]);
    expect(site.sent[0]?.links.map((l) => l.url)).toEqual([`${SITE}/sites/proto/about`]);
  });

  it("sends each page's screenshot after the page, and never in the page itself", async () => {
    const site = fakeSite({ "/": ["/about"], "/about": [] });
    const open = site.deps.open;
    const order: string[] = [];
    site.deps.open = async (url) => {
      const page = await open(url);
      if (typeof page === "string" || url.endsWith("/about")) return page;
      return { ...page, shot: { image: new Blob(["png"], { type: "image/png" }), width: 1280, height: 3000 } };
    };
    site.deps.send = async (batch) => {
      order.push(...batch.map((p) => `page ${p.url}`));
      expect(batch.every((p) => !("shot" in p))).toBe(true);
    };
    site.deps.sendShot = async (url, shot) => {
      order.push(`shot ${url} ${shot.width}x${shot.height}`);
      throw new Error("a failed screenshot doesn't stop the crawl");
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 10, delayMs: 0, batch: 1 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(result.visited).toBe(2);
    expect(order).toEqual([`page ${SITE}/`, `shot ${SITE}/ 1280x3000`, `page ${SITE}/about`]);
  });

  it("opens a few pages of a route it learned is slugs, and sends what it learned", async () => {
    const channels = ["ThinkSchool", "Veritasium", "Kurzgesagt", "MarquesBrownlee", "LinusTechTips", "TomScott"];
    const site = fakeSite({
      "/": channels.map((c) => `/c/${c}`),
      ...Object.fromEntries(channels.map((c) => [`/c/${c}`, ["/"]])),
    });
    const groups: string[][] = [];
    site.deps.send = async (batch, learned) => {
      site.sent.push(...batch);
      groups.push(learned);
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(site.opened).toHaveLength(1 + 3);
    expect(result.groups).toEqual(["/c"]);
    expect(groups.at(-1)).toEqual(["/c"]);
    expect(site.sent[0]?.links.map((l) => l.route)).toEqual(channels.map(() => "/c/:slug"));
  });

  it("counts as found only the pages it will still open", async () => {
    const channels = ["ThinkSchool", "Veritasium", "Kurzgesagt", "MarquesBrownlee", "LinusTechTips", "TomScott"];
    const site = fakeSite(
      {
        "/": [...channels.map((c) => `/c/${c}`), "/about", "/private/a"],
        ...Object.fromEntries(channels.map((c) => [`/c/${c}`, ["/"]])),
        "/about": ["/"],
      },
      { [`${SITE}/robots.txt`]: "User-agent: *\nDisallow: /private" },
    );
    const found: number[] = [];
    await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 },
      site.deps,
      (p) => found.push(p.queued),
      new AbortController().signal,
    );
    // After the start page: 3 of the 6 channels (one route) and /about; not the other channels, nor what robots.txt
    // disallows. Each page opened takes one off.
    expect(found.slice(1, 5)).toEqual([3, 2, 1, 0]);
  });

  it("opens pages with their query, but keeps them, and counts them as seen, without it", async () => {
    const site = fakeSite({ "/": ["/watch?v=1", "/watch?v=2", "/results?q=cats"], "/watch": [], "/results": [] });
    await crawl({ startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 }, site.deps, () => {}, new AbortController().signal);
    expect(site.opened).toEqual([`${SITE}/`, `${SITE}/watch?v=1`, `${SITE}/results?q=cats`]);
    expect(site.sent.map((p) => p.url)).toEqual([`${SITE}/`, `${SITE}/watch`, `${SITE}/results`]);
    expect(site.sent.find((p) => p.url === `${SITE}/watch`)?.finalUrl).toBeNull();
    // The home page's link to /watch keeps the addresses it was reached at; a link without a query keeps none.
    const links = site.sent[0]!.links;
    expect(links.find((l) => l.url === `${SITE}/watch`)?.opens).toEqual([`${SITE}/watch?v=1`, `${SITE}/watch?v=2`]);
    expect(links.find((l) => l.url === `${SITE}/results`)?.opens).toEqual([`${SITE}/results?q=cats`]);
  });

  it("keeps at most a few of a link's addresses with a query", async () => {
    const videos = Array.from({ length: 9 }, (_, i) => `/watch?v=${i}`);
    const site = fakeSite({ "/": [...videos, "/about"], "/watch": [], "/about": [] });
    await crawl({ startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 }, site.deps, () => {}, new AbortController().signal);
    const links = site.sent[0]!.links;
    expect(links.find((l) => l.url === `${SITE}/watch`)?.opens).toHaveLength(5);
    expect(links.find((l) => l.url === `${SITE}/about`)?.opens).toBeUndefined();
  });

  it("visits breadth first, records depth, and sends every page", async () => {
    const site = fakeSite({ "/": ["/a", "/b"], "/a": ["/a/deep", "/"], "/b": ["/missing"], "/a/deep": [] });
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(site.opened).toEqual([`${SITE}/`, `${SITE}/a`, `${SITE}/b`, `${SITE}/a/deep`, `${SITE}/missing`]);
    expect(site.sent.find((p) => p.url === `${SITE}/a/deep`)?.depth).toBe(2);
    expect(site.sent.find((p) => p.url === `${SITE}/missing`)?.status).toBe(404);
    expect(result).toMatchObject({ capped: false, stopped: false, visited: 5 });
  });

  it("opens only a few pages per route", async () => {
    const products = Array.from({ length: 20 }, (_, i) => `/products/${i + 1}`);
    const site = fakeSite({ "/": products, ...Object.fromEntries(products.map((p) => [p, []])) });
    await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, perRoute: 3 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(site.opened).toHaveLength(4);
    // Every product is still a link of the home page.
    expect(site.sent[0]?.links).toHaveLength(20);
  });

  it("respects robots.txt, waits between pages and says when it was capped", async () => {
    const site = fakeSite(
      { "/": ["/a", "/b", "/private/x", "/c"], "/a": [], "/b": [], "/c": [] },
      { [`${SITE}/robots.txt`]: "User-agent: *\nDisallow: /private" },
    );
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 3, delayMs: 1000 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(site.opened).not.toContain(`${SITE}/private/x`);
    expect(site.opened).toHaveLength(3);
    expect(site.elapsed()).toBeGreaterThanOrEqual(2000);
    expect(result.capped).toBe(true);
  });

  it("reads sitemap.xml for the pages it lists", async () => {
    const site = fakeSite(
      { "/": [] },
      {
        [`${SITE}/sitemap.xml`]: `<urlset><url><loc>${SITE}/hidden</loc></url><url><loc>https://other.example/</loc></url></urlset>`,
      },
    );
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 5, delayMs: 0 },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(result.sitemapUrls).toEqual([`${SITE}/hidden`]);
  });

  it("stops when asked", async () => {
    const controller = new AbortController();
    const site = fakeSite({ "/": ["/a", "/b"], "/a": [], "/b": [] });
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0 },
      site.deps,
      (p) => {
        if (p.visited === 1) controller.abort();
      },
      controller.signal,
    );
    expect(result.stopped).toBe(true);
    expect(site.sent.length).toBeLessThan(3);
  });

  it("records pages that didn't load, and doesn't follow links off the site after a redirect", async () => {
    const site = fakeSite({ "/": ["/broken", "/login-wall"] });
    site.deps.open = async (url) => {
      const path = new URL(url).pathname;
      if (path === "/broken") return "The page didn't load.";
      if (path === "/login-wall")
        return {
          url: "https://accounts.example.net/login",
          title: "Sign in",
          status: 200,
          links: [{ href: "https://accounts.example.net/help", text: "Help" }],
          clickables: [],
        };
      return {
        url,
        title: "Home",
        status: 200,
        links: [
          { href: "/broken", text: "" },
          { href: "/login-wall", text: "" },
        ],
        clickables: [],
      };
    };
    await crawl({ startUrl: `${SITE}/`, maxPages: 10, delayMs: 0 }, site.deps, () => {}, new AbortController().signal);
    expect(site.sent.find((p) => p.url.endsWith("/broken"))?.error).toBe("The page didn't load.");
    const wall = site.sent.find((p) => p.url.endsWith("/login-wall"));
    expect(wall?.finalUrl).toBe("https://accounts.example.net/login");
    expect(wall?.links).toEqual([]);
  });
});

describe("a site hosted by Pinmeld", () => {
  it("is mapped inside its own folder only", () => {
    const server = "https://pinmeld.example.com";
    expect(hostedScope(`${server}/sites/proto/about?x=1`, server)).toBe(`${server}/sites/proto/`);
    expect(hostedScope(`${server}/sites/proto/`, `${server}/`)).toBe(`${server}/sites/proto/`);
    expect(hostedScope(`${server}/sites/proto`, server)).toBeNull();
    expect(hostedScope(`${server}/orgs/1/docs`, server)).toBeNull();
    expect(hostedScope("https://elsewhere.example.org/sites/proto/", server)).toBeNull();
    expect(hostedScope(`${server}/sites/proto/`, null)).toBeNull();
  });
});

describe("signed out partway", () => {
  /** A signed-in area: /, /a … /e need the sign-in, which runs out after `lasts` pages; /login is the sign-in page. */
  function signedInSite(lasts: number) {
    let signedIn = true;
    let opens = 0;
    const site = fakeSite({ "/": ["/a", "/b", "/c", "/d", "/e"], "/a": [], "/b": [], "/c": [], "/d": [], "/e": [] });
    const open = site.deps.open;
    site.deps.open = async (url) => {
      opens++;
      if (opens > lasts) signedIn = false;
      if (!signedIn) {
        site.opened.push(url);
        return {
          url: `${SITE}/login?next=${encodeURIComponent(new URL(url).pathname)}`,
          title: "Sign in",
          status: 200,
          links: [],
          clickables: [],
          passwordField: true,
        } satisfies CollectedPage;
      }
      return open(url);
    };
    return {
      site,
      signIn: () => {
        signedIn = true;
        opens = 0;
      },
    };
  }

  it("notices, signs in again and opens the page again, without keeping the sign-in page", async () => {
    const { site, signIn } = signedInSite(3);
    let signIns = 0;
    site.deps.signIn = async () => {
      signIns++;
      signIn();
      return true;
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: {} },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(signIns).toBe(1);
    expect(result.signIns).toBe(1);
    expect(result.signedOut).toBeNull();
    expect(site.sent.map((p) => p.url).sort()).toEqual([
      `${SITE}/`,
      ...["a", "b", "c", "d", "e"].map((p) => `${SITE}/${p}`),
    ]);
    expect(site.sent.every((p) => p.finalUrl === null)).toBe(true);
  });

  it("goes straight to signing in when it lands on the map's own sign-in page", async () => {
    const { site, signIn } = signedInSite(2);
    site.deps.signIn = async () => {
      signIn();
      return true;
    };
    await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: { signInUrl: `${SITE}/login` } },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    // /b landed on sign-in and was opened again, with no other page opened to check first.
    expect(site.opened.filter((u) => u === `${SITE}/b`)).toHaveLength(2);
    expect(site.opened.filter((u) => u === `${SITE}/a`)).toHaveLength(1);
  });

  it("gives up after a few sign-ins that don't last, and without a way to sign in", async () => {
    const { site, signIn } = signedInSite(1);
    site.deps.signIn = async () => {
      signIn();
      return true;
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: { maxSignIns: 2 } },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(result.signIns).toBe(2);
    expect(result.signedOut).toMatch(/3 times/);
    expect(result.capped).toBe(false);

    const unaided = signedInSite(2).site;
    const ended = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: {} },
      unaided.deps,
      () => {},
      new AbortController().signal,
    );
    expect(ended.signedOut).toMatch(/can't sign in again/);
    expect(unaided.sent.map((p) => p.url)).toEqual([`${SITE}/`, `${SITE}/a`]);
  });

  it("keeps a public site's sign-in pages as pages when the page before still reads fine", async () => {
    const site = fakeSite({ "/": ["/account", "/about"], "/about": [] });
    const open = site.deps.open;
    site.deps.open = async (url) => {
      if (new URL(url).pathname !== "/account") return open(url);
      site.opened.push(url);
      return { url: `${SITE}/login`, title: "Sign in", status: 200, links: [], clickables: [], passwordField: true };
    };
    let asked = false;
    site.deps.signIn = async () => {
      asked = true;
      return true;
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: {} },
      site.deps,
      () => {},
      new AbortController().signal,
    );
    expect(asked).toBe(false);
    expect(result.signedOut).toBeNull();
    expect(site.sent.find((p) => p.url.endsWith("/account"))?.finalUrl).toBe(`${SITE}/login`);
  });

  it("ends as stopped when the person stops while it waits for them to sign in", async () => {
    const { site } = signedInSite(2);
    const controller = new AbortController();
    site.deps.signIn = async () => {
      controller.abort();
      return false;
    };
    const result = await crawl(
      { startUrl: `${SITE}/`, maxPages: 50, delayMs: 0, session: {} },
      site.deps,
      () => {},
      controller.signal,
    );
    expect(result.stopped).toBe(true);
    expect(result.signedOut).toBeNull();
  });

  it("tells sign-in pages by a password field, a sign-in address after a redirect, or leaving for another site", () => {
    const page = (url: string, passwordField = false): CollectedPage => ({
      url,
      title: "",
      status: 200,
      links: [],
      clickables: [],
      passwordField,
    });
    expect(looksLikeSignIn(page(`${SITE}/a`, true), `${SITE}/a`)).toBe(true);
    expect(looksLikeSignIn(page(`${SITE}/users/sign_in`), `${SITE}/a`)).toBe(true);
    expect(looksLikeSignIn(page("https://idp.example.net/oauth2/authorize?x=1"), `${SITE}/a`)).toBe(true);
    expect(looksLikeSignIn(page(`${SITE}/blog/login-tips`), `${SITE}/blog/login-tips`)).toBe(false);
    expect(looksLikeSignIn(page(`${SITE}/home`), `${SITE}/`)).toBe(false);
    expect(looksLikeSignIn(LEFT_SITE, `${SITE}/a`)).toBe(true);
    expect(looksLikeSignIn("The page didn't load.", `${SITE}/a`)).toBe(false);
  });
});
