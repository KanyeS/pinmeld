import { resolve } from "node:path";
import type { Page } from "playwright-core";
import { afterAll, beforeAll, beforeEach, describe, expect, onTestFailed, test } from "vitest";
import { App, call } from "./app";

/**
 * The few things Pinmeld has to get right with every part in place: the built viewer, the real server, its database and
 * live connection, and real browsers. Rules and edge cases belong in the faster unit and server tests.
 */

const SCREENS = resolve(import.meta.dirname, "../e2e-work/screens");

const app = new App();
let ada: Page;
let grace: Page;
let org: string;

const create = async (kind: "doc" | "kanban" | "board", title: string) =>
  `/orgs/${org}/docs/${
    (
      await call<{ id: string }>(ada, "POST", `/api/orgs/${org}/docs`, {
        kind,
        title,
        folder: "",
        ...(kind === "kanban" && { keyPrefix: "WK" }),
      })
    ).id
  }`;

const editor = (page: Page) => page.locator(".cm-content");
/** The text in the editor, without the others' names by their carets. */
const written = (page: Page) =>
  editor(page).evaluate((content) =>
    [...content.querySelectorAll(".cm-line")]
      .map((line) => {
        const copy = line.cloneNode(true) as Element;
        for (const caret of copy.querySelectorAll(".cm-ySelectionCaret")) caret.remove();
        return copy.textContent;
      })
      .join("\n"),
  );
const live = (page: Page) => page.getByText("Live · saved automatically").first().waitFor();

/** Opens a doc and starts editing it. */
async function edit(page: Page, path: string): Promise<void> {
  await page.goto(path);
  await live(page);
  await page.getByRole("button", { name: "Edit", exact: true }).click();
  await editor(page).waitFor();
}

beforeAll(async () => {
  await app.start();
  ada = await app.signIn("ada");
  await call(ada, "PUT", "/api/admin/setup", { state: "finished" });
  org = (
    await call<{ id: string }>(ada, "POST", "/api/orgs", { name: "Acme", defaultRole: "Editor", allowedDomains: [] })
  ).id;
  await call(ada, "POST", `/api/orgs/${org}/invitations`, { email: "grace@e2e.test", role: "Editor" });
  grace = await app.signIn("grace");
});
afterAll(() => app.stop());

beforeEach(() => {
  onTestFailed(async ({ task }) => {
    const name = task.name.replace(/\W+/g, "-");
    for (const [who, page] of Object.entries({ ada, grace }))
      await page?.screenshot({ path: `${SCREENS}/${name}-${who}.png` }).catch(() => undefined);
    console.error(app.log);
  });
});

