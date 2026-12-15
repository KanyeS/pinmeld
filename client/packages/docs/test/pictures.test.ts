import { describe, expect, it } from "vitest";
import { type ExportContext, portableMarkdown } from "../src/docExport";
import { publicOrigin } from "../src/host";
import { DATA_PICTURE, dataUrlPicture, PICTURE_URL, pictureName, pictureType } from "../src/pictures";
import { renderMarkdown } from "../src/reading";

const DOC = "0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b";
const PICTURE = "0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a6c.webp";
const URL_IN_DOC = `/api/docs/${DOC}/pictures/${PICTURE}`;

describe("pictures in docs", () => {
  it("finds data: pictures in pasted Markdown and reads them as files", async () => {
    const text = "Look ![a](data:image/png;base64,iVBORw0KGgo=) and ![b](data:image/svg+xml;base64,PHN2Zz4=) done";
    const found = [...text.matchAll(DATA_PICTURE)].map((m) => m[0]);
    expect(found).toEqual(["data:image/png;base64,iVBORw0KGgo="]);
    const blob = dataUrlPicture(found[0]!)!;
    expect(blob.type).toBe("image/png");
    expect([...new Uint8Array(await blob.arrayBuffer())]).toEqual([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    expect(dataUrlPicture("data:image/jpg;base64,/9g=")?.type).toBe("image/jpeg");
    expect(dataUrlPicture("data:text/html;base64,PGI+")).toBeNull();
  });

  it("knows the types and names a doc takes", () => {
    expect(pictureType("a/b/logo.PNG")).toBe("image/png");
    expect(pictureType("photo.jpg")).toBe("image/jpeg");
    expect(pictureType("icon.svg")).toBeNull();
    expect(pictureName("Screenshot [1].png")).toBe("Screenshot  1");
    expect(pictureName(undefined)).toBe("picture");
    expect(PICTURE_URL.exec(URL_IN_DOC)?.slice(1)).toEqual([DOC, PICTURE]);
  });

  it("loads a doc's own pictures from elsewhere when told to (a share link)", () => {
    const text = `![Plan](${URL_IN_DOC}) ![Logo](https://example.com/logo.png)`;
    const shared = renderMarkdown(text, {
      doc: () => null,
      guest: true,
      picture: (_doc, id) => `/api/public/shares/tok/pictures/${id}`,
    });
    expect(shared).toContain(`src="/api/public/shares/tok/pictures/${PICTURE}"`);
    expect(shared).toContain('src="https://example.com/logo.png"');
    expect(renderMarkdown(text, { doc: () => null })).toContain(`src="${URL_IN_DOC}"`);
  });

  it("gives exported Markdown the pictures' full address, but not in code", () => {
    const context: ExportContext = {
      doc: () => null,
      comment: (id) => ({ label: id, url: id }),
      task: () => null,
      person: () => undefined,
    };
    const out = portableMarkdown(`![Plan](${URL_IN_DOC})\n\n\`![x](${URL_IN_DOC})\``, context);
    expect(out).toBe(`![Plan](${publicOrigin()}${URL_IN_DOC})\n\n\`![x](${URL_IN_DOC})\``);
  });
});
