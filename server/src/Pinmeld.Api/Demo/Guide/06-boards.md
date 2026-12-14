# Boards

A board is a canvas for laying things out: doc cards, notes, pictures, links, tasks and whole kanbans, joined by arrows.
[Demo map](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de35) is one. It's live like a doc: everyone with it open sees changes as they're made.

![The Demo map board](images/board.webp)

*The demo's board: columns of doc cards, notes, a link to the practice page, and arrows.*

## What goes on a board

- **Doc cards**: a doc's title and opening lines. Open the doc from the card.
- **Notes**: sticky notes in colours, with Markdown.
- **Pictures** and **links** to web pages.
- **Columns**, to group cards.
- **Task cards** and **kanbans**: a whole kanban inside a card, live, with tasks to drag between its columns.
- **Charts**: live charts from a data source, with one time range for the whole board (see [Data sources and charts](17-data-sources.md)).
  Database tables can go on as cards too, with their columns.
- **Figma frames**: paste a frame's address (see [Figma](18-figma.md)).
- **Arrows**: draw your own between cards. Arrows for `[[links]]` between docs on the board are drawn for you. Select an
  arrow and click ✨ by its label to animate it: once for moving dashes, again for slow ones, again to stop.

## Drawing

The toolbar's drawing tools draw straight on the board, in a hand-drawn style or a clean one:

| Tool | Key |
|---|---|
| Select | V or 1 |
| Move the board | H |
| Rectangle, diamond, ellipse | R, D, O (or 2, 3, 4) |
| Arrow: from card to card to tie them | A or 5 |
| Line | L or 6 |
| Draw (a pen) | P or 7 |
| Text | T or 8 |
| Eraser | E or 0 |
| Laser pointer, to point things out to others | K |

After a shape, the board goes back to Select (the pen, eraser and laser stay picked); Q keeps any tool picked. The
arrow keys nudge what's selected. The style panel sets the stroke and fill colours,
stroke width and style, sloppiness, edges, arrowheads, font and opacity.

Anything on a board, cards and drawings alike, can be arranged from the style panel or with keys: **group** (Ctrl G),
**ungroup** (Ctrl Shift G), **duplicate** (Ctrl D), **lock** (Ctrl Shift L), bring forward or send back (Ctrl ] and Ctrl [,
with Shift for all the way), align, and space out evenly. Ctrl ' snaps to a grid. Each is one step to undo.

Drawings copy and paste to and from [Excalidraw](https://excalidraw.com), and `.excalidraw` files import as boards and
export from them.

## Boards in docs

Write `![[Board title]]` on a line of its own in a doc to show a picture of the board there: the same picture as its
SVG export, as the board is when the doc is opened, with its animated arrows moving. Like a diagram, it plays step by
step in the doc while it's on screen, and has a diagram's buttons: pause, open it full screen to pan, zoom and step
through it, copy it as SVG or as an outline, or download it as a PNG or an animated GIF. The link under it opens the
board.

Step by step, a board shows a column (with its cards) or a card at a time, top to bottom and left to right, except
that a card an arrow points to waits for the card the arrow starts from. **Export → Animation** makes the same GIF from
the board itself.

## Diagrams to boards

A Mermaid flowchart in a doc can be turned into a board: each box becomes a note (decisions yellow, starts and ends
green, stores purple) and each line an arrow.

For example, this flowchart becomes a board of five notes and four arrows:

```mermaid
flowchart LR
  start([Bug reported]) --> triage{Can we reproduce it?}
  triage -- yes --> fix[Fix it]
  triage -- no --> ask[Ask for a recording]
  fix --> done([Ship it])
```

## History, export and import

- **History** shows earlier versions of the board.
- **Export** gives a picture of the whole board (SVG, PNG, an animated GIF or PDF), drawn from its data, so it's everything and not just
  what's on screen. You can also export an outline in Markdown, a web page, JSON with everything, or an Excalidraw file.
- **Import** a JSON export to bring a board back, in this organisation or another. Doc and task cards reconnect to the
  same docs and tasks where they exist. An `.excalidraw` file imports as a board of drawings, and a Grafana dashboard as
  a board of live charts.

Turn boards off under **Admin → Features** (see [Administering a server](15-admin.md)).

Back to the [Pinmeld guide](00-pinmeld-guide.md).
