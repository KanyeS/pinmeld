# Commenting on web pages

Pinmeld puts comments right on the web page they're about. Everyone in the product who has the extension sees them in
place, on the element they were left on.

## Getting the extension

1. Install the Pinmeld extension for Chrome (120+) or Firefox (128+).
2. Open its popup, enter your server's address, and allow site access. Site access is how it reaches your server and
   shows comments on the pages you visit.
3. Sign in. Your server's sign-in provider (Google, or your company's) does the rest.

## Seeing comments

On a page that has comments you can see, a **Pinmeld** button appears in the bottom-right corner with the number of open
comments. Click it to open the panel, with marks on the page itself. The comments are listed under **Comments**, folded
away until you open it, so the panel doesn't open on a wall of them. Picking a mark on the page opens it too. The list
scrolls on its own, so the panel stays put.

- **Showing** picks which products' comments you see. It's remembered for each site. In its list, **On this page only**
  hides products with no comments here, and the search box finds a product by name.
- **Show resolved** lists resolved comments as well.
- A comment made at another window width says so (**Made at 390px wide**). Open it to see how wide yours is, and
  **Match their size** to resize your window to theirs, since the page may lay out differently.
- On a page with a Figma design, **Design** lets you lay the design over the page (see [Figma](18-figma.md)).

![The Pinmeld panel on the practice page](images/try-panel.webp)

*The practice page with the panel open: numbered marks on the shop card, and their comments beside it.*

Click a mark to find its comment. Click a comment to scroll to its mark.

## Adding comments

On any page, click the Pinmeld toolbar button and choose **Comment on this page**, then pick a tool:

| Tool | What it does |
|---|---|
| Select | Click a mark to find its comment, or a comment to find its mark |
| Pin | Pin a comment to a point on an element |
| Element | Outline a whole element |
| Text | Select text to highlight it |
| Box / Arrow | Drag to draw |
| Draw | Freehand ink, with pen pressure |

![Writing a comment](images/try-compose.webp)

*Pin picked, the price clicked, and a comment on its way, with an @mention being suggested.*

Write the comment, choose the product it belongs to, and save. A new comment starts in the product whose features match
the page's address, or else the one you used last. In the text you can:

- `@mention` people: they're notified;
- link docs with `[[`, and tag with `#tags`, so the comment shows up in [Docs](03-docs.md) and on [The graph and search](04-graph.md);
- click **Improve** to have Claude tidy a rough draft (see [Pinmeld and Claude](12-claude.md)).

Screenshots, page details and recordings can go with it: see [Screenshots, recordings and page details](02-captures.md).

## A comment's life

```mermaid
stateDiagram-v2
  [*] --> Open: Save
  Open --> Open: Reply, edit
  Open --> Resolved: Resolve (closes linked issues)
  Resolved --> Open: Reopen (or the issue is reopened)
  Open --> [*]: Delete
  Resolved --> [*]: Delete
```

## Which address a comment belongs to

When an address has a query string or a `#hash`, you choose where the comment belongs: every version of the page
(`example.com/watch`) or only that exact address (`example.com/watch?v=abc`). Only the parts you pick are stored, so
tracking parameters and tokens stay out.

## How comments stay attached

- Each mark is attached to its element through several independent anchors: CSS selectors (shadow DOM aware), XPath, the
  text, and where it originally was. Shapes are stored relative to the element, so they follow layout changes.
```mermaid
flowchart LR
  load([Page loads]) --> css{CSS selector finds it?}
  css -- yes --> show[Draw the mark on the element]
  css -- no --> xpath{XPath?}
  xpath -- yes --> show
  xpath -- no --> text{Its text?}
  text -- yes --> show
  text -- no --> moved[Draw it where it was, flagged as moved]
```

- If the element can't be found, the mark is shown where it was and flagged as **moved** in the list.
- Marks follow single-page-app navigation and DOM changes.

## Threads

- **Reply** to discuss. Replies notify the people in the thread.
- **Resolve** when it's done, and **Reopen** if it isn't. Resolving can close linked issues (see [Issue trackers](10-trackers.md)).
- Authors and product Admins can **edit** and **delete**. Every change is kept with who made it and when, under
  **History**.
- If someone changes a comment while you're editing it, your save is refused rather than overwriting theirs. Your text is
  kept so you can merge it.

![A comment opened in the panel](images/try-thread.webp)

*Click a comment to open its thread. Its mark on the page is picked out.*

Every comment also has its own page in the web app (open it from the comment's menu). That page shows the thread, the
captures, its issues and the docs that link to it.

## Activity and notifications

The panel's **Activity** tab lists who commented, edited, resolved, reopened or deleted, on which page. You can filter it
to **This site** or **Everywhere**. The **Notifications** tab has your mentions, replies and resolved comments. See
[Notifications and integrations](11-notifications.md).

## Who can do what

| Role in the product | Can |
|---|---|
| Viewer | See comments, but has no tools |
| Commenter, Editor | Add comments, reply, resolve; edit and delete their own |
| Admin, Owner | All of that, and edit or delete anyone's |

Roles are explained in [Organisations, products and access](13-access.md).

## Privacy

- The extension keeps a list of the sites (domains only) that have comments you can see. It only sends a page's full
  address to the server on those sites, or when you choose **Comment on this page**.
- The panel and marks live in closed shadow roots, so the page's own scripts can't read or restyle them.
- The page never sees your sign-in: the extension's background worker makes every request, checked against the page's
  real origin.

Back to the [Pinmeld guide](00-pinmeld-guide.md).
