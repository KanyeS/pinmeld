# Pinmeld's Claude Code plugin

One install for everything Claude does with Pinmeld on your computer:

- **Improve:** the extension's Improve button rewrites comment drafts with your own Claude Code. The plugin's hook sets up the [local helper](improve/README.md) each time Claude Code starts, so it stays up to date.
- **Publishing prototypes:** the `publish-site` skill builds a prototype and uploads it to Pinmeld as a hosted site, through Pinmeld's own MCP tools (connect them in Pinmeld under Settings → Connected apps). The files go straight from your terminal to the server with a one-off upload token.
- **Reviews:** the [review helper](../client/apps/review/README.md) is an MCP server that lets Claude try pages in a browser and leave Pinmeld comments on them, with screenshots, page details and recordings. The `review-feature` skill tells Claude how to review.

## Install

You need Claude Code (signed in) and Node.js.

```sh
claude plugin marketplace add KanyeS/pinmeld
claude plugin install pinmeld@pinmeld --config server_url=https://<your server>
npx -y playwright-core@1.66.0 install chromium   # once: the browser the review helper drives
```

Then restart Claude Code. The extension's popup (Settings → Improve comments with Claude) and the viewer's Connected apps section show the command with your server filled in.

Updates come with each commit to the repository: `claude plugin update pinmeld@pinmeld`, or let Claude Code update its plugins.

## What's in it

| Path | What it is |
| --- | --- |
| `.claude-plugin/plugin.json` | The plugin, and its one setting: your Pinmeld server's address. |
| `hooks/hooks.json` | Runs `improve/install.cjs --quiet` as each session starts. |
| `improve/` | The Improve helper and its installer. |
| `.mcp.json`, `review/` | The review helper, built from `client/apps/review` and committed. |
| `package.json`, `package-lock.json` | The review helper's one dependency (`playwright-core`), which Claude Code installs with the plugin. They have to be at the plugin's root for that. |
| `skills/review-feature/` | How Claude reviews a feature and comments on it. |
| `skills/publish-site/` | How Claude builds a prototype and publishes it as a hosted site. |

The marketplace that lists it is `.claude-plugin/marketplace.json` at the repository's root.
