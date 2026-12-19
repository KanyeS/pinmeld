import { publicOrigin } from "./host";

/**
 * The addresses [[video:…]] takes (see docMarkdown.ts), and what plays each: YouTube's and Vimeo's own players, in a frame
 * whose address is made here from the video's id and never taken from the doc; and the browser's player for a video file,
 * on the web or kept with a doc. videos.ts puts the players on the page. The server's policy for the page (ViewerApp.cs)
 * lets these frames in and no others.
 */

export interface VideoRef {
  kind: "youtube" | "vimeo" | "file";
  /** What the player loads: the frame's address, or the file's. */
  src: string;
  /** The video's page (or file), for a link to it. */
  url: string;
  /** A still to show before it plays. */
  thumb?: string;
  /** For a file kept with a doc: whose it is, for readers who load it from elsewhere (a share link's guests). */
  own?: { docId: string; videoId: string };
}

export const VIDEO_TYPES = ["video/webm", "video/mp4"];

const OWN_VIDEO = /^\/api\/docs\/([0-9a-f-]{36})\/videos\/([0-9a-f-]{36}\.(?:webm|mp4))$/i;

/** The video at an address, or null if it isn't one a doc can play: an https address, or one of a doc's own videos. */
export function videoAt(text: string): VideoRef | null {
  const address = text.trim();
  if (address.length > 2000) return null;
  const origin = publicOrigin();
  const path = origin && address.startsWith(`${origin}/`) ? address.slice(origin.length) : address;
  const own = OWN_VIDEO.exec(path);
  if (own) return { kind: "file", src: path, url: path, own: { docId: own[1]!, videoId: own[2]! } };
  let url: URL;
  try {
    url = new URL(address);
  } catch {
    return null;
  }
  if (url.protocol !== "https:" || url.username || url.password) return null;
  return youtube(url) ?? vimeo(url) ?? { kind: "file", src: url.href, url: url.href };
}

function youtube(url: URL): VideoRef | null {
  const host = url.hostname.replace(/^(www|m|music)\./, "");
  const id =
    host === "youtu.be"
      ? url.pathname.slice(1).split("/")[0]
      : host === "youtube.com" || host === "youtube-nocookie.com"
        ? (/^\/(?:shorts|embed|live|v)\/([^/]+)/.exec(url.pathname)?.[1] ??
          (url.pathname === "/watch" ? url.searchParams.get("v") : null))
        : null;
  if (!id || !/^[\w-]{11}$/.test(id)) return null;
  const start = seconds(url.searchParams.get("t") ?? url.searchParams.get("start") ?? hashTime(url));
  return {
    kind: "youtube",
    src: `https://www.youtube-nocookie.com/embed/${id}?autoplay=1&rel=0&playsinline=1${start ? `&start=${start}` : ""}`,
    url: `https://www.youtube.com/watch?v=${id}${start ? `&t=${start}s` : ""}`,
    thumb: `https://i.ytimg.com/vi/${id}/hqdefault.jpg`,
  };
}

function vimeo(url: URL): VideoRef | null {
  const host = url.hostname.replace(/^www\./, "");
  if (host !== "vimeo.com" && host !== "player.vimeo.com") return null;
  // vimeo.com/123, /123/abcdef (unlisted), /channels/x/123, /groups/x/videos/123; player.vimeo.com/video/123?h=abcdef
  const m =
    /^\/(?:video\/|channels\/[^/]+\/|groups\/[^/]+\/videos\/|showcase\/\d+\/video\/)?(\d+)(?:\/([0-9a-f]+))?\/?$/i.exec(
      url.pathname,
    );
  if (!m) return null;
  const hash = m[2] ?? url.searchParams.get("h");
  const secret = hash && /^[0-9a-f]+$/i.test(hash) ? hash : null;
  const start = seconds(hashTime(url));
  const at = start ? `#t=${start}s` : "";
  return {
    kind: "vimeo",
    // dnt: no tracking cookies.
    src: `https://player.vimeo.com/video/${m[1]}?autoplay=1&dnt=1${secret ? `&h=${secret}` : ""}${at}`,
    url: `https://vimeo.com/${m[1]}${secret ? `/${secret}` : ""}${at}`,
  };
}

const hashTime = (url: URL): string | null => /^#t=(.+)$/.exec(url.hash)?.[1] ?? null;

/** 90, 90s, 1m30s or 1h2m3s in seconds; 0 for none or anything else. */
function seconds(time: string | null): number {
  const m = time ? /^(?:(\d{1,3})h)?(?:(\d{1,4})m)?(?:(\d{1,6})s?)?$/.exec(time) : null;
  return m ? Number(m[1] ?? 0) * 3600 + Number(m[2] ?? 0) * 60 + Number(m[3] ?? 0) : 0;
}

/** What to call a video that wasn't given a name. */
export function videoName(video: VideoRef): string {
  if (video.kind === "youtube") return "YouTube video";
  if (video.kind === "vimeo") return "Vimeo video";
  const file = video.own ? "" : (new URL(video.url).pathname.split("/").pop() ?? "");
  try {
    return decodeURIComponent(file) || "Video";
  } catch {
    return file || "Video";
  }
}
