import type { LiveInit } from "../lib/live-types";

/** The AI model the person picked (popup → Settings), as the panel names it: Claude Code unless they chose another. */
export interface Assistant {
  /** "Claude", or an open model's short name ("Qwen3"). */
  name: string;
  /** Where it runs: "Claude Code on this computer", "qwen3:14b at localhost:11434". */
  where: string;
  /** It's Claude Code, on the person's own Claude plan. */
  claude: boolean;
}

export function assistantOf(init: Pick<LiveInit, "assistant">): Assistant {
  const a = init.assistant;
  if (!a || a.name === "Claude")
    return { name: "Claude", where: a?.where ?? "Claude Code on this computer", claude: true };
  return { name: a.name, where: a.where, claude: false };
}
