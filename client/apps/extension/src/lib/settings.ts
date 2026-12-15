/** Persistent extension state in chrome.storage.local. Tokens are only readable by the extension itself. */
export interface Tokens {
  accessToken: string;
  refreshToken: string | null;
  /** Epoch milliseconds. */
  expiresAt: number;
}

/**
 * Which model the AI features (Improve, the chat tab) use:
 *  - claude: Claude Code on this computer, on the person's own Claude plan, through the local helper;
 *  - open: an open model on an OpenAI-compatible server the person chose (Ollama, LM Studio...), through the same helper;
 *  - server: the model the Pinmeld server's administrator set up, through the server, with no helper.
 */
export type AssistantKind = "claude" | "open" | "server";

/** An open model: its server's API root (the part before /chat/completions), the model's name, and a key if it needs one. */
export interface OpenModel {
  baseUrl: string;
  model: string;
  apiKey: string;
}

export interface Settings {
  serverUrl: string | null;
  tokens: Tokens | null;
  /** The AI features (Improve, the chat tab) are on, with the model `assistant` names (see claude-helper.ts). */
  claudeImprove: boolean;
  assistant: AssistantKind;
  /** The open model's settings, kept when another is picked so switching back needs no retyping. */
  openModel: OpenModel | null;
  /**
   * Paused from the popup: nothing runs on pages (the content scripts are unregistered), and the background stops
   * polling, so the extension costs the browser nothing until it's resumed. The sign-in is kept.
   */
  paused: boolean;
}

const DEFAULTS: Settings = {
  serverUrl: null,
  tokens: null,
  claudeImprove: false,
  assistant: "claude",
  openModel: null,
  paused: false,
};

export async function isPaused(): Promise<boolean> {
  return (await chrome.storage.local.get("paused")).paused === true;
}

export async function getSettings(): Promise<Settings> {
  const stored = await chrome.storage.local.get(Object.keys(DEFAULTS));
  return { ...DEFAULTS, ...(stored as Partial<Settings>) };
}

export async function updateSettings(patch: Partial<Settings>): Promise<void> {
  await chrome.storage.local.set(patch);
}

/** Normalises user input like "pinmeld.example.com/" to "https://pinmeld.example.com". */
export function normaliseServerUrl(input: string): string {
  const trimmed = input.trim();
  const url = new URL(/^https?:\/\//i.test(trimmed) ? trimmed : `https://${trimmed}`);
  if (url.protocol !== "https:" && url.hostname !== "localhost" && url.hostname !== "127.0.0.1") {
    throw new Error("The server must use HTTPS (plain HTTP is only allowed for localhost).");
  }
  return url.origin;
}
