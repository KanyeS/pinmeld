import { PICTURE_TYPES } from "@pinmeld/docs/pictures";

/** As the server allows (it checks too). */
const MAX_PICTURE_BYTES = 10 * 1024 * 1024;

/** Keeps a picture in the doc (see @pinmeld/docs/pictures). Returns its address, for `![alt](url)`. */
export async function uploadDocPicture(docId: string, picture: Blob): Promise<string> {
  if (!PICTURE_TYPES.includes(picture.type)) throw new Error("only PNG, JPEG, WebP and GIF pictures can go in a doc");
  if (picture.size > MAX_PICTURE_BYTES) throw new Error("it's over 10 MB");
  const response = await fetch(`/api/docs/${docId}/pictures`, {
    method: "POST",
    credentials: "same-origin",
    headers: { "Content-Type": picture.type, "X-Pinmeld-Csrf": "1" },
    body: picture,
  });
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { title?: string; detail?: string } | null;
    throw new Error(problem?.detail ?? problem?.title ?? `the upload failed (${response.status})`);
  }
  return ((await response.json()) as { url: string }).url;
}
