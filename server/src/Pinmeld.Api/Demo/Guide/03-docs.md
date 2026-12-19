# Docs

Docs are the organisation's knowledge base: Markdown pages that several people can edit at once, linked to each other,
to comments and to tasks. Docs, [Boards](06-boards.md), [Kanbans and tasks](07-kanban.md) and [Hosted sites](08-sites.md) all live in the same tree.

## Where docs live

- **General** is the organisation-wide space: everyone in the organisation can see it.
- Each **product** has its own space. Its docs need access to the product (see [Organisations, products and access](13-access.md)).
- Inside a space, docs go in folders. Drag to move them; rename and delete from a doc's menu.

![The quick switcher](images/quick-switcher.webp)

*Ctrl/Cmd+K: titles first, then the docs whose text has the words.*

The sidebar lists them, with your recent docs. **Ctrl/Cmd+K** opens the quick switcher: jump to a doc by title, find
words in any doc, find docs by `#tag`, or create one.

## Reading and editing

A doc opens in **read** mode: the rendered page, with links, tags, comment cards, maths and diagrams drawn. Click
**Edit** to switch to the live editor. Changes are saved as you type, and everyone with the doc open sees them straight
away (try it in two windows). [Live cursors and presence](05-presence.md) shows who's there.

![A doc in read mode](images/doc-read.webp)

*A doc in read mode. A sample reader's pointer is on the text, and the links and outline panel is open on the right.*

The formatting toolbar covers the common things. The **Markdown cheat sheet** button lists everything the editor
understands. [Everything a doc can do](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de34) shows all of it rendered.

## Links, tags and mentions

- `[[Doc title]]` links to another doc. Use `[[Doc title#Heading]]` for a heading, `[[Doc title|shown text]]` for other
  text. Linking to a doc that doesn't exist yet offers to create it.
- `![[Board title]]` shows a picture of a [board](06-boards.md) in the doc that plays step by step, like a diagram.
  `![[Doc title]]` shows the other doc's text inside this one, kept up to date while it's open. People reading a shared
  link see the name, not the board or the doc.
- `![[metric:Signups]]` draws a live chart, and `![[table:…]]` or `![[schema:…]]` a database's tables (see
  [Data sources and charts](17-data-sources.md)). `![[figma:…]]` shows a Figma frame: paste its address (see [Figma](18-figma.md)).
- `![[feed:https://example.com/feed.xml]]` shows an RSS or Atom feed's five newest entries; add `@10` to the end for ten
  (up to 50), and `|Name` to give it a name of its own. The address of a blog's page works too, if the page names its
  feed. Pinmeld reads the feed for you, at most every 15 minutes, and only from addresses on the public internet; people
  reading a shared link see a link to the feed. Without the `!`, it's just a link. (Feeds aren't shown on this demo.)
- `![[countdown:2027-01-31 17:00|Launch]]` shows a countdown to that moment, in days, hours, minutes and seconds,
  ticking while the doc is open; once the time has gone it says when it ended. A date alone counts to midnight. Without
  a time zone everyone counts to 17:00 where they are; add `UTC` or an offset like `+01:00` so everyone counts to the
  same moment. Without the `!`, it ticks in the line: "Launch in 3d 04:12:09". People reading a shared link see it too.
- `![[video:https://www.youtube.com/watch?v=…|Walkthrough]]` plays a video in the doc. It takes YouTube and Vimeo
  addresses, and the https address of any MP4 or WebM file. Drop a video file (up to 100 MB) into the editor to keep it
  with the doc; Claude can add the recordings it makes the same way. People reading a shared link can play them too.
  Without the `!`, it's just a link. (Videos can't be added on this demo.)
- `[[comment:…]]` embeds a page comment as a card: type `[[` and pick one, or paste a comment's link. The comment then
  lists the doc under **Docs that link**.
- `[[task:DEMO-1]]` links a kanban task and shows its title and status.
- `#tags` group docs. Each tag can have its own icon and colour (from the tag's menu in the sidebar), and clicking one
  lists its docs.
- `@mentions` notify the person mentioned.

```mermaid
flowchart LR
  doc[Doc] -->|"[[Other doc]]"| other[Other doc]
  doc -->|"[[comment:…]]"| comment[Page comment]
  doc -->|"[[task:DEMO-1]]"| task[Task]
  doc -->|"#tag"| tag((tag))
  doc -->|"@name"| person([Person: notified])
  other -.->|backlink| doc
  comment -.->|Docs that link| doc
```

On wide screens, the **Show links and outline** button in a doc's header opens a panel beside it (it stays open
until you close it). Its **Outline** lists the doc's headings, **Links** what it links to, **Linked from** the docs that link to it
(backlinks), and **Page comments linking here** the comments.

