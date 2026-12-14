// The launcher: choose a Pinmeld server, add one, or remove one, all from the keyboard.
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";

interface Server {
  id: string;
  origin: string;
  name: string;
  /** Its pages may chat with Claude Code on this computer. */
  claude: boolean;
}

const list = document.getElementById("servers") as HTMLDivElement;
const empty = document.getElementById("empty") as HTMLParagraphElement;
const form = document.getElementById("add") as HTMLFormElement;
const address = document.getElementById("address") as HTMLInputElement;
const error = document.getElementById("error") as HTMLParagraphElement;
const isMac = navigator.platform.startsWith("Mac");
(document.getElementById("mod-n") as HTMLElement).textContent = isMac ? "⌘N" : "Ctrl N";

/** A link to a server that hasn't been added, waiting for the person to decide. */
interface PendingLink {
  origin: string;
  path: string;
}

const linkSection = document.getElementById("link") as HTMLElement;
const linkOrigin = document.getElementById("link-origin") as HTMLElement;
const linkAdd = document.getElementById("link-add") as HTMLButtonElement;
const linkCancel = document.getElementById("link-cancel") as HTMLButtonElement;
let pending: PendingLink | null = null;

let servers: Server[] = [];
let selected = 0;

function render(): void {
  list.replaceChildren(
    ...servers.map((server, i) => {
      const item = document.createElement("div");
      item.role = "option";
      item.id = `server-${server.id}`;
      item.setAttribute("aria-selected", String(i === selected));
      const name = document.createElement("span");
      name.textContent = server.name;
      const origin = document.createElement("small");
      origin.textContent = server.origin;
      item.append(name, origin);
      if (server.claude) {
        // Turned off from the keyboard (C) or here.
        const claude = document.createElement("button");
        claude.type = "button";
        claude.className = "claude-on";
        claude.textContent = "Claude on";
        claude.title = `Stop ${server.name} using Claude Code on this computer`;
        claude.addEventListener("click", (event) => {
          event.stopPropagation();
          void setClaude(server, false);
        });
        item.append(claude);
      }
      item.addEventListener("click", () => {
        selected = i;
        void open();
      });
      return item;
    }),
  );
  const current = servers[selected];
  list.setAttribute("aria-activedescendant", current ? `server-${current.id}` : "");
  empty.hidden = servers.length > 0;
}

async function load(): Promise<void> {
  servers = await invoke<Server[]>("list_servers");
  selected = Math.min(selected, Math.max(0, servers.length - 1));
  render();
  (servers.length ? list : address).focus();
}

async function open(path?: string): Promise<void> {
  const server = servers[selected];
  if (server) await invoke("open_server", { id: server.id, path }).catch(showError);
}

/** Adds a server (checked by the app) and opens it, at `path` if given. */
async function addAndOpen(addressText: string, path?: string): Promise<void> {
  const server = await invoke<Server>("add_server", { address: addressText });
  await load();
  selected = servers.findIndex((s) => s.id === server.id);
  await open(path);
}

async function showPendingLink(): Promise<void> {
  pending = await invoke<PendingLink | null>("take_pending_link");
  linkSection.hidden = !pending;
  if (!pending) return;
  linkOrigin.textContent = pending.origin;
  error.textContent = "";
  linkAdd.focus();
}

linkAdd.addEventListener("click", async () => {
  if (!pending) return;
  linkAdd.disabled = true;
  try {
    await addAndOpen(pending.origin, pending.path);
    pending = null;
    linkSection.hidden = true;
  } catch (e) {
    showError(e);
  } finally {
    linkAdd.disabled = false;
  }
});

linkCancel.addEventListener("click", () => {
  pending = null;
  linkSection.hidden = true;
  (servers.length ? list : address).focus();
});

/* ---------------------------------------------------------------- Claude: a server's page asked to use it */

const claudeSection = document.getElementById("claude") as HTMLElement;
const claudeServer = document.getElementById("claude-server") as HTMLElement;
const claudeAllow = document.getElementById("claude-allow") as HTMLButtonElement;
const claudeDeny = document.getElementById("claude-deny") as HTMLButtonElement;
let claudeAsking: Server | null = null;

async function setClaude(server: Server, allowed: boolean): Promise<void> {
  await invoke("set_claude", { id: server.id, allowed }).catch(showError);
  await load();
}

async function showClaudeRequest(): Promise<void> {
  claudeAsking = await invoke<Server | null>("take_claude_request");
  claudeSection.hidden = !claudeAsking;
  if (!claudeAsking) return;
  claudeServer.textContent = claudeAsking.name;
  error.textContent = "";
  claudeAllow.focus();
}

claudeAllow.addEventListener("click", async () => {
  if (!claudeAsking) return;
  await setClaude(claudeAsking, true);
  claudeAsking = null;
  claudeSection.hidden = true;
});

claudeDeny.addEventListener("click", () => {
  claudeAsking = null;
  claudeSection.hidden = true;
  (servers.length ? list : address).focus();
});

function showError(e: unknown): void {
  error.textContent = String(e);
}

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  error.textContent = "";
  const button = form.querySelector("button") as HTMLButtonElement;
  button.disabled = true;
  try {
    await addAndOpen(address.value);
    address.value = "";
  } catch (e) {
    showError(e);
  } finally {
    button.disabled = false;
  }
});

list.addEventListener("keydown", async (event) => {
  if (event.key === "ArrowDown" || event.key === "j") selected = Math.min(selected + 1, servers.length - 1);
  else if (event.key === "ArrowUp" || event.key === "k") selected = Math.max(selected - 1, 0);
  else if (event.key === "Home") selected = 0;
  else if (event.key === "End") selected = servers.length - 1;
  else if (event.key === "Enter") return void open();
  else if (event.key === "c") {
    const server = servers[selected];
    if (server) await setClaude(server, !server.claude);
    return;
  } else if (event.key === "Delete" || event.key === "Backspace") {
    const server = servers[selected];
    if (server && confirmRemove(server)) {
      await invoke("remove_server", { id: server.id }).catch(showError);
      await load();
    }
    return;
  } else return;
  event.preventDefault();
  render();
});

/** Asks inline, without a blocking dialog: press Delete again within 3 seconds. */
let pendingRemove: { id: string; until: number } | null = null;
function confirmRemove(server: Server): boolean {
  if (pendingRemove?.id === server.id && Date.now() < pendingRemove.until) {
    pendingRemove = null;
    error.textContent = "";
    return true;
  }
  pendingRemove = { id: server.id, until: Date.now() + 3000 };
  error.textContent = `Press Delete again to remove ${server.name} and sign out of it.`;
  return false;
}

document.addEventListener("keydown", (event) => {
  if ((isMac ? event.metaKey : event.ctrlKey) && event.key.toLowerCase() === "n") {
    event.preventDefault();
    address.focus();
  } else if (event.key === "Escape" && pending) {
    linkCancel.click();
  } else if (event.key === "Escape" && claudeAsking) {
    claudeDeny.click();
  } else if (event.key === "Escape" && document.activeElement === address && servers.length) {
    list.focus();
  }
});

void load().then(showPendingLink).then(showClaudeRequest);
void listen("pinmeld://pending-link", () => void showPendingLink());
void listen("pinmeld://claude-request", () => void showClaudeRequest());
