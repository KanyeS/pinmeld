import { chatStore, parseChat, parsePastChats } from "@pinmeld/claude";
import { chatWithClaude } from "./claude-helper";

/**
 * The panel's Claude tab (the chat itself is @pinmeld/claude): one conversation with Claude Code on this computer
 * through the local helper (claude-helper.ts), kept in the extension's storage so it's the same on every page and in
 * every tab, with History beside it. The background owns it: it sends each turn to the helper and writes the answer
 * as it streams in, so a turn survives the page it was sent from navigating away. Pages only read it (CLAUDE_CHAT and
 * CLAUDE_CHATS in storage) and ask the background to change it.
 */

export const CLAUDE_CHAT = "claudeChat";
/** Earlier chats, newest first, to open again from History. */
export const CLAUDE_CHATS = "claudeChats";

export const { attachThread, newChat, openChat, deleteChat, settleAction, sendMessage, retry } = chatStore({
  load: async () => {
    const stored = await chrome.storage.local.get([CLAUDE_CHAT, CLAUDE_CHATS]);
    return { chat: parseChat(stored[CLAUDE_CHAT]), past: parsePastChats(stored[CLAUDE_CHATS]) };
  },
  save: async ({ chat, past }) => {
    await chrome.storage.local.set({
      ...(chat ? { [CLAUDE_CHAT]: chat } : {}),
      ...(past ? { [CLAUDE_CHATS]: past } : {}),
    });
  },
  talk: (request, onProgress) => chatWithClaude(request, onProgress),
});
