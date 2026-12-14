# The graph and search

**Home** in the top bar opens your organisation's graph: every doc, comment and tag you can see, and the links between
them. It shows at a glance what's connected, what's central, and what's on its own.

![Searching the graph](images/graph-search.webp)

*Searching for "kan": the results on the left, and the graph gliding to the chosen doc.*

## Reading the graph

- Each dot is a doc, board, kanban or site, in its own icon and colour. The more links a doc has, the bigger its dot.
- Smaller dots are page comments that link to docs (or that docs link to).
- Turn on **Tags** to add each `#tag` as a dot linked to its docs.
- Narrow the graph to docs with certain tags.
- Hover a dot to light up its neighbours and see their names. Click to open it.
- Scroll to zoom, drag to move around. Titles show once you zoom in, and never over another doc or title: docs spread out
  to leave room for theirs. **Always show titles** shows them at every zoom.
- **Node size** makes every dot bigger or smaller, and **Spacing** spreads the graph out or pulls it together. Both are
  remembered in your browser; double-click a slider to put it back.

## Searching

The search box at the top finds anything on the graph:

| Key | What it does |
|---|---|
| `/` or Ctrl/Cmd+K | Go to the search box |
| ↑ ↓ | Move through the results |
| Enter | Glide to the chosen dot and highlight it |
| Ctrl/Cmd+Enter | Open it |
| Esc | Clear the search |

Titles that start with what you typed come first, then words that start with it, then titles that contain it. Start
with `#` to search tags only. Docs whose text contains the words come last, with the words shown.

```mermaid
flowchart TD
  q[/What you typed/] --> hash{Starts with #?}
  hash -- yes --> tags[Tags only]
  hash -- no --> a[1. Titles starting with it]
  a --> b[2. Titles with a word starting with it]
  b --> c[3. Titles containing it]
  c --> d[4. Docs whose text contains it]
```

Elsewhere, **Ctrl/Cmd+K** opens the quick switcher (see [Docs](03-docs.md)).

Back to the [Pinmeld guide](00-pinmeld-guide.md).
