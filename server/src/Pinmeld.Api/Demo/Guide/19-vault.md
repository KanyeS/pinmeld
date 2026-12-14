# Your vault

Your vault is a space that's only ever yours: an organisation with one member, you. Use it for private notes, drafts
and half-formed ideas that can still point at the team's work. When something is ready, move it into an organisation.

## Opening it

Choose **My vault** in the organisation switcher at the top left. It's made the first time you open it. Inside, the
switcher shows a lock, and new comments made from the extension in your vault say so: only you see them.

Docs, [boards](06-boards.md) and [kanbans](07-kanban.md) work in a vault as they do anywhere else, with folders,
history and the rest. What doesn't apply: inviting people, members, teams, access, domains and share links. Nothing in
a vault is shared, and an instance administrator can't open someone else's.

## Reaching your organisations' work

From a vault doc you can point at anything you can see in your organisations:

- `[[Title]]` links to a doc in your vault first, and otherwise to one in your organisations.
- `![[Title]]` shows that doc inside yours, kept up to date while it's open.
- `[[task:KEY]]` and `[[comment:…]]` work for your organisations' tasks and comments.
- Search, in the vault, also finds docs in your organisations when nothing in the vault matches.

All of it is read as you, so a vault doc never shows something you couldn't open yourself.

## Moving a doc into an organisation

**Move to an organisation…** in a vault doc's **More** menu moves it, with its history, into an organisation and space
you choose. First it says what will change: who will be able to see it, that its history goes with it, which links
point back into your vault (nobody else can follow those), and so on. Read it, then move it.

Moving only goes one way: nothing moves from an organisation into a vault. To keep a private copy, **Duplicate** the
doc in your vault first.

```mermaid
flowchart LR
  vault[Your vault] -->|"[[links]], ![[embeds]], search"| orgs[Your organisations]
  vault -->|Move to an organisation…| orgs
  orgs -. never .-> vault
```

Back to the [Pinmeld guide](00-pinmeld-guide.md).
