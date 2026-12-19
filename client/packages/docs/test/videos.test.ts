import { afterEach, describe, expect, it } from "vitest";
import { type ExportContext, portableMarkdown } from "../src/docExport";
import { extractLinks, parseLink } from "../src/docMarkdown";
import { publicOrigin } from "../src/host";
import { renderMarkdown } from "../src/reading";
import { videoAt } from "../src/videoLinks";
import { dropParked, parkVideos, startVideos } from "../src/videos";

const OWN = "/api/docs/0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b/videos/0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a6c.webm";
const YT = "https://www.youtube-nocookie.com/embed/aqz-KE-bpKQ?autoplay=1&rel=0&playsinline=1";
const resolver = { doc: () => null };

afterEach(() => {
  document.body.replaceChildren();
});

describe("video addresses", () => {
  it.each([
    ["https://www.youtube.com/watch?v=aqz-KE-bpKQ", YT],
    ["https://www.youtube.com/watch?list=x&v=aqz-KE-bpKQ&t=1m30s", `${YT}&start=90`],
    ["https://youtu.be/aqz-KE-bpKQ?si=abc&t=42", `${YT}&start=42`],
    ["https://m.youtube.com/shorts/aqz-KE-bpKQ", YT],
    ["https://www.youtube.com/live/aqz-KE-bpKQ", YT],
    ["https://www.youtube.com/embed/aqz-KE-bpKQ?start=5", `${YT}&start=5`],
  ])("plays %s with YouTube's player", (address, src) => {
    expect(videoAt(address)).toMatchObject({ kind: "youtube", src });
  });

  it.each([
    ["https://vimeo.com/76979871", "76979871?autoplay=1&dnt=1"],
    ["https://vimeo.com/76979871/ab12cd34ef#t=30s", "76979871?autoplay=1&dnt=1&h=ab12cd34ef#t=30s"],
    ["https://player.vimeo.com/video/76979871?h=ab12", "76979871?autoplay=1&dnt=1&h=ab12"],
    ["https://vimeo.com/channels/staffpicks/76979871", "76979871?autoplay=1&dnt=1"],
  ])("plays %s with Vimeo's player", (address, rest) => {
    expect(videoAt(address)).toMatchObject({ kind: "vimeo", src: `https://player.vimeo.com/video/${rest}` });
  });

  it("plays any other https address as a file, and a doc's own", () => {
    expect(videoAt("https://example.com/a%20b.mp4#t=5")).toMatchObject({
      kind: "file",
      src: "https://example.com/a%20b.mp4#t=5",
    });
    expect(videoAt(OWN)).toMatchObject({ kind: "file", src: OWN, own: expect.anything() });
    expect(videoAt(publicOrigin() + OWN)).toMatchObject({ kind: "file", src: OWN, own: expect.anything() });
    // Not the sites they look like: files, never their frames.
    expect(videoAt("https://youtube.com.evil.example/watch?v=aqz-KE-bpKQ")?.kind).toBe("file");
    expect(videoAt('https://youtu.be/"onload=x')?.kind).toBe("file");
  });

  it.each(["http://example.com/a.mp4", "javascript:alert(1)", "data:video/mp4;base64,AA", "/api/me", "a.mp4", ""])(
    "takes no %s",
    (address) => {
      expect(videoAt(address)).toBeNull();
    },
  );
});

describe("[[video:…]]", () => {
  it("is never a link to a doc", () => {
    expect(extractLinks(`![[video:https://youtu.be/aqz-KE-bpKQ|Demo]]`)[0]).toMatchObject({
      target: null,
      alias: "Demo",
    });
    expect(parseLink("video:nope", true, 0, 0)).toBeNull();
  });

  it("is a placeholder when embedded, a link without the !, and loads a guest's through their link", () => {
    const embedded = renderMarkdown(`![[video:https://youtu.be/aqz-KE-bpKQ|A "demo"]]`, resolver);
    expect(embedded).toContain('data-video="youtube"');
    expect(embedded).toContain('data-title="A &quot;demo&quot;"');
    const link = renderMarkdown("[[video:https://example.com/demo.mp4]]", resolver);
    expect(link).toContain('<a class="doc-video-link" href="https://example.com/demo.mp4"');
    expect(link).toContain(">demo.mp4</a>");
    expect(link).not.toContain("data-video");
    const shared = renderMarkdown(`![[video:${OWN}]]`, {
      ...resolver,
      guest: true,
      video: (_doc, id) => `/api/public/shares/tok/videos/${id}`,
    });
    expect(shared).toContain('data-src="/api/public/shares/tok/videos/0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a6c.webm"');
    expect(shared).not.toContain("/api/docs/");
  });

  it("exports as a link, a doc's own by its full address", () => {
    const context: ExportContext = {
      doc: () => null,
      comment: (id) => ({ label: id, url: id }),
      task: () => null,
      person: () => undefined,
    };
    expect(portableMarkdown(`![[video:${OWN}|Demo]]`, context)).toBe(`Video: [Demo](${publicOrigin()}${OWN})`);
    expect(portableMarkdown("[[video:https://vimeo.com/76979871]]", context)).toBe(
      "[Vimeo video](https://vimeo.com/76979871)",
    );
  });
});

describe("players", () => {
  const draw = (root: HTMLElement, text: string) => {
    root.innerHTML = renderMarkdown(text, resolver);
    startVideos(root);
  };
  const page = (text: string) => {
    const root = document.createElement("div");
    document.body.append(root);
    draw(root, text);
    return root;
  };

  it("loads YouTube's frame only once play is pressed", () => {
    const root = page("![[video:https://youtu.be/aqz-KE-bpKQ|Demo]]");
    expect(root.querySelector("iframe")).toBeNull();
    root.querySelector<HTMLButtonElement>("button[aria-label='Play Demo']")!.click();
    const frame = root.querySelector("iframe")!;
    expect(frame.getAttribute("src")).toBe(YT);
    expect(frame.getAttribute("sandbox")).not.toContain("top-navigation");
    expect(root.querySelector("a")?.textContent).toBe("Open on YouTube");
  });

  it("gives a file the browser's player, and a link when it can't be played", () => {
    const root = page("![[video:https://example.com/demo.mp4]]");
    const video = root.querySelector("video")!;
    expect([video.controls, video.getAttribute("src")]).toEqual([true, "https://example.com/demo.mp4"]);
    video.dispatchEvent(new Event("error"));
    expect(root.textContent).toContain("can't be played here. Open it");
    expect(root.querySelector("a")?.getAttribute("href")).toBe("https://example.com/demo.mp4");
  });

  it("keeps a video that's being watched when the doc is drawn again, and drops one that was taken out", () => {
    const root = page("![[video:https://example.com/a.mp4]]");
    const video = root.querySelector("video")!;
    Object.defineProperty(video, "currentTime", { value: 12 });
    parkVideos(root);
    draw(root, "New first line\n\n![[video:https://example.com/a.mp4]]");
    expect(root.querySelector("video")).toBe(video);

    parkVideos(root);
    draw(root, "All gone");
    expect(video.isConnected).toBe(false);
    expect(document.querySelector(".doc-video-parked")).toBeNull();

    // One nobody has started is simply made again.
    draw(root, "![[video:https://example.com/a.mp4]]");
    parkVideos(root);
    expect(document.querySelector(".doc-video-parked")).toBeNull();
    dropParked(root);
  });
});
