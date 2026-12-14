# Pinmeld and Claude

Pinmeld works with Claude in three ways: Claude can read and act on your comments and docs, tidy a comment as you write
it, and review a page and comment on what it finds.

## Pinmeld as an MCP server

Pinmeld is an MCP server at `https://<your server>/api/mcp`. An assistant signs in as you and can do what your role
allows:

- **Read:** comments and replies (with their screenshots and page details), pages with comments, docs (search, read,
  links and backlinks), boards, kanbans and tasks, [site maps](16-site-maps.md), tags, history and activity.
- **Write:** reply to, resolve and edit comments; create or link issues; create, edit, rename, move and delete docs;
  add cards and arrows to boards; add and update tasks. Doc and board edits appear live to anyone with them open.
  Claude can also publish a [hosted site](08-sites.md) and run a site map again.
- **Figma:** find the design for a page and see its frame, to check a build against it, or build a site from a
  prototype (see [Figma](18-figma.md)).
- **Your vault:** open it, and move a doc from it into an organisation, after showing you the warning (see [Your vault](19-vault.md)).

### Docs like files in a repository

Assistants that work with code (Claude Code and the like) can treat docs as files. `glob_docs` finds docs by path
(`Folder/Sub/Title`), `grep_docs` searches their text with line numbers, `read_doc` reads a doc by path, a range of lines
at a time, and `edit_doc` makes several exact replacements in one go. Docs are also MCP resources
(`pinmeld://…/Title.md`) to attach to a conversation.

A doc titled **CLAUDE** (or **AGENTS**) at the top of a space works like a project's CLAUDE.md: what it says is added to
the instructions assistants get, for the people who can see that space. Use it for "how we write docs here".

**Settings → AI assistants** has the connection steps filled in for your server: Claude Code
(`claude mcp add --transport http pinmeld https://<your server>/api/mcp`), VS Code, Cursor, Claude Desktop and
claude.ai. The first time, your browser opens, you sign in, and Pinmeld asks whether to allow the app. Connected apps are
listed there too, and can be disconnected.

```mermaid
sequenceDiagram
  participant C as Claude Code
  participant P as Pinmeld
  participant Y as You, in the browser
  C->>P: Register as an app
  P->>Y: Sign in, then "Allow Claude Code?"
  Y->>P: Allow
  P-->>C: A token for /api/mcp only
  C->>P: list_open_comments, read_doc, reply…
```

Apps that register themselves only get tokens for MCP. The rest of the API refuses them.

## Improve with Claude

The comment box can have an **Improve** button that rewrites a rough draft ("button broke") into a clear comment the
team can act on. It keeps your meaning, `@mentions`, `[[links]]` and `#tags`, and it reads the page around the comment.
After each rewrite it shows the model, tokens, cost and time. **Undo** puts your words back.

It runs on the Claude Code already signed in on your own computer, so it uses your own Claude plan. Nothing reaches the
Pinmeld server until you save. Set it up once from the link under the comment box, or from the extension popup's
**Settings**.

## Reviewing pages with Claude

Claude Code can try a page or feature in a real browser and leave Pinmeld comments on what it finds, as you. Each one is
anchored to the element it's about, with a screenshot, the page's details and, if Claude recorded the steps, a video.
Install Pinmeld's Claude Code plugin (**Settings → Browser reviews** has the commands), then ask, for example, "review
the settings page on staging and comment on anything broken".

Turn MCP off under **Admin → Features** (see [Administering a server](15-admin.md)).

Back to the [Pinmeld guide](00-pinmeld-guide.md).
