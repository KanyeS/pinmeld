import type { FinishSiteMapRunRequest, SiteMapRouteRule, SiteMapSummaryResponse } from "@pinmeld/api";
import { followColorScheme } from "@pinmeld/overlay";
import { type CrawlProgress, crawl, hostedScope } from "@pinmeld/sitemap";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Input } from "@pinmeld/ui/components/input";
import { Label } from "@pinmeld/ui/components/label";
import { NativeSelect, NativeSelectOptGroup, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { StrictMode, useEffect, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { followAccent } from "@/lib/accent";
import { type SiteMapSpace, send } from "@/lib/messages";
import { asDataUrl, canTakeScreenshots } from "@/lib/sitemap/shot";
import { CrawlTab, TabClosedError } from "@/lib/sitemap/tab";
import { followStoredTheme } from "@/lib/theme";
import { ErrorText, Hint } from "@/popup/parts";
import "../improve/improve.css";

const PAGE_LIMITS = [50, 200, 500] as const;
/** "Until it's done": every page left to open, up to the most a run holds (the server's SiteMapRun.MaxPagesLimit). */
const UNTIL_DONE = 2000;

type Target = { kind: "map"; map: SiteMapSummaryResponse } | { kind: "new"; space: SiteMapSpace };

type Phase =
  | { name: "setup" }
  | { name: "running"; progress: CrawlProgress; signIn?: boolean }
  | { name: "finished"; summary: string; mapUrl: string };

/** The start address the popup passed, if it's a web page. */
function startFromQuery(): string {
  const url = new URLSearchParams(location.search).get("url") ?? "";
  return /^https?:\/\//i.test(url) ? url : "";
}

/** What a link from Pinmeld (a hosted site's "Map this site") fills in: the new map's title and its space. */
const linked = (() => {
  const query = new URLSearchParams(location.search);
  return {
    title: query.get("title") ?? "",
    orgId: query.get("org"),
    projectId: query.get("project"),
    scope: query.get("scope"),
    /** A map to run again (the app's Run again), with what's needed to show it before it's found by its site. */
    map: query.get("map"),
    mapTitle: query.get("mapTitle") ?? "",
  };
})();

function originOf(url: string): string | null {
  try {
    const parsed = new URL(url);
    return parsed.protocol === "http:" || parsed.protocol === "https:" ? parsed.origin : null;
  } catch {
    return null;
  }
}

const errorText = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** The site map to add the run to: the one chosen, or a new one made in the chosen space. */
async function mapFor(target: Target, title: string): Promise<{ docId: string; orgId: string }> {
  if (target.kind === "map") return { docId: target.map.docId, orgId: target.map.organizationId };
  const { orgId, projectId } = target.space;
  return { docId: await send({ type: "siteMap.create", orgId, projectId, title }), orgId };
}

type Finish = FinishSiteMapRunRequest & { status: "done" | "stopped" | "failed" };

/** Crawls the site in a window of its own, sending pages as it goes; how it ended, to finish the run with. */
async function runCrawl(
  docId: string,
  runId: string,
  startUrl: string,
  maxPages: number,
  scope: string | null,
  rules: SiteMapRouteRule[],
  screenshots: boolean,
  hide: string[],
  dismiss: string[],
  signal: AbortSignal,
  onProgress: (progress: CrawlProgress) => void,
  /** The site signed the crawl out: the person signs in again in the crawl's window; true to go on, false to stop. */
  onSignedOut: () => Promise<boolean>,
): Promise<{ finish: Finish; visited: number }> {
  const tab = await CrawlTab.open();
  tab.screenshots = screenshots;
  tab.hide = hide;
  tab.dismiss = dismiss;
  let last: CrawlProgress | null = null;
  const finish: Finish = { status: "done", capped: false, note: null, sitemapUrls: [], groups: [] };
  try {
    const result = await crawl(
      // Signed in as the person: a long crawl can outlast their sign-in to the site, and they're asked to sign in again.
      { startUrl, maxPages, rules, ...(scope ? { scope } : {}), session: { maxSignIns: 10 } },
      {
        open: (url) => tab.visit(url),
        fetchText: async (url) => {
          const response = await fetch(url, { credentials: "include", redirect: "follow" });
          return response.ok ? response.text() : null;
        },
        send: async (pages, groups) => {
          finish.groups = groups;
          await send({ type: "siteMap.pages", docId, runId, pages, groups });
        },
        sendShot: async (url, shot) => {
          const image = await asDataUrl(shot.image);
          await send({ type: "siteMap.screenshot", docId, runId, url, width: shot.width, height: shot.height, image });
        },
        wait: (ms) => new Promise((r) => setTimeout(r, ms)),
        now: () => Date.now(),
        signIn: async () => {
          await tab.bringForward();
          return onSignedOut();
        },
      },
      (progress) => {
        last = progress;
        onProgress(progress);
      },
      signal,
    );
    finish.capped = result.capped;
    finish.sitemapUrls = result.sitemapUrls;
    finish.groups = result.groups;
    if (result.stopped) finish.status = "stopped";
    if (result.signedOut) {
      // The pages so far are fine: it ends as stopped, saying why.
      finish.status = "stopped";
      finish.note = result.signedOut;
    } else if (result.signIns > 0) {
      finish.note = `The site signed you out partway; you signed in again ${result.signIns === 1 ? "once" : `${result.signIns} times`}.`;
    }
  } catch (e) {
    finish.status = e instanceof TabClosedError ? "stopped" : "failed";
    finish.note = errorText(e);
  } finally {
    await tab.close();
  }
  const progress = last as CrawlProgress | null;
  if (!finish.note && progress && progress.skippedByRobots > 0) {
    finish.note = `${progress.skippedByRobots} addresses skipped because the site's robots.txt asks crawlers not to visit them.`;
  }
  return { finish, visited: progress?.visited ?? 0 };
}

/**
 * How far along the crawl is: of its limit, or, when the limit is far off, of the pages opened and still to open (which
 * grows as pages are found, so the bar can step back).
 */
function progressShare(progress: CrawlProgress, maxPages: number): number {
  const total = Math.min(maxPages, progress.visited + progress.queued);
  return total === 0 ? 0 : Math.min(1, progress.visited / total);
}

function summaryOf(finish: Finish, pages: number, maxPages: number): string {
  if (finish.status === "done")
    return `Mapped ${pages} pages${finish.capped ? `, stopping at the limit of ${maxPages.toLocaleString()}` : ""}.`;
  if (finish.status === "stopped") return `Stopped after ${pages} pages.${finish.note ? ` ${finish.note}` : ""}`;
  return `The crawl failed after ${pages} pages: ${finish.note ?? "something went wrong"}`;
}

/**
 * Mapping a site: the popup's "Map this site" opens this page. It follows the site's links in a window of its own, in the
 * person's own browser, and sends what it finds to a site map in Pinmeld (a new one, or one made before for the site).
 */
function SiteMapper() {
  const [serverUrl, setServerUrl] = useState<string | null>(null);
  const [signedIn, setSignedIn] = useState<boolean | null>(null);
  const [startUrl, setStartUrl] = useState(startFromQuery);
  const [maps, setMaps] = useState<SiteMapSummaryResponse[]>([]);
  // Until the maps of this site are looked up, nothing is chosen: a new map shouldn't win the race against an old one.
  const [mapsFound, setMapsFound] = useState(false);
  const [spaces, setSpaces] = useState<SiteMapSpace[] | null>(null);
  const [choice, setChoice] = useState("");
  const [title, setTitle] = useState("");
  const [maxPages, setMaxPages] = useState<number>(200);
  /** Whether the run takes screenshots: the chosen map's setting until it's changed here (which saves it to the map). */
  const [screenshots, setScreenshots] = useState(false);
  const [phase, setPhase] = useState<Phase>({ name: "setup" });
  const [error, setError] = useState("");
  const abort = useRef<AbortController | null>(null);
  /** Waiting for the person to sign in to the site again: called with true to go on, false to stop. */
  const signedInAgain = useRef<((goOn: boolean) => void) | null>(null);
  const origin = originOf(startUrl);
  // Pinmeld's link says which folder the hosted site is in; it can only narrow the crawl, never widen it.
  const scope =
    linked.scope && /^https?:\/\/[^/]+\/.*\/$/.test(linked.scope) && startUrl.startsWith(linked.scope)
      ? linked.scope
      : hostedScope(startUrl, serverUrl);

  useEffect(() => {
    void send({ type: "state" })
      .then((state) => {
        setServerUrl(state.serverUrl);
        setSignedIn(state.signedIn);
        return state.signedIn ? send({ type: "siteMap.spaces" }).then(setSpaces) : undefined;
      })
      .catch((e: unknown) => setError(e instanceof Error ? e.message : String(e)));
  }, []);

  // Maps made before for this site: running one again keeps its history.
  useEffect(() => {
    if (!origin || !signedIn) return;
    setTitle((t) => t || linked.title || new URL(origin).host);
    void send({ type: "siteMap.find", origin })
      .then((all) => {
        // On Pinmeld's own host, only maps of this hosted site.
        const found = scope ? all.filter((m) => m.startUrl.startsWith(scope)) : all;
        // The map the app asked to run again comes first, even if it was never run (and so isn't found by its site).
        if (linked.map && linked.orgId && !found.some((m) => m.docId === linked.map)) {
          found.unshift({
            docId: linked.map,
            organizationId: linked.orgId,
            organizationName: "",
            projectId: linked.projectId || null,
            title: linked.mapTitle || "This map",
            startUrl: "",
            lastRunAt: null,
          });
        }
        setMaps(found);
        const preferred = found.find((m) => m.docId === linked.map) ?? found[0];
        setChoice((c) => c || (preferred ? `map:${preferred.docId}` : ""));
      })
      .catch(() => setMaps([]))
      .finally(() => setMapsFound(true));
  }, [origin, scope, signedIn]);

  // A new map goes in the space the link from Pinmeld named, else the first.
  useEffect(() => {
    if (choice || !spaces?.[0] || !mapsFound) return;
    const named = spaces.findIndex(
      (s) => s.orgId === linked.orgId && (s.projectId ?? null) === (linked.projectId || null),
    );
    setChoice(`new:${Math.max(0, named)}`);
  }, [choice, spaces, mapsFound]);

  // Leaving while it runs stops it.
  useEffect(() => {
    if (phase.name !== "running") return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [phase.name]);

  // A map run again starts from its own setting; a new map from off.
  useEffect(() => {
    setScreenshots(maps.find((m) => `map:${m.docId}` === choice)?.takeScreenshots ?? false);
  }, [choice, maps]);

  const target = (): Target | null => {
    if (!choice) return null; // not decided yet: the maps to run again are still being looked up
    if (choice.startsWith("map:")) {
      const map = maps.find((m) => `map:${m.docId}` === choice);
      return map ? { kind: "map", map } : null;
    }
    const space = spaces?.[Number(choice.slice(4))];
    return space ? { kind: "new", space } : null;
  };

  const start = async () => {
    setError("");
    if (!origin) {
      setError("Give the address of a web page (starting with https://).");
      return;
    }
    // The permission request has to come first, inside the click. Screenshots ask for access to all sites, which
    // browsers require for them; without it, the map is still made, without them.
    const chosen = target();
    const granted = await chrome.permissions.request({ origins: screenshots ? ["<all_urls>"] : [`${origin}/*`] });
    if (!granted && !(await chrome.permissions.contains({ origins: [`${origin}/*`] }))) {
      setError("Pinmeld needs access to the site to read its pages.");
      return;
    }
    if (!chosen) {
      setError("Choose where to keep the map.");
      return;
    }

    let map: { docId: string; orgId: string };
    let runId: string;
    let rules: SiteMapRouteRule[];
    let shots = false;
    let hide: string[] = [];
    let dismiss: string[] = [];
    try {
      map = await mapFor(chosen, title.trim() || new URL(origin).host);
      const saved = chosen.kind === "map" && (chosen.map.takeScreenshots ?? false);
      const started = await send({
        type: "siteMap.start",
        docId: map.docId,
        startUrl,
        maxPages,
        ...(screenshots !== saved && { screenshots }),
      });
      runId = started.run.id;
      rules = started.rules;
      shots = started.run.screenshots ?? false;
      hide = started.hide;
      dismiss = started.dismiss ?? [];
    } catch (e) {
      setError(errorText(e));
      return;
    }

    const controller = new AbortController();
    abort.current = controller;
    // Stopping while it waits for a sign-in ends the wait.
    controller.signal.addEventListener("abort", () => signedInAgain.current?.(false), { once: true });
    setPhase({ name: "running", progress: { visited: 0, queued: 0, current: null, problems: 0, skippedByRobots: 0 } });
    const allowed = shots && (await canTakeScreenshots());
    const outcome = await runCrawl(
      map.docId,
      runId,
      startUrl,
      maxPages,
      scope,
      rules,
      allowed,
      hide,
      dismiss,
      controller.signal,
      (progress) => setPhase({ name: "running", progress }),
      () =>
        new Promise<boolean>((resolve) => {
          setPhase((p) => (p.name === "running" ? { ...p, signIn: true } : p));
          signedInAgain.current = (goOn) => {
            signedInAgain.current = null;
            setPhase((p) => (p.name === "running" ? { ...p, signIn: false } : p));
            resolve(goOn);
          };
        }),
    );
    if (shots && !allowed && !outcome.finish.note) {
      outcome.finish.note =
        "No screenshots were taken: browsers allow them only with access to all sites. Allow it from the Pinmeld toolbar button.";
    }
    let pages = outcome.visited;
    try {
      const finished = await send({ type: "siteMap.finish", docId: map.docId, runId, finish: outcome.finish });
      pages = finished.pageCount;
    } catch (e) {
      setError(errorText(e));
    }
    setPhase({
      name: "finished",
      summary: summaryOf(outcome.finish, pages, maxPages),
      // Run again: straight to what changed since the run before.
      mapUrl: new URL(
        `/orgs/${map.orgId}/docs/${map.docId}${chosen.kind === "map" ? "?tab=changes" : ""}`,
        serverUrl ?? location.href,
      ).href,
    });
  };

  return (
    <main className="mx-auto flex max-w-xl flex-col gap-4 p-8 text-sm">
      <h1 className="font-heading text-xl font-bold tracking-tight">Map this site</h1>
      <p className="text-muted-foreground">
        Pinmeld follows the site's links, the way a visitor clicking around would, and draws a map of the pages it
        reaches. It shows broken links, pages nothing links to, pages buried deep, and things keyboard users can't
        reach.
      </p>
      <ErrorText>{error}</ErrorText>

      {signedIn === null && !error && (
        <p className="flex items-center gap-2 text-muted-foreground">
          <Spinner /> Loading…
        </p>
      )}
      {signedIn === false && <p>Sign in to Pinmeld from the toolbar button first, then open this again.</p>}

      {signedIn && phase.name === "setup" && (
        <>
          <div className="flex flex-col gap-1.5">
            <Label htmlFor="start">Start page</Label>
            <Input
              id="start"
              value={startUrl}
              placeholder="https://example.com/"
              onChange={(e) => setStartUrl(e.target.value)}
            />
            <Hint>
              {scope
                ? `Only pages in ${scope} are visited: the site hosted in Pinmeld, not the rest of Pinmeld.`
                : `Only pages on ${origin ? new URL(origin).host : "this site"} are visited.`}
            </Hint>
          </div>

          <div className="flex flex-col gap-1.5">
            <Label htmlFor="target">Keep the map in</Label>
            {spaces === null ? (
              <p className="flex items-center gap-2 text-muted-foreground">
                <Spinner /> Loading your spaces…
              </p>
            ) : (
              <NativeSelect id="target" value={choice} onChange={(e) => setChoice(e.target.value)}>
                {maps.length > 0 && (
                  <NativeSelectOptGroup label="Run an existing map again">
                    {maps.map((m) => (
                      <NativeSelectOption key={m.docId} value={`map:${m.docId}`}>
                        {m.title}
                        {m.organizationName ? ` (${m.organizationName})` : ""}
                      </NativeSelectOption>
                    ))}
                  </NativeSelectOptGroup>
                )}
                <NativeSelectOptGroup label="A new map in">
                  {spaces.map((s, i) => (
                    <NativeSelectOption key={`${s.orgId}:${s.projectId ?? ""}`} value={`new:${i}`}>
                      {s.orgName} › {s.name}
                    </NativeSelectOption>
                  ))}
                </NativeSelectOptGroup>
              </NativeSelect>
            )}
          </div>

          {choice.startsWith("new:") && (
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="title">Title</Label>
              <Input id="title" value={title} onChange={(e) => setTitle(e.target.value)} />
            </div>
          )}

          <div className="flex flex-col gap-1.5">
            <Label htmlFor="limit">How many pages</Label>
            <NativeSelect id="limit" value={String(maxPages)} onChange={(e) => setMaxPages(Number(e.target.value))}>
              {PAGE_LIMITS.map((n) => (
                <NativeSelectOption key={n} value={String(n)}>
                  At most {n}
                </NativeSelectOption>
              ))}
              <NativeSelectOption value={String(UNTIL_DONE)}>
                Until it's done (up to {UNTIL_DONE.toLocaleString()})
              </NativeSelectOption>
            </NativeSelect>
            {maxPages === UNTIL_DONE && (
              <Hint>
                It keeps going until no pages are left to open. A big site can take hours: at a few seconds a page,
                2,000 pages is around two hours. You can stop it at any time and keep what it found.
              </Hint>
            )}
          </div>

          <div className="flex flex-col gap-1.5">
            <Label className="flex items-center gap-2 font-normal">
              <Checkbox checked={screenshots} onCheckedChange={(on) => setScreenshots(on === true)} />
              Take a full-page screenshot of each page
            </Label>
            {screenshots && (
              <Hint>
                Your browser asks for access to all sites: it allows screenshots only with that. Kept for this
                map&apos;s latest run only, and its later runs take them too until it&apos;s turned off (here or on the
                map).
              </Hint>
            )}
          </div>

          <Hint>
            Pages open one at a time in a window of their own, about one a second, signed in as you. Pinmeld only
            follows links: it never sends forms or clicks buttons (but the pop-up buttons the map names), skips links
            like "Sign out" and "Delete", and keeps to what the site's robots.txt allows. If the site signs you out
            partway, it pauses for you to sign in again. Keep this tab and that window open until it's done, and don't
            minimise the window: pages that aren't on screen often don't draw their content.
          </Hint>
          {/* Not until it's chosen where the map goes: before the existing maps are found, it would make a new one. */}
          <Button size="lg" disabled={!origin || spaces === null || !choice} onClick={() => void start()}>
            Start mapping
          </Button>
        </>
      )}

      {phase.name === "running" && phase.signIn && (
        <>
          <p className="font-medium">The site signed you out</p>
          <p>
            Pages started sending the crawl to a sign-in page, so it has paused. Sign in to the site again in the
            crawl's window (it's been brought forward), then go on: the page it was on is opened again, and nothing is
            kept as a sign-in page.
          </p>
          <div className="flex gap-2">
            <Button size="lg" onClick={() => signedInAgain.current?.(true)}>
              I've signed in, go on
            </Button>
            <Button variant="outline" onClick={() => abort.current?.abort()}>
              Stop
            </Button>
          </div>
        </>
      )}

      {phase.name === "running" && !phase.signIn && (
        <>
          <p className="flex items-center gap-2 font-medium">
            <Spinner /> Mapping… {phase.progress.visited}{" "}
            {maxPages === UNTIL_DONE ? "pages" : `of at most ${maxPages} pages`}
          </p>
          <div className="h-2 overflow-hidden rounded-full bg-muted">
            <div
              className="h-full bg-primary transition-[width]"
              style={{ width: `${progressShare(phase.progress, maxPages) * 100}%` }}
            />
          </div>
          {phase.progress.current && <p className="truncate text-muted-foreground">{phase.progress.current}</p>}
          <Hint>
            {phase.progress.queued} more found so far
            {phase.progress.problems > 0 ? ` · ${phase.progress.problems} with problems` : ""}
            {phase.progress.skippedByRobots > 0 ? ` · ${phase.progress.skippedByRobots} skipped for robots.txt` : ""}
          </Hint>
          <Button variant="outline" onClick={() => abort.current?.abort()}>
            Stop
          </Button>
        </>
      )}

      {phase.name === "finished" && (
        <>
          <p className="font-medium">{phase.summary}</p>
          <Button size="lg" onClick={() => void chrome.tabs.create({ url: phase.mapUrl })}>
            {phase.mapUrl.includes("tab=changes") ? "See what changed in Pinmeld" : "Open the map in Pinmeld"}
          </Button>
        </>
      )}
    </main>
  );
}

// Light, dark or the system's, as chosen in the popup's settings.
followStoredTheme();
followColorScheme(document.documentElement);

const root = document.getElementById("root");
// Other sites can open this page (Pinmeld's hosted sites link to it), but not frame it: nobody gets tricked into
// clicking Start mapping on a page they can't see.
if (root && window.top !== window) {
  root.textContent = "Open this page in its own tab to map a site.";
} else if (root) {
  followAccent();
  createRoot(root).render(
    <StrictMode>
      <SiteMapper />
    </StrictMode>,
  );
}
