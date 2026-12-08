import { mkdir, rm } from "node:fs/promises";
import path from "node:path";
import type { BrowserContext, Page } from "playwright-core";
import { addMusic, assemble } from "./assemble.ts";
import { seedContent } from "./content.ts";
import { addCursor, click, dragTo, hover, placePointer, type } from "./cursor.ts";
import { connectMcp } from "./mcp.ts";
import { launchPersona, type Persona, SERVER } from "./persona.ts";
import { type Clip, Recorder } from "./recorder.ts";

/**
 * Records the Pinmeld showcase video, start to finish, against the local stack (showcase/stack.sh up):
 *   1. Maya pins a comment to the practice shop's colour swatches.
 *   2. Sam joins her on the page with live cursors (and, off camera, replies to her comment).
 *   3. Sam's reply under the bell in the web app, and the comment it's on.
 *   4-6. A doc with a diagram, a board and a kanban (seeded through MCP).
 *   7. The shop's site map (mapped off camera).
 * Then a card listing the integrations, and the end card.
 * Run: node showcase/record.ts [output.mp4], with SHOWCASE_MUSIC=<track.mp3> to lay music under it.
 */

const EXTENSION = "chrome-extension://ijoiodhgbgfnjaogjhnbfibnagjcbhjg";
/** The practice shop, under a name that reads well on screen: the browsers fetch it from the local site. */
const SHOP_HOST = "https://trailhead.test";
const SHOP = `${SHOP_HOST}/try/shop/`;
const PRODUCT = `${SHOP}product/trail-runner-2/`;
const LOCAL_SITE = "http://localhost:5181";
const APP_ADDRESS = "pinmeld.trailhead.test";

const WORK = path.resolve(import.meta.dirname, "../showcase-work/video");
const OUTPUT = path.resolve(process.argv[2] ?? path.join(WORK, "..", "pinmeld-showcase.mp4"));

/** Serves trailhead.test from the local site, and hides the practice shop's "nothing here is for sale" strip. */
async function stageShop(context: BrowserContext): Promise<void> {
  await context.route(`${SHOP_HOST}/**`, async (route) => {
    const url = new URL(route.request().url());
    const response = await fetch(LOCAL_SITE + url.pathname + url.search, {
      method: route.request().method(),
      headers: { accept: route.request().headers().accept ?? "*/*" },
      redirect: "manual",
    });
    const headers = Object.fromEntries(response.headers);
    if (headers.location) headers.location = headers.location.replace(LOCAL_SITE, SHOP_HOST);
    delete headers["content-encoding"];
    delete headers["content-length"];
    await route.fulfill({ status: response.status, headers, body: Buffer.from(await response.arrayBuffer()) });
  });
  await context.addInitScript(`
    if (location.host === "trailhead.test") {
      const hide = () => {
        if (document.getElementById("showcase-hide")) return;
        const style = document.createElement("style");
        style.id = "showcase-hide";
        style.textContent = ".practice-strip { display: none !important; }";
        document.documentElement.append(style);
      };
      if (document.documentElement) hide();
      else new MutationObserver((_, o) => { if (document.documentElement) { hide(); o.disconnect(); } }).observe(document, { childList: true });
    }`);
}

/** The browser tab id of a page, as the extension knows it. */
async function tabIdOf(persona: Persona, page: Page): Promise<number> {
  const url = page.url();
  const id = await persona.extension.evaluate(
    async (u) => (await chrome.tabs.query({})).find((t) => t.url === u)?.id ?? null,
    url,
  );
  if (id === null) throw new Error(`No tab for ${url}`);
  return id;
}

/** Pinmeld's on-page UI (its shadow roots are open in the showcase's copy of the extension). */
const pinmeld = (page: Page) => page.locator("pinmeld-live");

async function waitForLauncher(page: Page): Promise<void> {
  await page.waitForFunction(
    () => {
      const host = document.querySelector("pinmeld-live");
      const box = host?.getBoundingClientRect();
      return Boolean(box && box.width > 0);
    },
    undefined,
    { timeout: 20_000 },
  );
}

/** Pins a comment to an element, through the panel, as a person would. */
async function commentOn(page: Page, target: string, text: string, typeIt = true): Promise<void> {
  await click(page, page.getByRole("button", { name: "Element", exact: true }));
  await click(page, page.locator(target).first());
  await click(page, page.getByPlaceholder(/Add a comment/));
  if (typeIt) await type(page, text);
  else await page.keyboard.insertText(text);
  await page.waitForTimeout(400);
  await click(page, page.getByRole("button", { name: "Save", exact: true }));
}

