import { PICTURE_TYPES } from "@pinmeld/docs/pictures";
import { VIDEO_TYPES } from "@pinmeld/docs/videoLinks";

/** As the server allows (it checks too). */
const MAX_PICTURE_BYTES = 10 * 1024 * 1024;
const MAX_VIDEO_BYTES = 100 * 1024 * 1024;

/** Keeps a picture in the doc (see @pinmeld/docs/pictures). Returns its address, for `![alt](url)`. */
export async function uploadDocPicture(docId: string, picture: Blob): Promise<string> {
  if (!PICTURE_TYPES.includes(picture.type)) throw new Error("only PNG, JPEG, WebP and GIF pictures can go in a doc");
  if (picture.size > MAX_PICTURE_BYTES) throw new Error("it's over 10 MB");
  return upload(`/api/docs/${docId}/pictures`, picture);
}

/** Keeps a video in the doc. Returns its address, for `![[video:url]]`. */
export async function uploadDocVideo(docId: string, video: Blob): Promise<string> {
  if (!VIDEO_TYPES.includes(video.type)) throw new Error("only MP4 and WebM videos can go in a doc");
  if (video.size > MAX_VIDEO_BYTES) throw new Error("it's over 100 MB");
  return upload(`/api/docs/${docId}/videos`, video);
}

async function upload(path: string, file: Blob): Promise<string> {
  const response = await fetch(path, {
    method: "POST",
    credentials: "same-origin",
    headers: { "Content-Type": file.type, "X-Pinmeld-Csrf": "1" },
    body: file,
  });
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { title?: string; detail?: string } | null;
    throw new Error(problem?.detail ?? problem?.title ?? `the upload failed (${response.status})`);
  }
  return ((await response.json()) as { url: string }).url;
}
