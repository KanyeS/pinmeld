# Figma

Link a product's Figma files to Pinmeld, and its designs show up where the work happens: in docs, on boards, and over
the live page in the extension, so the build can be checked against the design. A Figma prototype can also become a
[hosted site](08-sites.md) to comment on, with its comments kept in step with Figma.

The demo has no Figma account connected, so this doc describes it rather than letting you try it.

## Setting it up

1. An instance administrator registers Pinmeld's Figma app, under **Admin → Tracker apps → Figma**.
2. An organisation Admin chooses the Figma account that renders frames, in the organisation's **Figma** settings. Figma
   gives View and Collab seats only a few file reads a month, so this should be an account with a Full or Dev seat.
3. People connect their own Figma accounts under **Settings → Connected accounts**, so what they post to Figma shows as
   them.

Then a product Admin pastes a Figma file's address into the product's **Figma** settings and clicks **Choose frames**.
Each frame can name the page addresses it's a design for (with `*` for anything), or the file can belong to one of the
product's features, making it the design for that feature's pages.

Pinmeld renders each frame once and keeps the picture until the file changes, so looking at a frame never waits on
Figma. Anyone who can see the product sees its frames.

## In docs and on boards

Paste a frame's address (Figma's **Copy link to selection**) into a doc, and it becomes `![[figma:<file>/<frame>]]`,
which shows the frame. Without the `!`, `[[figma:…]]` is a plain link to it. Pasted onto a [board](06-boards.md), the
address makes a card that shows the frame. People who can't see a product with that frame, and guests on a share link,
get the link to Figma instead.

## Comparing a page with its design

On a page that has a design, the extension's panel shows **Design** under the comment tools. **Compare** draws the frame
over the page:

| Mode | What it shows |
|---|---|
| Overlay | The design over the page, see-through |
| Difference | What matches goes dark; what differs shows |
| Swipe | The design left of a line, the page right of it |
| Side by side | The design beside the page, scrolled with it |

**Fit width** scales the frame to the page. The arrow keys nudge it a pixel at a time (10 with Shift). A comment made
while the design is showing remembers the frame and the point in it, and shows **vs. design**, which opens the frame in
Figma.

## Sites from Figma prototypes

On a hosted site, **Or build it from a Figma prototype** takes a Figma file's address and builds the site from it: a
page for each frame, with the prototype's click actions as real links. **Build again** makes a new version from the file
as it is now, and comments stay on their pages.

**Keep comments in step with Figma** then brings the file's comments onto the site, marked *via Figma*, and sends the
site's comments and replies to Figma. Resolving on either side resolves on the other.

```mermaid
flowchart LR
  figma[(Figma file)] -->|frames| docs[Docs and boards]
  figma -->|design for a page| ext[Extension: Compare]
  figma -->|prototype| site[Hosted site]
  site <-->|comments, both ways| figma
```

Assistants can use it too, through MCP: find a page's design and see the frame, to compare a build with it (see
[Pinmeld and Claude](12-claude.md)). Turn Figma off under **Admin → Features** (see [Administering a server](15-admin.md)).
The full setup is in [integrations.md](https://github.com/KanyeS/pinmeld/blob/main/docs/integrations.md#figma) on GitHub.

Back to the [Pinmeld guide](00-pinmeld-guide.md).
