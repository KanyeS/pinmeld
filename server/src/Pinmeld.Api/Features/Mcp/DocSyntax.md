# Pinmeld doc syntax

Docs are Markdown (CommonMark and GitHub tables), plus the extras below. Raw HTML is shown as text, never as HTML. Nothing
inside `code` or fenced code blocks counts as a link, embed or tag.

## Links

| Write | Shows |
| --- | --- |
| `[[Roadmap]]`, `[[Plans/Roadmap]]` | A link to a doc, by title or path. A doc that doesn't exist yet offers to create it. |
| `[[Roadmap#Risks]]`, `[[Roadmap\|the plan]]` | A link to a heading; a link with other text. |
| `[[task:WEB-12]]` | A kanban task, with its title and status. |
| `[[comment:<id>]]` | A page comment as a card (the id from list_comments). |
| `#launch` | A tag (at a line start or after a space; not all digits). |
| `<@<person id>>` | A mention, shown as the person's name. Only use ids you have seen. |

## Embeds (a `!` before the link)

| Write | Shows |
| --- | --- |
| `![[Doc title]]` | The other doc's text inside this one, kept up to date. |
| `![[Board title]]` | A picture of the board, which plays step by step. |
| `![[metric:Signups]]`, `![[metric:Signups@30d]]` | A live chart saved in the doc's space, over its default range or the one given (`24h`, `7d`, `90d`, `1y`). Get the names from list_charts; a name that isn't there shows as a missing chart. |
| `![[table:Shop DB/public.orders]]` | A table's columns, from a data source's schema map (data source name, then the table's key from list_charts). |
| `![[schema:Shop DB]]`, `![[schema:Shop DB/public.orders~2]]` | The data source's diagram, or the part of it around a table up to 1–3 relations away. |
| `![[figma:<file key>/<node id>]]` | A Figma frame linked in a product (from list_figma_designs). Pasting a Figma address with node-id in the editor writes this. |
| `![[feed:https://example.com/feed.xml]]`, `…feed.xml@10` | An RSS or Atom feed's newest entries (5, or 1–50 as given). A blog's page address works if the page names its feed. Public addresses only. |
| `![[countdown:2027-01-31 17:00]]`, `…17:00 UTC`, `…17:00+01:00` | A countdown to that moment (days, hours, minutes, seconds), ticking while the doc is open; "Ended" once it's gone. A date alone counts to its midnight. Without a zone it's each reader's own local time; add `Z`, `UTC` or an offset so everyone counts to the same moment. Without the `!` it ticks in the line: `[[countdown:2027-01-31|Launch]]` reads "Launch in 3d 04:12:09". Shared links show it too. A value from the doc's logic works in it: `![[countdown:{{ launch }}|{{ name }}]]`. |
| `![[video:https://www.youtube.com/watch?v=…]]`, `![[video:https://vimeo.com/…]]` | The YouTube or Vimeo video, playing in the doc. A start time in the address (`t=1m30s`, `#t=90s`) is kept. |
| `![[video:https://example.com/demo.mp4]]` | A video file (MP4 or WebM) at an https address, playing in the doc. |
| `![[video:/api/docs/<doc id>/videos/<id>.webm]]` | A video uploaded to this doc. get_doc_video_upload_url uploads one (a recording you made, say) and gives this text. People who can read the doc can play it, and so can guests on its shared link. |

Without the `!`, `figma:`, `feed:` and `video:` are plain links. Any embed takes `|Name` for its own name: `![[feed:https://…|Release notes]]`.
People reading a shared link see videos, names and links, never charts, tables, boards or other docs.

## Blocks

- Callouts: `> [!note] Title` on the first line of a quote, the rest of the quote under it. Kinds: note, info, tip,
  success, question, warning, danger, error, bug, example, quote, abstract, summary, todo, important (and Obsidian's
  other names for these).
- Task lists: `- [ ] to do` and `- [x] done`; people tick them in the reading view.
- Maths: `$E = mc^2$` inline, and `$$` on lines of their own around a block (KaTeX). `$5 and $10` stays text.
- Diagrams: ```` ```mermaid ```` blocks (see the server's instructions for animating and checking them).
- Code: fenced blocks with a language are coloured.
- Also: `==highlight==`, footnotes (`text[^1]` and `[^1]: note`), and `:emoji:` names.

## Logic (worked out when the doc is read)

````markdown
---
plan: pro
seats: 12
---
{{ seats * 8 }} hours a week.

{% if plan == "pro" %}
Pro features are on.
{% elif plan == "team" %}
…
{% else %}
…
{% endif %}

{% for d in docs("#launch") limit: 5 %}
- {{ d }}, updated {{ d.updated }}
{% else %}
No launch docs yet.
{% endfor %}

```json data=prices
[{ "name": "Basic", "price": 9 }, { "name": "Pro", "price": 29 }]
```
````

- `{% … %}` tags go on lines of their own. Loops are bounded (`for` only, at most 1000 turns); there is no while.
- `docs("#tag")`, `tasks("Kanban")` and `board("Board")` list Pinmeld data as the reader is allowed to see it. A doc or
  task printed whole (`{{ d }}`) is a link to it; its fields are `d.title`, `d.path`, `d.tags`, `d.updated`, and
  `task.status` and the like for tasks. Functions: `where(tasks, "status", "done")`, `sort_by(docs, "updated")`,
  `map(tasks, "title")`, `join(list, ", ")`, `len(list)`, `default(x, "none")`, `days_until("2027-01-31")` and more.
- `limit: 5`, `offset: 2` and `reversed` go after a `for`'s list.
- A ```` ```json data=name ```` block is data the doc's logic reads as `name`.
- `{{ }}` output is plain text, never Markdown. read_doc returns the doc as written, not what it comes to.
