# Pinmeld guide

How every part of Pinmeld works, one doc per feature. Each doc says what the feature is for, how to use it, and who can
do what. In the demo, these docs are read-only. Everything else is yours to try. The demo's limits are listed in
[Welcome to the Pinmeld demo](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de30).

![The demo's graph](images/graph.webp)

*Home: the demo organisation's docs and comments, and how they link.*

How the pieces fit together:

```mermaid
flowchart LR
  page([A web page]) -->|extension| comment[Comment]
  comment -->|screenshot, video, console| capture[(Page details)]
  comment -->|Create issue| issue[Issue in GitHub, Jira…]
  comment <-->|"[[links]]"| doc[Doc]
  doc <-->|"[[links]]"| doc2[Another doc]
  doc -->|"[[task:KEY]]"| task[Kanban task]
  doc --> board[Board]
  data[(Data source)] -->|live charts| board
  data -->|live charts| doc
  figma[(Figma)] -->|frames| doc
  doc --> map{{Graph}}
  comment --> map
  claude([Claude]) -->|MCP| comment
  claude -->|MCP| doc
```

## Comments on web pages

- [Commenting on web pages](01-commenting.md): the browser extension, its tools, threads, and how comments stay attached to the page.
- [Screenshots, recordings and page details](02-captures.md): what's captured with a comment so a developer can reproduce it.
- [Live cursors and presence](05-presence.md): seeing who else is on a page or in a doc, and where they're pointing.

## Writing things down

- [Docs](03-docs.md): the live Markdown knowledge base, with links, tags, mentions, history and import/export.
- [The graph and search](04-graph.md): everything and how it links together, with a search to jump to anything.
- [Boards](06-boards.md): a canvas of docs, notes, pictures, tasks and arrows.
- [Kanbans and tasks](07-kanban.md): columns of tasks with keys, assignees and sub-tasks, plus the Tasks page.
- [Hosted sites](08-sites.md): upload a built prototype and comment on it like any other page.
- [Data sources and charts](17-data-sources.md): live charts from Prometheus, Grafana, analytics and databases, on boards and in docs.
- [Figma](18-figma.md): designs in docs and on boards, compared with the live page, and prototypes as hosted sites.
- [Your vault](19-vault.md): a private space that's only ever yours, which can still point at your organisations' work.

## Checking a site

- [Site maps](16-site-maps.md): follow a site's links, map its pages, and find accessibility problems and broken links.

## Working with others

- [Sharing read-only links](09-sharing.md): links for people without an account.
- [Issue trackers](10-trackers.md): GitHub, GitLab, Jira, Linear, Azure DevOps and more, both ways.
- [Notifications and integrations](11-notifications.md): the bell, email, Slack and webhooks.
- [Pinmeld and Claude](12-claude.md): the MCP server, Improve with Claude, and page reviews.

## Running it

- [Organisations, products and access](13-access.md): who sees what, and how roles, teams and products fit together.
- [Look and feel](14-look.md): the accent colour and each organisation's docs look.
- [Administering a server](15-admin.md): turning features on and off, sign-in, updates, the network allow list and the rest of Admin.
- [The desktop app](20-desktop-app.md): Pinmeld in a window of its own on Linux, macOS and Windows.

Pinmeld is open source and runs as one container: see [Run your own Pinmeld](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de31).

#guide
