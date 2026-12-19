# Pinmeld review helper

An MCP server that Claude Code runs on your computer. It lets Claude try web pages in a real browser and leave Pinmeld comments on them, as you. Each comment is anchored to an element the same way the extension anchors it, and comes with:

- a screenshot around the element;
- the page's details: browser, window size, the element's HTML, and recent console errors and failed requests;
- optionally, a recording of the steps.

It uses Playwright's Chromium, and runs on Claude Code's own plan.

## Set up

Install Pinmeld's Claude Code plugin ([claude-plugin](../../../claude-plugin/README.md)), which runs this helper, then restart Claude Code:

```sh
claude plugin marketplace add KanyeS/pinmeld && claude plugin install pinmeld@pinmeld --config server_url=https://<your server>
npx -y playwright-core@1.66.0 install chromium   # once: the browser it drives
```

To change the server later, use `/plugin configure pinmeld@pinmeld` in Claude Code.

To watch the browser while Claude works, set `PINMELD_REVIEW_SHOW=1` in the environment Claude Code starts in.

Recordings come out about ten times smaller when [ffmpeg](https://ffmpeg.org/) is installed: each one is re-encoded (VP9, 15 frames a second) before it's uploaded. Without it they're uploaded as the browser recorded them. To use an ffmpeg that isn't on your PATH, set `PINMELD_FFMPEG` to its path.

## Sites that need a login

The review browser keeps sign-ins to the sites it reviews in `~/.config/pinmeld/review-sites.json`, which only you can read. When a page needs a login, Claude uses `sign_in_to_site`:

1. A browser window opens at the site, with a bar along the bottom saying what it's for.
2. You sign in yourself. As soon as you're signed in, Claude carries on, and the bar says you can close the window.
3. Claude stays signed in, in this session and later ones.

Claude never sees your password.

The window tells you're signed in when a tab has settled back on the site, off any login page, and either the page Claude asked for (`check_url`) now loads in the window's session, or the site has set new cookies. It checks by fetching, without opening tabs. Your sign-in is saved as it changes, so it isn't lost if you interrupt Claude while the window is open: the window stays, and whatever you do there still reaches Claude. If Claude asks again while it's open, it waits on the same window.

- **To forget the sign-ins:** ask Claude to forget them (`forget_site_logins`), or delete the file.
- **To keep none at all:** set `PINMELD_REVIEW_LOGINS=none` in the environment Claude Code starts in.
- **To keep them somewhere else:** set `PINMELD_REVIEW_LOGINS` to another path.

The file holds the sites' session cookies, so treat it like a password. Consider a test account for sites where Claude shouldn't act as you.

## Signing in

The first time Claude comments, your browser opens Pinmeld's sign-in page. Sign in, and allow **Pinmeld review helper (Claude Code)**. You're only asked once.

- **Your account:** comments are posted as whoever signs in. To keep Claude's comments apart from your own, sign in with a separate account.
- **Tokens:** they're kept in `~/.config/pinmeld/review.json`, which only you can read, and are refreshed as needed.
- **Disconnecting:** the helper is listed under **Connected apps** on Pinmeld's home page. Disconnecting it revokes its tokens.

The server knows this app as the built-in client `pinmeld-review`. It signs in to `http://127.0.0.1` on port 47821, 47822 or 47823 (whichever is free), the only addresses the server allows for it. Unlike apps that register themselves, its tokens work on Pinmeld's API, which it needs to create comments and upload screenshots and videos.

## Tools

| Tool                                    | What it does                                                                                                                                                                                                                                                         |
| --------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `list_projects`                         | Projects you can see, and whether you can comment in them.                                                                                                                                                                                                           |
| `open_page`                             | Opens a page (1280×800 by default) and returns a screenshot.                                                                                                                                                                                                         |
| `page_outline`                          | The page's accessibility tree as text, for finding elements.                                                                                                                                                                                                         |
| `screenshot`                            | The window, or the whole page.                                                                                                                                                                                                                                       |
| `click`, `fill`, `press`, `scroll`      | Interact with the page. Selectors are Playwright's: CSS, `text=Save`, `role=button[name="Save"]`.                                                                                                                                                                    |
| `sign_in_to_site`, `forget_site_logins` | Sign in to the site under review in a window of its own, or forget the kept sign-ins. `open_page` says when it lands on a login page.                                                                                                                                |
| `start_recording`, `stop_recording`     | Record the tab as it is, without reloading it. Clicks show as rings in the video. It stops by itself after 60 seconds, or `max_seconds` (up to 10 minutes). The next comment gets the video, or `stop_recording` saves it to a file (`save_to`) without a comment.   |
| `caption`                               | While recording, draw a caption or a chapter title into the video. A caption goes away when another page opens. A saved video gets them as a `.vtt` file beside it.                                                                                                  |
| `review_video`                          | Looks over a recording, a video file or a doc's video for few tokens: the timeline of what was done, and one picture of up to six key moments. `at` and `region` show one frame, or part of it, full size. Uses the same Chromium, so nothing else needs installing. |
| `add_video_to_doc`                      | Uploads the last recording, or a `.webm` or `.mp4` file, to a Pinmeld doc (up to 100 MB), and gives the `![[video:…]]` text that plays it there.                                                                                                                     |
| `comment`                               | Comments on an element, with a screenshot, the page's details and the last recording. Use `mark: "pin"` for a pin instead of an outline.                                                                                                                             |
| `close_browser`                         | Closes the browser.                                                                                                                                                                                                                                                  |

To reply to, resolve or read comments, use Pinmeld's own MCP server (`/api/mcp`).

## How it's built

- [src/main.ts](src/main.ts): the entry point.
- [src/mcp.ts](src/mcp.ts): the MCP protocol over stdio, kept small instead of using the SDK.
- [src/auth.ts](src/auth.ts): signing in with OAuth and PKCE through a loopback redirect.
- [src/browser.ts](src/browser.ts): the Playwright session and recordings.
- [src/signin.ts](src/signin.ts) and [src/logins.ts](src/logins.ts): the sign-in window, telling login pages apart, and keeping sign-ins without `storageState()` (which opens a tab for each origin no tab is on).
- [src/captions.ts](src/captions.ts): captions and chapters, and their WebVTT.
- [src/review.ts](src/review.ts): looking over a video: its timeline, and picking its key frames.
- [src/video.ts](src/video.ts): seeing a video's frames in Chromium, and drawing the contact sheet.
- [src/comment.ts](src/comment.ts): what's sent to the API.
- [src/page/](src/page/): the script put into every page. It uses `@pinmeld/overlay` to describe elements as the extension does.

Two builds go to the plugin, in `claude-plugin/review/`:

- `page.js`, a self-contained script that runs in the page;
- `server.mjs`, the server, which runs in Node.

## Developing it

From `client/`, `pnpm --filter @pinmeld/review build` builds the helper into the plugin (`claude-plugin/review/`), and the built files are committed, because people install the plugin straight from GitHub. A test (`client/test/claude-plugin.test.ts`) fails if they're out of date. To try a build without the plugin:

```sh
claude mcp add pinmeld-review-dev -e PINMELD_SERVER=https://<your server> -- node "$PWD/../claude-plugin/review/server.mjs"
```
