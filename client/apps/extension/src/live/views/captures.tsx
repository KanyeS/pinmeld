/** @jsxImportSource preact */

import { stopPropagation } from "@pinmeld/overlay";
import { useEffect, useRef, useState } from "preact/hooks";
import { loadScreenshot, paint } from "../page-io";

/** A comment's screenshot and recording, and the screenshot full size. */

/** A comment's screenshot on a canvas; removed if it can't be loaded. Click to see it full size. */
export function Screenshot({ annotationId, lightboxParent }: { annotationId: string; lightboxParent: ParentNode }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const [missing, setMissing] = useState(false);
  useEffect(() => {
    void loadScreenshot(annotationId).then((bitmap) => {
      if (!bitmap) setMissing(true);
      else if (canvas.current) paint(canvas.current, bitmap);
    });
  }, [annotationId]);
  if (missing) return null;
  const enlarge = (e: Event) => {
    e.stopPropagation();
    void loadScreenshot(annotationId).then((bitmap) => bitmap && showLightbox(lightboxParent, bitmap));
  };
  return (
    <canvas
      ref={canvas}
      className="shot"
      title="Screenshot when this was commented: click to enlarge"
      onClick={enlarge}
    />
  );
}

/**
 * "Play recording", then the recording in a frame: an extension page (player.html), so the page's content policy can't
 * block it and the page can't read it.
 */
export function Recording({ annotationId }: { annotationId: string }) {
  const [playing, setPlaying] = useState(false);
  if (!playing) {
    return (
      <button
        type="button"
        className="link"
        onClick={(e) => {
          e.stopPropagation();
          setPlaying(true);
        }}
      >
        ▶ Play recording
      </button>
    );
  }
  return (
    <iframe
      className="recording"
      title="Recording"
      src={chrome.runtime.getURL(`player.html?id=${encodeURIComponent(annotationId)}`)}
      allow="autoplay; fullscreen"
      allowFullScreen
      onClick={stopPropagation}
    />
  );
}

/** The screenshot full size, over everything, until clicked. */
function showLightbox(parent: ParentNode, bitmap: ImageBitmap): void {
  const canvas = document.createElement("canvas");
  canvas.className = "shot-large";
  paint(canvas, bitmap);
  const box = document.createElement("div");
  box.className = "lightbox";
  box.title = "Click to close";
  box.addEventListener("click", () => box.remove());
  box.append(canvas);
  parent.append(box);
}

/**
 * Finds an issue that already exists, by title or a pasted address or number, and links it to the comment. Searches
 * as you type; an empty box lists the open issues.
 */
