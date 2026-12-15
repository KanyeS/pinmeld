// Installs Pinmeld's local Claude helper for Chrome, Chromium, Brave, Edge and Firefox on Linux, macOS and Windows,
// so the extension's "Improve" button can use the Claude Code CLI signed in on this computer.
//
//   node install.cjs              install (or update)
//   node install.cjs --quiet      the same, saying nothing unless something's wrong (the plugin's SessionStart hook)
//   node install.cjs --uninstall  remove it
//
// It runs three ways: from the Claude Code plugin (claude-plugin/, its hook runs it as each session starts), from a
// copy of the repository, and inside the installers the extension's popup downloads (which put the helper's source in
// globalThis.PINMELD_HOST_SOURCE, since there's no file next to them). Plain CommonJS with no dependencies, so any
// Node.js 18 or later runs it, whatever the file is called.
//
// Browsers start helpers with a minimal PATH, so this records where node and claude are now, in a small wrapper.
// Browsers find helpers through a manifest file: in a folder of theirs on Linux and macOS, through the registry on Windows.
"use strict";
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const { homedir, platform } = require("node:os");
const { delimiter, dirname, join } = require("node:path");

const HOST_NAME = "com.pinmeld.claude";
/** The Web Store extension ID, which the manifest's "key" also gives builds from source. */
const EXTENSION_ID = process.env.PINMELD_EXTENSION_ID || "ijoiodhgbgfnjaogjhnbfibnagjcbhjg";
/** The Firefox add-on's ID (build-firefox.mjs). */
const FIREFOX_ID = process.env.PINMELD_FIREFOX_ID || "pinmeld-extension@pinmeld";

const home = homedir();
const os = platform();
const quiet = process.argv.includes("--quiet");
const say = (line) => {
  if (!quiet) console.log(line);
};

/** Linux and macOS: where each browser keeps its own folders; a helper's manifest goes in <that>/NativeMessagingHosts. */
function browserDirs() {
  if (os === "darwin") {
    const support = join(home, "Library", "Application Support");
    return ["Google/Chrome", "Google/Chrome Beta", "Chromium", "BraveSoftware/Brave-Browser", "Microsoft Edge"].map(
      (d) => join(support, d),
    );
  }
  const config = process.env.XDG_CONFIG_HOME || join(home, ".config");
  return ["google-chrome", "google-chrome-beta", "chromium", "BraveSoftware/Brave-Browser", "microsoft-edge"].map((d) =>
    join(config, d),
  );
}

/** Windows: each browser's registry key for the helper, whose default value is the manifest's path. */
const REGISTRY_KEYS = ["Google\\Chrome", "Chromium", "BraveSoftware\\Brave-Browser", "Microsoft\\Edge"].map(
  (browser) => `HKCU\\Software\\${browser}\\NativeMessagingHosts\\${HOST_NAME}`,
);
const FIREFOX_REGISTRY_KEY = `HKCU\\Software\\Mozilla\\NativeMessagingHosts\\${HOST_NAME}`;

/** Linux and macOS: Firefox's folder for helpers' manifests, and the folder that shows Firefox is installed. */
function firefoxDirs() {
  if (os === "darwin") {
    const support = join(home, "Library", "Application Support");
    return { hosts: join(support, "Mozilla", "NativeMessagingHosts"), installed: join(support, "Firefox") };
  }
  return { hosts: join(home, ".mozilla", "native-messaging-hosts"), installed: join(home, ".mozilla") };
}

function installDir() {
  if (os === "win32") return join(process.env.LOCALAPPDATA || join(home, "AppData", "Local"), "Pinmeld");
  return os === "darwin"
    ? join(home, "Library", "Application Support", "Pinmeld")
    : join(process.env.XDG_DATA_HOME || join(home, ".local", "share"), "pinmeld");
}

/**
 * Where to look for claude: PATH, then the places installers put it. A downloaded installer opened by double-click
 * gets the system's short PATH, without Homebrew's or the user's own folders.
 */
function searchPath() {
  const extra =
    os === "win32"
      ? [join(home, ".local", "bin"), join(process.env.APPDATA || "", "npm")]
      : [
          join(home, ".local", "bin"),
          join(home, ".claude", "local"),
          join(home, ".npm-global", "bin"),
          join(home, ".volta", "bin"),
          join(home, ".bun", "bin"),
          "/opt/homebrew/bin",
          "/usr/local/bin",
        ];
  return [...(process.env.PATH || "").split(delimiter), ...extra].filter(Boolean);
}

/** The first executable called `name` (on Windows, with one of PATHEXT's endings, such as claude.cmd). */
function which(name) {
  const endings = os === "win32" ? (process.env.PATHEXT || ".EXE;.CMD;.BAT").toLowerCase().split(";") : [""];
  for (const dir of searchPath()) {
    for (const ending of endings) {
      const candidate = join(dir, name + ending);
      try {
        fs.accessSync(candidate, os === "win32" ? fs.constants.F_OK : fs.constants.X_OK);
        if (fs.statSync(candidate).isFile()) return candidate;
      } catch {
        // not here
      }
    }
  }
  return null;
}

/** The helper's own source: embedded in a downloaded installer, otherwise the file next to this one. */
function hostSource() {
  if (typeof globalThis.PINMELD_HOST_SOURCE === "string") return globalThis.PINMELD_HOST_SOURCE;
  return fs.readFileSync(join(__dirname, "pinmeld-claude-host.mjs"), "utf8");
}

