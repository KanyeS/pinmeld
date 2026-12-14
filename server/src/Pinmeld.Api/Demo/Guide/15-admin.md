# Administering a server

Instance administrators run the server itself, under **Admin** in the top bar. The first ones are named when the server
starts (`PINMELD_BOOTSTRAP_ADMINS`).

## The setup guide

The first time an administrator opens a new server, the **setup guide** opens. It goes through the server's settings
one step at a time: a preset of features (see [Presets](#presets)), then sign-in, network access, email, connected
apps, storage, appearance and updates, and finally your first organisation. Each step is the Admin section itself, so
whatever you save there is saved for good. Skip any step, or close the guide at any point. It opens by itself only that
once, and you can open it again any time under **Admin → Setup guide**, where it carries on from the step you left.

## Admin sections

| Section | What it's for |
|---|---|
| **Users** | Everyone on the server: disable someone (which signs them out everywhere at once), or enable them again |
| **Organisations** | Every organisation, and its members |
| **Sign-in providers** | Add Google or OpenID Connect providers, with no restart |
| **Network access** | The network allow list (below) |
| **Shared links** | Every working read-only link, to turn off |
| **Setup guide** | Go through the server's settings step by step, from a preset of features to your first organisation |
| **Features** | Turn features on and off, or switch to a preset (below) |
| **Appearance** | The accent colour and the default docs look (see [Look and feel](14-look.md)) |
| **Tracker apps** | OAuth apps so people can connect their own tracker accounts |
| **Email** | How the server sends email |
| **Storage** | Where screenshots, recordings and uploads are kept |
| **Performance** | Which features the server spends its time on, over the last day, so the one working it hardest stands out |
| **Updates** | The version running, the newest release, and installing it (below) |

## Turning features on and off

Page comments are always on. Everything else can be turned off for everyone:

| Feature | What goes |
|---|---|
| Docs | [Docs](03-docs.md), [the graph](04-graph.md), live editing, and `[[links]]` between comments and docs |
| Live cursors | [Live cursors and presence](05-presence.md) |
| AI assistants (MCP) | The MCP endpoint and app sign-in (see [Pinmeld and Claude](12-claude.md)) |
| Bug context | [Screenshots, recordings and page details](02-captures.md) |
| Issue trackers | [Issue trackers](10-trackers.md) |
| Sharing | [Sharing read-only links](09-sharing.md) |
| Boards | [Boards](06-boards.md) |
| Kanbans | [Kanbans and tasks](07-kanban.md) |
| Hosted sites | [Hosted sites](08-sites.md) |
| Site maps | [Site maps](16-site-maps.md) |
| Data sources and charts | [Data sources and charts](17-data-sources.md) |
| Figma | [Figma](18-figma.md) |
| Welcome guide | The tour new people get the first time they sign in, and anyone can open again from their account menu |

![Admin → Features](images/features.webp)

*Admin → Features. On the demo, the features it can't offer are off.*

Turning one off takes effect straight away: the apps hide it, its addresses answer "turned off", and its live connections
close. Nothing is deleted, and turning it back on brings everything back. Starting values can be set when the server
starts (for example `PINMELD_FEATURE_DOCS=false`). Once an administrator chooses in Admin, their choice wins.

### Presets

Rather than weigh up each feature, start from a preset. **Start from a preset** at the top of Admin → Features shows what
a preset would turn on and off before you switch, and the server can start from one too (`PINMELD_FEATURE_PRESET`).

| Preset | What's on |
|---|---|
| Everything | Every feature. This is the default. |
| Simple | Only features that work straight away: everything except issue trackers, data sources and Figma, which need an app or a connection set up first |
| Private | Nothing that connects to other services or lets people outside in: everything except AI assistants, issue trackers, sharing, data sources and Figma |
| Comments only | Page comments with bug context and live cursors, and the welcome guide. No docs, or anything built on them |

After switching, you can still turn single features on or off. When the server starts, a single feature's own setting
beats the preset, so `PINMELD_FEATURE_PRESET=comments` with `PINMELD_FEATURE_DOCS=true` gives comments and docs.

```mermaid
flowchart LR
  off([Admin turns a feature off]) --> hide[Apps hide it]
  off --> answer[Its addresses answer 'turned off']
  off --> close[Its live connections close]
  off -. nothing deleted .-> back([Turn it on: everything is back])
```

## Updates

Twice a day the server checks GitHub for a newer Pinmeld. When there is one, instance administrators get an email (if
email is set up), a banner, and the details under **Admin → Updates**.

A server run with Docker Compose can install updates itself, with the optional updater (the `updates` profile). Then
**Admin → Updates** has **Install now**, and **Install updates automatically**, which installs new releases at 03:00 server
time. Before each install the server backs up its database. If the new version isn't healthy within five minutes, the
updater goes back to the old one, and administrators are emailed either way.

```mermaid
flowchart LR
  check([New release on GitHub]) --> tell[Admins told: email, banner]
  tell --> install{Install now, or automatically at 03:00}
  install --> backup[Database backed up]
  backup --> up[New version started]
  up -->|healthy in 5 minutes| done([Done])
  up -->|not healthy| back([Back to the old version])
```

## The network allow list

Administrators can limit the whole server (the web app, the API, sign-in and the extension) to certain networks, such as
the company VPN. Addresses and CIDR ranges, IPv4 or IPv6. An empty list allows every network. You can't save a list
that leaves out your own address, and health checks are always allowed. Share links still work from outside, while
Sharing is on.

## Activity

The activity log shows administrators refused sign-ins and server errors too (never query strings or request bodies).
Organisation Admins see their members' sign-ins.

## Running your own

One container and one SQLite file. See [Run your own Pinmeld](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de31), or the README on GitHub for setup, sign-in, backups and
the rest.

Back to the [Pinmeld guide](00-pinmeld-guide.md).
