# Everything a doc can do

Docs are markdown, edited live. Switch to **Read** (top right) to see this rendered, or keep it open in two windows
and edit it in one. The ⓘ button in the toolbar lists all of this too.

## Text

**Bold**, *italic*, ***both***, ~~struck out~~, ==highlighted== and `inline code`.

## Checkboxes, lists and callouts

- [x] Open this doc
- [ ] Tick this box in the reading view
- [ ] Add a checkbox of your own

1. Reproduce
2. Fix
   - Nested lists: indent two spaces
3. Retest

> Works on my machine.

> [!tip] Callouts
> Kinds: note, tip, success, question, warning, danger, bug, example, quote, important.

> [!bug] Add to basket
> Nothing happens on click. See [[Checkout bugs]].

---

## Tables and code

| Page | Status | Owner |
| --- | --- | --- |
| Checkout | Open | Riley |
| Basket | Fixed | Pinmeld team |
| Practice page | Open | You? |

```js
const total = items.reduce((sum, item) => sum + item.price * item.quantity, 0);
```

## Diagrams

```mermaid
flowchart LR
  A[Comment on a page] e1@--> B{Can reproduce?}
  B -- Yes --> C[Task on the kanban]
  B -- No --> D[Ask for details]
  C e2@--> E[Fixed]
  e1@{ animate: true }
  e2@{ animation: slow }
```

```mermaid
sequenceDiagram
  participant You
  participant Extension
  participant Server
  You->>Extension: Pin a comment
  Extension->>Server: Save it
  Server-->>Extension: Everyone on the page sees it
```

## Maths

Inline, like $E = mc^2$, or on its own:

$$
\sum_{i=1}^{n} i = \frac{n(n+1)}{2}
$$

## Footnotes and emoji

Tested on Firefox.[^1] :rocket: :white_check_mark: :warning:

[^1]: And Chrome, on the practice page.

## Logic and data

A doc can work things out as it's read. Switch to **Edit** to see how these are written, and the cheat sheet's
**Logic and data** section for more.

{% for step in ["Pin a comment on the practice page", "Link it to a doc", "Resolve it"] %}
1. {{ step }}
{% endfor %}

The [[Demo roadmap]]'s open tasks, listed live:

{% for t in where(tasks("Demo roadmap"), "done", false) limit: 5 %}
- {{ t }}: {{ t.column }}
{% else %}
Nothing left to do!
{% endfor %}

Charts from data sources are live too: see the [[Weekly shop report]].

## Pinmeld's own

- Link a doc: [[Welcome to the Pinmeld demo]], or with your own text: [[Demo roadmap|the roadmap]].
- Link a heading: [[Everything a doc can do#Diagrams]].
- Tags, like #showcase, collect docs in the sidebar.
- Type `[[` to pick a doc, or `@` to mention someone.

Embed a board with `![[Demo map]]`: a picture of it that plays step by step, like the diagrams above, with a
diagram's buttons (pause, full screen, PNG and GIF). Here are the same docs laid out on one:

![[Demo map]]