## Beyond plain Markdown

![Diagrams in a doc](images/doc-diagram.webp)

*A table, code and Mermaid diagrams, drawn in read mode.*

Checkboxes (`- [ ]`) that you can tick in read mode, `==highlights==`, footnotes, `:emoji:`, callouts (`> [!warning]`),
`$maths$` and `$$` blocks, code with syntax highlighting, and Mermaid diagrams. Flowcharts and sequence diagrams play
step by step right in the doc, over and over while they're on screen: pause one with the button on it, or open it full
screen to step through it yourself. Nothing moves for people whose device asks for less motion. A flowchart can be
turned into a board in one click.

## Logic and data

A doc can work things out as it's read, like a template language. For example:

```text
---
plan: pro
seats: 12
---
On {{ plan }}: {{ seats * 8 }} a month.

{% if plan == "pro" %}
You get single sign-on.
{% else %}
Upgrade for single sign-on.
{% endif %}

{% for t in where(tasks("Website"), "done", false) limit: 10 %}
- {{ t }}: {{ t.column }}
{% else %}
All done!
{% endfor %}
```

- The header at the very top, between two `---` lines, gives values. It's hidden when reading.
- Double braces show a value or a sum. The if, elif, else and for blocks each go on a line of their own.
- A fenced `json` block named with `data=prices` holds data for them, folded away when reading. Drop a `.json` file
  into the editor to add one.
- `docs("#launch")`, `tasks("Website")` and `board("Launch map")` list Pinmeld's own docs, tasks and board cards, as the
  reader can see them. The example above lists a kanban's open tasks and keeps the list up to date by itself.

What a value shows is always plain text or a link, never Markdown or HTML, and mistakes show in red where they are.
Share links and exports don't fetch Pinmeld's data. The **Markdown cheat sheet** has a **Logic and data** section with
examples to copy.

## Icons and colours

Every doc, board, kanban and site can have its own icon and colour: click its icon in the header. Anything that hasn't
chosen gets the organisation's default for its kind. See [Look and feel](14-look.md).

## Duplicates and templates

**Duplicate** in a doc's or board's **More** menu makes a copy beside it, called "(copy)", with the same text, icon and
colour. A board's copy gets its pictures too. The copy has its own history, and changing one doesn't change the other.

**Use as a template** marks a doc or board as a template, after a warning. Templates leave the sidebar and show a
**Template** badge. They're listed under **From template** in every **+** menu instead: pick one, type a title, and the new
doc starts with the template's text. To open a template to change it, find it with search (Ctrl K). **Stop using as a
template** puts it back in the sidebar. Kanbans and hosted sites can't be copied or used as templates.

## History and undo

- **History** in the doc's **More** menu lists saved versions. Open one to see it, and restore it if you can edit.
- **Deleted docs**, at the bottom of the sidebar, lists what was deleted, who deleted it and when. People who can edit can bring a doc back.

## Import and export

- **Import** takes Markdown files (or a zip of them) as docs, CSVs as kanbans, and Pinmeld's own JSON exports as kanbans
  or boards. Nothing existing is changed: a title that's taken gets a number.
- **Export** gives a doc as Markdown, a zip, a web page or a PDF. Links and mentions become addresses and names, so they still
  make sense outside Pinmeld.

## Sharing a doc

- **Make public** (in the **More** menu) gives a read-only link for people without an account (see [Sharing read-only links](09-sharing.md)).
- **Share with org** puts the same doc (never a copy) in another organisation you belong to, read-only
  or editable there.

## Who can do what

People who can comment in a space can add, edit, rename, move and delete its docs. Viewers can only read them.

Managers, Admins and Owners can **lock** a doc from its **More** menu. A locked doc shows a lock in the sidebar and a
**Locked** badge in its header. Only Managers, Admins and Owners can then edit, rename, move, delete, share or unlock it.
Everyone else can **Read** it, or **Review** its Markdown in the editor without being able to change it.

Back to the [Pinmeld guide](00-pinmeld-guide.md).