async function seed(maya: Persona): Promise<{ orgId: string; projectId: string }> {
  const org = await maya.api<{ id: string }>("POST", "/api/orgs", { name: "Trailhead" });
  const project = await maya.api<{ id: string }>("POST", `/api/orgs/${org.id}/projects`, { name: "Trailhead website" });
  await maya.api("POST", `/api/orgs/${org.id}/invitations`, { email: "sam@pinmeld.test", role: "Editor" });
  return { orgId: org.id, projectId: project.id };
}

async function main(): Promise<void> {
  await rm(WORK, { recursive: true, force: true });
  await mkdir(WORK, { recursive: true });
  const headed = process.env.SHOWCASE_HEADED === "1";

  const maya = await launchPersona("Maya Chen", "maya@pinmeld.test", { headed });
  const { orgId, projectId } = await seed(maya);
  const sam = await launchPersona("Sam Ortiz", "sam@pinmeld.test", { headed });
  // Signing in added Sam to the organisation (the invitation); now give him the project too.
  const samId = (await sam.api<{ id: string }>("GET", "/api/me")).id;
  await maya.api("PUT", `/api/access/project/${projectId}/user/${samId}`, { role: "Editor" });
  const clips: Clip[] = [];
  try {
    for (const persona of [maya, sam]) {
      await addCursor(persona.context);
      await stageShop(persona.context);
      await persona.request("state");
    }

    // Off camera: Sam has already left a comment on the shop's home page, so Pinmeld's launcher shows on the shop.
    const samHome = await sam.context.newPage();
    await samHome.goto(SHOP);
    await sam.request("openLive", { tabId: await tabIdOf(sam, samHome), view: "comments" });
    await samHome.waitForTimeout(1200);
    await commentOn(samHome, "h1", "Can we make the headline bigger on phones?", false);
    await samHome.waitForTimeout(1000);
    await samHome.close();
    // The docs, board and kanban, written through MCP as an assistant would. After Sam's comment: Maya's browser
    // remembers which sites have comments for a few minutes, from the first page it opens (the MCP sign-in).
    const content = await seedContent(await connectMcp(maya), orgId, projectId, samId);

    // 1. Maya pins a comment to the colour swatches.
    const page = await maya.context.newPage();
    await page.goto(PRODUCT);
    await maya.request("state");
    await page.reload();
    await waitForLauncher(page);
    await placePointer(page, 760, 470);
    const one = new Recorder(page, WORK, "1-comment", "trailhead.test/try/shop/product/trail-runner-2");
    await one.start();
    await page.waitForTimeout(900);
    one.caption("Spot a problem? Pin a comment right on it");
    await click(page, pinmeld(page).getByRole("button").first());
    await page.waitForTimeout(900);
    await commentOn(page, ".swatch", "These colour swatches can't be reached with the keyboard.");
    one.caption("A screenshot and page details come with it");
    await page.waitForTimeout(3200);
    clips.push(await one.stop());

    // 2. Sam joins on the same page with live cursors.
    const samPage = await sam.context.newPage();
    await samPage.goto(PRODUCT);
    await placePointer(samPage, 300, 200);
    const two = new Recorder(page, WORK, "2-live", "trailhead.test/try/shop/product/trail-runner-2");
    await two.start();
    two.caption("Your team, live on the same page");
    await maya.request("setPresence", { tabId: await tabIdOf(maya, page), on: true });
    await sam.request("setPresence", { tabId: await tabIdOf(sam, samPage), on: true });
    await page.waitForTimeout(1200);
    // Sam's pointer, seen in Maya's tab.
    await hover(samPage, samPage.locator("h1"), { ms: 900 });
    await hover(samPage, samPage.locator(".swatch").nth(1), { ms: 1100 });
    await samPage.waitForTimeout(600);
    await hover(samPage, samPage.locator(".swatch").first(), { ms: 500 });
    await samPage.waitForTimeout(800);
    await hover(samPage, samPage.getByRole("button", { name: /add to basket/i }), { ms: 900 });
    await samPage.waitForTimeout(1500);
    clips.push(await two.stop());

    // Off camera: Sam replies to Maya's comment, which lands under her bell.
    await sam.request("openLive", { tabId: await tabIdOf(sam, samPage), view: "comments" });
    await samPage.waitForTimeout(1200);
    await samPage.getByText("These colour swatches", { exact: false }).first().click();
    await samPage.getByPlaceholder(/Reply/).first().click();
    await samPage.keyboard.insertText("Good catch, I'll make them real buttons.");
    await samPage.keyboard.press("Enter");
    await samPage.waitForTimeout(1500);
    await samPage.close();

    // 3. Sam's reply under the bell in the web app, and the comment it's on.
    const web = await maya.context.newPage();
    await web.goto(`${SERVER}/comments`);
    await web.waitForTimeout(2000);
    await placePointer(web, 1000, 400);
    const three = new Recorder(web, WORK, "3-web", APP_ADDRESS);
    await three.start();
    three.caption("Every comment and reply, in one place");
    await web.waitForTimeout(1500);
    await click(web, web.getByRole("button", { name: /notifications/i }).first());
    await web.waitForTimeout(1200);
    await click(web, web.getByText("Sam Ortiz").first());
    await web.waitForTimeout(1500);
    three.caption("With the screenshot, the page and the whole thread");
    await web.waitForTimeout(3500);
    clips.push(await three.stop());

    // 4. The doc, with its diagram drawn from the text.
    const docUrl = (id: string) => `${SERVER}/orgs/${orgId}/docs/${id}`;
    await web.goto(docUrl(content.docId));
    await web.waitForTimeout(1500);
    await placePointer(web, 1100, 300);
    const four = new Recorder(web, WORK, "4-doc", APP_ADDRESS);
    await four.start();
    four.caption("Docs for the team, next to the feedback");
    await web.waitForTimeout(1800);
    await web.mouse.wheel(0, 360);
    four.caption("Diagrams drawn from plain text");
    await web.waitForTimeout(4000);
    clips.push(await four.stop());

    // 5. The board that plans it out.
    await web.goto(docUrl(content.boardId));
    await web.waitForTimeout(2500);
    await placePointer(web, 1000, 250);
    const five = new Recorder(web, WORK, "5-board", APP_ADDRESS);
    await five.start();
    five.caption("Boards to plan it out");
    await web.waitForTimeout(1200);
    await hover(web, web.getByText("Goal: a checkout anyone").first(), { ms: 900 });
    await web.waitForTimeout(700);
    await hover(web, web.getByText("Launch: 14 January").first(), { ms: 1200 });
    await web.waitForTimeout(1800);
    clips.push(await five.stop());

    // 6. The kanban: a task moves along.
    await web.goto(docUrl(content.kanbanId));
    await web.waitForTimeout(2500);
    await placePointer(web, 1000, 250);
    const six = new Recorder(web, WORK, "6-kanban", APP_ADDRESS);
    await six.start();
    six.caption("Kanban boards for the work itself");
    await web.waitForTimeout(1200);
    await dragTo(
      web,
      web.getByText("Fix the broken sizing help link").first(),
      web.getByText("Make the colour swatches").first(),
    );
    await web.waitForTimeout(2500);
    clips.push(await six.stop());

    // 7. The shop's site map, mapped off camera, in the web app.
    const mapper = await maya.context.newPage();
    await mapper.goto(`${EXTENSION}/sitemap.html?url=${encodeURIComponent(SHOP)}`);
    await mapper.waitForTimeout(800);
    await mapper.getByLabel("Title").fill("Trailhead Outfitters");
    await mapper.getByRole("button", { name: "Start mapping" }).click();
    const openMap = mapper.getByRole("button", { name: "Open the map in Pinmeld" });
    await openMap.waitFor({ timeout: 300_000 });
    const [map] = await Promise.all([maya.context.waitForEvent("page"), openMap.click()]);
    await map.waitForLoadState("domcontentloaded");
    await map.waitForTimeout(3000);
    await placePointer(map, 900, 500);
    const seven = new Recorder(map, WORK, "7-map", APP_ADDRESS);
    await seven.start();
    seven.caption("Map the whole site: broken links and accessibility problems");
    await map.waitForTimeout(1500);
    await map.mouse.wheel(0, 300);
    await map.waitForTimeout(3500);
    clips.push(await seven.stop());
  } catch (error) {
    // Every open page as it was, to see where it went wrong.
    let n = 0;
    for (const persona of [maya, sam])
      for (const p of persona.context.pages())
        await p
          .screenshot({ path: path.join(WORK, `error-${persona.name.split(" ")[0]}-${n++}.png`) })
          .catch(() => undefined);
    throw error;
  } finally {
    await maya.close();
    await sam.close();
  }

  process.stdout.write(`Recorded ${clips.length} clips; assembling...\n`);
  const music = process.env.SHOWCASE_MUSIC;
  if (music) {
    const silent = path.join(WORK, "silent.mp4");
    await assemble(clips, WORK, silent);
    await addMusic(silent, path.resolve(music), OUTPUT);
  } else {
    await assemble(clips, WORK, OUTPUT);
  }
  process.stdout.write(`Done: ${OUTPUT}\n`);
}

await main();
