import type { FigmaDesignResponse } from "@pinmeld/api";
import { api } from "@/lib/api";

/** Frames already looked up on this page, so redrawing the doc while someone types doesn't ask again. */
const known = new Map<string, Promise<FigmaDesignResponse | null>>();

/** A frame shown in a doc or on a board; null when it isn't linked in a product the person can see. */
export function loadFigmaFrame(
  orgId: string,
  fileKey: string,
  nodeId: string,
  projectId: string | null,
): Promise<FigmaDesignResponse | null> {
  const key = `${orgId}/${projectId ?? ""}/${fileKey}/${nodeId}`;
  let found = known.get(key);
  if (!found) {
    found = api
      .get("/api/orgs/{orgId}/figma/frame", {
        params: { path: { orgId }, query: { file: fileKey, node: nodeId, projectId: projectId ?? undefined } },
      })
      .catch(() => null);
    known.set(key, found);
    // Looked up again later, in case a product Admin links the file meanwhile.
    void found.then((f) => f === null && setTimeout(() => known.delete(key), 60_000));
  }
  return found;
}

/**
 * Fills a ![[figma:…]] placeholder (reading.ts) with the frame's picture, its name and a link to it in Figma. When the
 * frame can't be shown, the link stays, with why in its title.
 */
export function fillFigmaEmbed(el: HTMLElement, frame: FigmaDesignResponse | null) {
  const link = el.querySelector<HTMLAnchorElement>("a");
  if (!frame) {
    link?.setAttribute("title", "Not shown here: no product you can see has this frame linked.");
    el.classList.add("doc-figma-unavailable");
    return;
  }
  const picture = document.createElement("a");
  picture.href = frame.frame.figmaUrl;
  picture.target = "_blank";
  picture.rel = "noopener noreferrer";
  picture.title = "Open in Figma";
  const img = document.createElement("img");
  img.src = frame.frame.imageUrl;
  img.alt = frame.frame.name;
  img.loading = "lazy";
  if (frame.frame.width > 0 && frame.frame.height > 0) {
    // Holds the frame's shape while the picture loads, so the doc doesn't jump.
    img.style.aspectRatio = `${frame.frame.width} / ${frame.frame.height}`;
  }
  picture.append(img);

  const caption = document.createElement("span");
  caption.className = "doc-figma-caption";
  const name = el.dataset.title && el.dataset.title !== "Figma frame" ? el.dataset.title : frame.frame.name;
  caption.textContent = `${name} · ${frame.fileName} · Figma`;

  el.classList.add("doc-figma-picture");
  el.replaceChildren(picture, caption);
}
