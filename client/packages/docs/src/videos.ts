/**
 * Videos in docs (![[video:…]], see videoLinks.ts): reading.ts writes a placeholder with a link to the video, and this puts
 * the player in it. A file gets the browser's own player. YouTube and Vimeo get a play button first and their frame only
 * once it's pressed, so a doc full of videos opens fast and their sites don't run anything until someone wants to watch.
 *
 * The reading view is drawn again whenever anyone edits the doc. So that doesn't stop what someone is watching,
 * parkVideos moves started players aside before the new text goes in, and startVideos puts them back in their places.
 */

const NAMES: Record<string, string> = { youtube: "YouTube", vimeo: "Vimeo" };

/** Puts players in the placeholders in `root` that don't have one yet, starting with any parked from before. */
export function startVideos(root: HTMLElement): void {
  const kept = parked.get(root);
  for (const el of root.querySelectorAll<HTMLElement>(".doc-video[data-video]:not([data-done])")) {
    el.dataset.done = "";
    build(el, kept?.players.get(el.dataset.src ?? "")?.shift());
  }
  dropParked(root);
}

function build(el: HTMLElement, player: HTMLElement | undefined): void {
  const kind = el.dataset.video ?? "file";
  const link = el.querySelector("a");
  const screen = document.createElement("span");
  screen.className = `doc-video-screen doc-video-${kind}`;
  const caption = document.createElement("span");
  caption.className = "doc-video-caption";
  if (el.dataset.title) {
    const title = document.createElement("span");
    title.className = "doc-video-title";
    title.textContent = el.dataset.title;
    caption.append(title);
  }
  if (link && kind !== "file") {
    link.textContent = `Open on ${NAMES[kind]}`;
    caption.append(link);
  }
  el.replaceChildren(screen, ...(caption.childNodes.length > 0 ? [caption] : []));
  if (player) move(player, screen);
  else if (kind === "file") screen.append(filePlayer(el, screen, link));
  else screen.append(playButton(el, screen, kind));
}

function filePlayer(el: HTMLElement, screen: HTMLElement, link: HTMLAnchorElement | null): HTMLVideoElement {
  const video = document.createElement("video");
  video.controls = true;
  video.preload = "metadata";
  video.playsInline = true;
  video.setAttribute("aria-label", el.dataset.title || "Video");
  video.addEventListener("error", () => {
    const note = document.createElement("span");
    note.className = "doc-video-error";
    note.append("This video can't be played here. ");
    if (link) {
      link.textContent = "Open it";
      note.append(link);
    }
    (video.parentElement ?? screen).replaceChildren(note);
  });
  video.src = el.dataset.src ?? "";
  return video;
}

/** The still and a play button; pressing it puts the site's player in their place, playing. */
function playButton(el: HTMLElement, screen: HTMLElement, kind: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "doc-video-play";
  button.setAttribute("aria-label", `Play ${el.dataset.title || `the ${NAMES[kind]} video`}`);
  if (el.dataset.thumb) {
    const still = document.createElement("img");
    still.alt = "";
    still.loading = "lazy";
    still.referrerPolicy = "no-referrer";
    still.addEventListener("error", () => still.remove());
    still.src = el.dataset.thumb;
    button.append(still);
  }
  const icon = document.createElement("span");
  icon.className = "doc-video-icon";
  button.append(icon);
  button.addEventListener("click", () => {
    const frame = document.createElement("iframe");
    frame.title = el.dataset.title || `${NAMES[kind]} video`;
    frame.allow = "autoplay; fullscreen; picture-in-picture; encrypted-media";
    frame.allowFullscreen = true;
    // YouTube refuses to play without being told which site it's on. The origin only, never the doc's address.
    frame.referrerPolicy = "strict-origin-when-cross-origin";
    // It can open the video's page in a new tab, but never take this one somewhere else.
    frame.setAttribute(
      "sandbox",
      "allow-scripts allow-same-origin allow-presentation allow-popups allow-popups-to-escape-sandbox",
    );
    frame.src = el.dataset.src ?? "";
    screen.replaceChildren(frame);
    frame.focus();
  });
  return button;
}

/* ------------------------------------------------------------------ keeping players through a redraw */

interface Parked {
  /** Off screen, but in the page: a frame taken out of the page loses what it was doing. */
  box: HTMLElement;
  /** By what they play; a doc can have the same video twice. */
  players: Map<string, HTMLElement[]>;
}
const parked = new WeakMap<HTMLElement, Parked>();

/** Element.moveBefore: moves without reloading. Not in every browser, nor in TypeScript's types, yet. */
type Mover = { moveBefore?(node: Node, before: Node | null): void };

function move(player: HTMLElement, to: HTMLElement): void {
  const mover = to as Mover;
  if (mover.moveBefore) {
    mover.moveBefore(player, null);
    return;
  }
  const playing = player instanceof HTMLVideoElement && !player.paused;
  to.append(player);
  if (playing) void (player as HTMLVideoElement).play().catch(() => undefined);
}

/** Call before `root` is drawn again: moves the players people have started aside, for startVideos to put back. */
export function parkVideos(root: HTMLElement): void {
  for (const el of root.querySelectorAll<HTMLElement>(".doc-video[data-done]")) {
    const player = el.querySelector<HTMLElement>("iframe, video");
    if (!player) continue;
    if (player instanceof HTMLVideoElement) {
      if (player.paused && player.currentTime === 0) continue;
    } else if (!(root as Mover).moveBefore) {
      // Moved any other way, the frame would start over by itself: the play button comes back instead.
      continue;
    }
    let kept = parked.get(root);
    if (!kept) {
      const box = document.createElement("div");
      box.className = "doc-video-parked";
      box.style.cssText =
        "position:fixed;left:0;top:0;width:1px;height:1px;overflow:hidden;opacity:0;pointer-events:none";
      document.body.append(box);
      kept = { box, players: new Map() };
      parked.set(root, kept);
    }
    move(player, kept.box);
    const src = el.dataset.src ?? "";
    kept.players.set(src, [...(kept.players.get(src) ?? []), player]);
  }
}

/** Forgets parked players that have no place to go back to: their video was taken out, or the doc was closed. */
export function dropParked(root: HTMLElement): void {
  parked.get(root)?.box.remove();
  parked.delete(root);
}
