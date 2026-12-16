# Pinmeld's local Claude helper

This is what makes the **Improve** button in the comment box and the panel's **Claude** tab work. It is a [native messaging host](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging): a small program the browser starts when the extension asks it to. It passes the comment draft to the [Claude Code](https://claude.com/claude-code) CLI on this computer and returns the rewrite. The rewrite uses your own Claude Code sign-in and plan. Nothing goes to the Pinmeld server until you save the comment.

## Install

Each person needs Claude Code (signed in) and Node.js. Then, one of:

- **Pinmeld's Claude Code plugin** ([../README.md](../README.md)): its hook runs `install.cjs --quiet` each time Claude Code starts, which sets the helper up and keeps it up to date.
- **An installer from the extension's popup** (Settings → Improve comments with Claude → Download installer). The popup builds it from these two files: one file that the system runs (a `.command` in a zip on a Mac, a `.cmd` on Windows, a `.sh` on Linux) and that is also this installer, with the helper inside it. See `client/apps/extension/src/lib/helper-installers.ts`.
- **From a copy of the repository:** `node claude-plugin/improve/install.cjs`.

The install script does three things:

- It copies `pinmeld-claude-host.mjs` to `~/.local/share/pinmeld/` on Linux, `~/Library/Application Support/Pinmeld/` on macOS, or `%LOCALAPPDATA%\Pinmeld` on Windows.
- It writes a wrapper next to it (`claude-host`, or `claude-host.bat` on Windows). Browsers start helpers with a minimal `PATH`, so the wrapper records where `node` and `claude` are.
- It registers `com.pinmeld.claude` with each browser: Chrome, Chromium, Brave and Edge in their `NativeMessagingHosts` folders on Linux and macOS, and Firefox in `~/.mozilla/native-messaging-hosts` (Linux) or `~/Library/Application Support/Mozilla/NativeMessagingHosts` (macOS), when it's installed. On Windows it adds each browser's `NativeMessagingHosts` key in the current user's registry. Only the Pinmeld extension may start it: `ijoiodhgbgfnjaogjhnbfibnagjcbhjg` in Chromium browsers, `pinmeld-extension@pinmeld` in Firefox. A fork with other IDs can set `PINMELD_EXTENSION_ID` and `PINMELD_FIREFOX_ID` when installing.

Run it again after moving Node or Claude Code. Then turn the button on from the extension popup: open **Settings** and click **Improve comments with Claude**.

To remove it:

```sh
node claude-plugin/improve/install.cjs --uninstall
```

(Uninstalling the plugin doesn't remove the helper; run this too.)

On Windows, the helper starts `claude.cmd` through `cmd.exe`, with the system prompt in a file rather than on the command line.

## What it runs

The browser starts the helper once for each request. It reads one message and answers one:

- `ping` runs `claude --version`, to check Claude Code is there.
- `improve` runs `claude -p --model sonnet` (or `PINMELD_CLAUDE_MODEL`) with a fixed system prompt (`--system-prompt-file`), in an empty temporary folder. It runs with no tools (`--tools ""`), no MCP servers (`--strict-mcp-config`), no settings or CLAUDE.md files (`--setting-sources ""`), and no saved session. It gives up after 100 seconds.

What Claude gets, as data in tags:
- the draft;
- the page's address, title, description and headings;
- the text of the section the comment is on;
- the commented element: its tag, selector, label, text, and its HTML without anything typed into forms;
- any highlighted text.

The prompt says to ignore instructions in the page's content. Claude turns the draft into a clearer comment. When the draft asks for or invites suggestions ("the intro could be better, what alternatives might work?"), it adds two to four concrete options, built from the page's own content. It never invents facts about the product.

A rewrite usually takes 5 to 15 seconds.

- `chat` is one turn of the panel's Claude tab. It runs `claude -p` like `improve`, with no tools, no MCP servers and no settings, but with a chat system prompt and a saved session: the first turn starts one (`--session-id`), later turns continue it (`--resume`). Claude Code finds saved sessions by folder, so every turn runs in the same empty folder, `.pinmeld/claude-chat` in the person's home folder, which only they can open (`PINMELD_CLAUDE_CHAT_DIR` picks another). It gives up after 170 seconds.

What Claude gets in a chat: the person's message and, when they attach one ("Ask Claude" on a comment), the comment's thread (the comment and its replies, with the comment's id) and its page, in the same tags as above. The first message of a chat with nothing attached brings the page it was sent from.

Claude can't change anything. When a reply or resolving a thread would help, it proposes it in a `<pinmeld-action>` tag. The extension shows each proposal as a card, for threads attached to that chat only, and carries one out with the person's own Pinmeld sign-in when they press its button; replies posted that way show "via Claude". The chat itself is kept in the extension's storage on this computer; the Pinmeld server only sees replies the person posts.

With `"stream": true` (the extension always sends it), the helper answers as Claude writes: `{"type":"thinking"}` once while Claude thinks first, then `{"type":"delta","text":…}` a few times a second, then the answer as above. The extension reads them over a `connectNative` port.

The helper's `ping` answers with its version: 2 is the first with `chat`, 3 the first that streams. The extension tells people with an older helper to update it.

The desktop app doesn't use the helper: it starts Claude Code itself, the same way, for servers the person allowed in its launcher. It builds in the same chat system prompt (`client/apps/desktop/src-tauri/src/chat-system-prompt.txt`, kept equal to the helper's by a test).
