# Notifications and integrations

## In the app

Everyone gets in-app notifications: a bell in the web app, and a count on the extension's toolbar icon. You hear about:

- being `@mentioned` in a comment, reply or doc;
- replies in a thread you're in;
- your comment being resolved;
- an issue linked to your comment being closed.

The extension's **Notifications** tab lists them. One on the page you're on opens right there.

## Announcements

Announcements are notices across the top of every page in the web app. The demo notice at the top of this demo is one. They also show first under the bell, in the app and in the extension, and count towards its unread number. Each person dismisses them for themselves: closing the banner and opening one under the bell do the same thing.

They're made in the organisation's **Announcements** tab:

- Organisation **Admins** announce to everyone in the organisation, or to the people of one product.
- A product's **Managers** announce to the people who can see that product.

Each one has a title, optional text, an optional **Read more** link (https, or a page in Pinmeld), and a look: news, warning or good news. Leave **Starts** empty to show it now, or pick a time to schedule it. Leave **Ends** empty to show it until it's stopped. **Stop showing** ends it now and keeps it in the list. Turn off **People can dismiss it** for a notice everyone must keep seeing, like the demo notice: it then stays until it ends, and doesn't count as unread.

## Email, Slack and webhooks

Organisation Admins add integrations under the organisation's **Integrations** tab:

| Integration | What it does |
|---|---|
| **Email** | Emails people their own notifications. Each person can turn emails off in **Settings → Notifications**. |
| **Slack** | Posts to a channel through an incoming webhook. Choose the events (new comments, mentions, replies, resolved, issues) and, optionally, one product. |
| **Webhook** | Posts signed JSON to any https address: for Teams, Discord or your own tools. |

```mermaid
flowchart LR
  event([Mention, reply, resolve, issue closed]) --> bell[Bell and extension badge]
  event --> outbox[(Outbox)]
  outbox --> email[Email]
  outbox --> slack[Slack]
  outbox --> hook[Webhook]
  outbox -. failed: retried, up to 8 tries .-> outbox
```

![Adding an integration](images/integrations.webp)

*An organisation's Integrations tab, adding a Slack channel.*

Messages wait in an outbox and are retried with growing gaps, up to 8 tries. The last error shows on the integration.
Webhook addresses and secrets are stored encrypted.

The demo doesn't send emails.

Back to the [Pinmeld guide](00-pinmeld-guide.md).
