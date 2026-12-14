# The desktop app

Pinmeld for the desktop puts each Pinmeld server's docs, boards and kanbans in a window of its own, outside the browser,
for Linux, macOS and Windows. Commenting on web pages still happens in the browser, with the extension (see
[Commenting on web pages](01-commenting.md)).

## Getting it

Download it from the [releases on GitHub](https://github.com/KanyeS/pinmeld/releases): a `.dmg` for macOS, an `.exe`
or `.msi` for Windows, and a `.deb`, `.rpm` or AppImage for Linux. The app keeps itself up to date: when a new version
is ready, the tray offers **Restart to update**. (A `.deb` or `.rpm` install offers the download instead, since your
package manager looks after it.)

## Servers

The first time, add your server's address. You sign in once, in your own browser, and the app remembers it in your
system's keychain. The **Servers** launcher lists every server you've added: arrow keys to choose, Enter to open,
Ctrl N to add one, Delete (twice) to remove one and sign out of it.

Each server's window opens straight away, from a copy of the server's web app kept on your computer, and picks up a
newer one from the server in the background. So the app always matches your server's version, whichever it runs.

## Handy things

- **Ctrl/Cmd+Alt+P** brings Pinmeld forward from any app.
- Closing the window leaves Pinmeld in the tray. The tray's menu opens a server or the launcher, or quits.
- **Ctrl/Cmd+click** (or Shift+click) a link to open it in your browser instead.
- Drop files onto a doc or board, as in the browser.
- `pinmeld://open?url=…` links open a page of a server you've added in its window. A link to a server you haven't added
  only opens the launcher, which asks before adding it.

Back to the [Pinmeld guide](00-pinmeld-guide.md).