describe("the viewer", () => {
  test("asks a visitor to sign in, then shows the page they came for", async () => {
    const path = await create("doc", "Roadmap");
    const visitor = await (await app.visitor()).newPage();
    await visitor.goto(path);
    await visitor.getByRole("link", { name: "Sign in with the test provider" }).waitFor();
    expect(await visitor.getByText("Roadmap").count()).toBe(0);
    await visitor.context().close();

    const page = await app.signIn("grace", path);
    expect(await page.getByRole("textbox", { name: "Title" }).inputValue()).toBe("Roadmap");
    await page.context().close();
  });

  test("keeps what's written in a doc, and shows it formatted", async () => {
    const path = await create("doc", "Notes");
    await edit(ada, path);
    await editor(ada).pressSequentially("## Decisions\nWe ship on **Friday**.");
    await live(ada);

    await grace.goto(path);
    await grace.getByRole("heading", { name: "Decisions" }).waitFor();
    expect(await grace.locator("strong", { hasText: "Friday" }).count()).toBe(1);
  });

  test("merges what two people write in a doc at once, also after one was offline", async () => {
    const path = await create("doc", "Minutes");
    await edit(ada, path);
    await editor(ada).pressSequentially("Start\nEnd");
    await edit(grace, path);
    await expect.poll(() => written(grace)).toContain("End");

    // Ada writes at the top and Grace at the bottom, at the same time.
    await ada.keyboard.press("ControlOrMeta+Home");
    await editor(grace).click();
    await grace.keyboard.press("ControlOrMeta+End");
    await Promise.all([
      ada.keyboard.type("Ada wrote this first line. "),
      grace.keyboard.type(" And Grace wrote this last one."),
    ]);
    const both = "Ada wrote this first line. Start\nEnd And Grace wrote this last one.";
    await expect.poll(() => written(ada)).toBe(both);
    await expect.poll(() => written(grace)).toBe(both);

    await grace.context().setOffline(true);
    await grace.keyboard.type(" Offline.");
    await ada.keyboard.type("Meanwhile. ");
    await grace.context().setOffline(false);
    const merged = "Ada wrote this first line. Meanwhile. Start\nEnd And Grace wrote this last one. Offline.";
    await expect.poll(() => written(ada), { timeout: 40_000 }).toBe(merged);
    await expect.poll(() => written(grace), { timeout: 40_000 }).toBe(merged);
  });

  test("moves a task to another column, for everyone looking", async () => {
    const path = await create("kanban", "Work");
    await Promise.all([ada.goto(path), grace.goto(path)]);
    const column = (page: Page, at: number) => page.locator("[data-drop-column]").nth(at);

    await ada.getByRole("button", { name: "Create", exact: true }).first().click();
    await ada.getByPlaceholder("What needs doing?").fill("Fix the login page");
    await ada.keyboard.press("Enter");
    const card = column(grace, 0).getByText("Fix the login page");
    await card.waitFor();

    const from = await card.boundingBox();
    const to = await column(grace, 1).boundingBox();
    if (!from || !to) throw new Error("The card or the column isn't on the screen.");
    await grace.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await grace.mouse.down();
    await grace.mouse.move(to.x + to.width / 2, to.y + 40, { steps: 12 });
    await grace.mouse.up();

    await column(grace, 1).getByText("Fix the login page").waitFor();
    await column(ada, 1).getByText("Fix the login page").waitFor();
    await ada.reload();
    await column(ada, 1).getByText("Fix the login page").waitFor();
  });

  test("draws a shape on a board, for everyone looking", async () => {
    const path = await create("board", "Ideas");
    await Promise.all([ada.goto(path), grace.goto(path)]);
    await ada.getByRole("button", { name: "Rectangle (R or 2)" }).click();
    const canvas = await ada.getByRole("application").boundingBox();
    if (!canvas) throw new Error("The board isn't on the screen.");
    const [x, y] = [canvas.x + canvas.width / 2, canvas.y + canvas.height / 2];
    await ada.mouse.move(x - 120, y - 60);
    await ada.mouse.down();
    await ada.mouse.move(x + 80, y + 60, { steps: 10 });
    await ada.mouse.up();

    await grace.locator(".board-shape").waitFor();
    await ada.reload();
    await ada.locator(".board-shape").waitFor();
    const drawn = await ada.locator(".board-shape").boundingBox();
    expect((drawn?.width ?? 0) / (drawn?.height ?? 1)).toBeCloseTo(200 / 120, 0);
  });

  test("shows a doc to anyone with its link, until the link is turned off", async () => {
    const path = await create("doc", "Press release");
    await edit(ada, path);
    await editor(ada).pressSequentially("Out on Monday.");
    await live(ada);
    const share = await call<{ id: string; url: string }>(ada, "POST", "/api/shares", {
      kind: "doc",
      docId: path.split("/").at(-1),
    });

    const visitor = await (await app.visitor()).newPage();
    await visitor.goto(share.url);
    await visitor.getByText("Out on Monday.").waitFor();
    // The link opens that doc only.
    await visitor.goto(path);
    await visitor.getByRole("link", { name: "Sign in with the test provider" }).waitFor();

    await call(ada, "DELETE", `/api/shares/${share.id}`);
    const refused = visitor.waitForResponse((r) => r.url().includes("/api/public/shares/"));
    await visitor.goto(share.url);
    expect((await refused).status()).toBe(404);
    expect(await visitor.getByText("Out on Monday.").count()).toBe(0);
    await visitor.context().close();
  });

  test("keeps another organisation's doc from someone who isn't in it", async () => {
    const other = await call<{ id: string }>(ada, "POST", "/api/orgs", {
      name: "Secret",
      defaultRole: "Viewer",
      allowedDomains: [],
    });
    const doc = await call<{ id: string }>(ada, "POST", `/api/orgs/${other.id}/docs`, {
      kind: "doc",
      title: "Merger",
      folder: "",
    });
    const path = `/orgs/${other.id}/docs/${doc.id}`;
    await ada.goto(path);
    expect(await ada.getByRole("textbox", { name: "Title" }).inputValue()).toBe("Merger");

    // At its own address, and as if it were in an organisation she's in.
    for (const address of [path, `/orgs/${org}/docs/${doc.id}`]) {
      await grace.goto(address);
      await grace.getByText("Not Found").waitFor();
      expect(await grace.getByText("Merger").count()).toBe(0);
    }
  });
});
