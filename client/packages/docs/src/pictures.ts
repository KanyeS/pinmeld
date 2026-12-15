/**
 * Pictures in docs. A picture is a file on the server (POST /api/docs/{id}/pictures), put in the text as
 * `![alt](/api/docs/{id}/pictures/{pictureId})`, never as a data: URL: the text is sent with every edit and kept in every
 * history entry and backup, so a photo in it would be copied over and over.
 */

/** The longest side a picture is kept at: past it, it's scaled down (a doc's column is far narrower). */
const MAX_SIDE = 2400;
/** Smaller files go up as they are, unless they're too big on screen. */
const SMALL_BYTES = 200 * 1024;

export const PICTURE_TYPES = ["image/png", "image/jpeg", "image/webp", "image/gif"];

/** A picture's address in a doc's text: the doc's id and the picture's (e.g. `0193…e1.webp`). */
export const PICTURE_URL = /\/api\/docs\/([0-9a-f-]{36})\/pictures\/([0-9a-f-]{36}\.(?:png|jpg|webp|gif))/i;

/** A data: picture in text, as pasted from somewhere that put the picture itself in the Markdown. */
export const DATA_PICTURE = /data:image\/(?:png|jpe?g|gif|webp);base64,[A-Za-z0-9+/=]+/gi;

/**
 * The picture made fit for a doc: scaled down to `MAX_SIDE` and made WebP when that's smaller, so it costs less to keep
 * and to send each time the doc is read. GIFs (which may move) and small pictures go as they are.
 */
export async function preparePicture(file: Blob): Promise<Blob> {
  if (file.type === "image/gif" || typeof OffscreenCanvas === "undefined") return file;
  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    return file; // the server says what's wrong with it
  }
  const scale = Math.min(1, MAX_SIDE / Math.max(bitmap.width, bitmap.height));
  if (scale === 1 && file.size <= SMALL_BYTES) {
    bitmap.close();
    return file;
  }
  const canvas = new OffscreenCanvas(
    Math.max(1, Math.round(bitmap.width * scale)),
    Math.max(1, Math.round(bitmap.height * scale)),
  );
  canvas.getContext("2d")?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
  bitmap.close();
  const webp = await canvas.convertToBlob({ type: "image/webp", quality: 0.85 });
  if (webp.type === "image/webp" && (webp.size < file.size || scale < 1)) return webp;
  // No WebP here (a PNG came back instead): the scaled one as PNG if it had to shrink, else the original.
  return scale < 1 ? webp : file;
}

/** A data: URL's picture as a file, or null if it isn't one a doc takes. */
export function dataUrlPicture(url: string): Blob | null {
  const match = /^data:(image\/(?:png|jpe?g|gif|webp));base64,(.*)$/is.exec(url.trim());
  if (!match) return null;
  try {
    const binary = atob(match[2]!.replace(/\s+/g, ""));
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return new Blob([bytes], { type: match[1]!.toLowerCase().replace("jpg", "jpeg") });
  } catch {
    return null;
  }
}

/** A picture's file type from its name, for pictures read from a zip. Null for anything a doc doesn't take. */
export function pictureType(name: string): string | null {
  const ext = name.split(".").pop()?.toLowerCase();
  const type = ext === "jpg" ? "image/jpeg" : `image/${ext}`;
  return PICTURE_TYPES.includes(type) ? type : null;
}

/** A name for a picture's alt text: the file's name without its type, or "picture". */
export function pictureName(name: string | undefined): string {
  const base = (name ?? "")
    .replace(/\.[^.]+$/, "")
    .replace(/[[\]\n]/g, " ")
    .trim();
  return base || "picture";
}