/** Writes a file only if it changed, so running this as each session starts costs next to nothing. */
function write(file, content, mode) {
  let same = false;
  try {
    same = fs.readFileSync(file, "utf8") === content;
  } catch {
    // new
  }
  if (!same) fs.writeFileSync(file, content);
  if (mode) fs.chmodSync(file, mode);
}

const shellQuote = (s) => `'${s.replaceAll("'", `'\\''`)}'`;

/** claude: where Claude Code is, or null without it (the helper then works only with open models). */
function shellWrapper(claude, script) {
  const dirs = [dirname(process.execPath), ...(claude ? [dirname(claude)] : []), "/usr/local/bin", "/usr/bin", "/bin"];
  const path = [...new Set(dirs)];
  return `#!/bin/sh
# Pinmeld's local Claude helper, started by the browser. Written by install.cjs; run it again to update.
export PATH=${shellQuote(path.join(":"))}
${claude ? `export PINMELD_CLAUDE=${shellQuote(claude)}\n` : ""}exec ${shellQuote(process.execPath)} ${shellQuote(script)} "$@"
`;
}

/** Windows: browsers start a .bat (or .exe) helper. Paths are quoted; Windows paths can't contain quotes. */
function batchWrapper(claude, script) {
  return [
    "@echo off",
    "rem Pinmeld's local Claude helper, started by the browser. Written by install.cjs; run it again to update.",
    `set "PATH=${dirname(process.execPath)};${claude ? `${dirname(claude)};` : ""}%PATH%"`,
    ...(claude ? [`set "PINMELD_CLAUDE=${claude}"`] : []),
    `"${process.execPath}" "${script}" %*`,
    "",
  ].join("\r\n");
}

function install() {
  // Without Claude Code it still installs: it works with an open model (Ollama and the like) until Claude Code is
  // installed and this is run again.
  const claude = which("claude");
  if (!claude) {
    say(
      "Claude Code isn't installed, so the helper will only work with an open model (set in Pinmeld's settings).\n" +
        "To use Claude, install Claude Code and sign in (https://claude.com/claude-code), then run this again.\n",
    );
  }
  const dir = installDir();
  fs.mkdirSync(dir, { recursive: true });
  const script = join(dir, "pinmeld-claude-host.mjs");
  write(script, hostSource());
  const wrapper = join(dir, os === "win32" ? "claude-host.bat" : "claude-host");
  if (os === "win32") write(wrapper, batchWrapper(claude, script));
  else write(wrapper, shellWrapper(claude, script), 0o755);

  const describe = (who) =>
    `${JSON.stringify(
      {
        name: HOST_NAME,
        description: "Pinmeld: comments and chat with Claude Code or an open model on this computer",
        path: wrapper,
        type: "stdio",
        ...who,
      },
      null,
      2,
    )}\n`;
  // Chromium browsers name the extensions that may start it by origin; Firefox by add-on ID.
  const manifest = describe({ allowed_origins: [`chrome-extension://${EXTENSION_ID}/`] });
  const firefoxManifest = describe({ allowed_extensions: [FIREFOX_ID] });

  if (os === "win32") {
    const file = join(dir, `${HOST_NAME}.json`);
    write(file, manifest);
    for (const key of REGISTRY_KEYS) execFileSync("reg", ["add", key, "/ve", "/t", "REG_SZ", "/d", file, "/f"], { stdio: "ignore" });
    const firefoxFile = join(dir, `${HOST_NAME}.firefox.json`);
    write(firefoxFile, firefoxManifest);
    execFileSync("reg", ["add", FIREFOX_REGISTRY_KEY, "/ve", "/t", "REG_SZ", "/d", firefoxFile, "/f"], { stdio: "ignore" });
    say(`Registered for Chrome, Chromium, Brave, Edge and Firefox (${dir})`);
  } else {
    // Browsers that are installed (have their folder); Chrome's anyway if none are found yet.
    const dirs = browserDirs();
    const present = dirs.filter((d) => fs.existsSync(d));
    for (const d of present.length > 0 ? present : [dirs[0]]) {
      const hosts = join(d, "NativeMessagingHosts");
      fs.mkdirSync(hosts, { recursive: true });
      write(join(hosts, `${HOST_NAME}.json`), manifest);
      say(`Registered for ${d}`);
    }
    const firefox = firefoxDirs();
    if (fs.existsSync(firefox.installed)) {
      fs.mkdirSync(firefox.hosts, { recursive: true });
      write(join(firefox.hosts, `${HOST_NAME}.json`), firefoxManifest);
      say(`Registered for Firefox (${firefox.hosts})`);
    }
  }
  say(`\nInstalled. It uses ${claude ?? "an open model"} with ${process.execPath}.`);
  say("In the Pinmeld popup, open Settings and turn on the AI assistant.");
}

function uninstall() {
  if (os === "win32") {
    for (const key of [...REGISTRY_KEYS, FIREFOX_REGISTRY_KEY]) {
      try {
        execFileSync("reg", ["delete", key, "/f"], { stdio: "ignore" });
      } catch {
        // not registered for this browser
      }
    }
  } else {
    for (const d of browserDirs()) fs.rmSync(join(d, "NativeMessagingHosts", `${HOST_NAME}.json`), { force: true });
    fs.rmSync(join(firefoxDirs().hosts, `${HOST_NAME}.json`), { force: true });
  }
  fs.rmSync(installDir(), { recursive: true, force: true });
  say("Removed Pinmeld's Claude helper.");
}

if (os !== "linux" && os !== "darwin" && os !== "win32") {
  console.error("The Claude helper installs on Linux, macOS and Windows.");
  process.exitCode = 1;
} else if (process.argv.includes("--uninstall")) {
  uninstall();
} else {
  install();
}
