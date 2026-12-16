import { describe, expect, it } from "vitest";
import { captionHtml, chapterList, vttTime, webVtt } from "../src/captions";

describe("captions", () => {
  it("writes WebVTT in time order, with chapters marked", () => {
    expect(vttTime(83.5)).toBe("00:01:23.500");
    expect(vttTime(3723.004)).toBe("01:02:03.004");
    const captions = [
      { at: 5, until: 9, text: "Settings: the save button", chapter: false },
      { at: 0, until: 2, text: "Home", chapter: true },
      { at: 9, text: "Then --> profile\n\nand more", chapter: false },
    ];
    expect(webVtt(captions)).toBe(
      "WEBVTT\n\n00:00:00.000 --> 00:00:02.000\nChapter: Home\n\n00:00:05.000 --> 00:00:09.000\nSettings: the save button\n\n00:00:09.000 --> 00:00:11.000\nThen -> profile\nand more\n",
    );
    expect(chapterList(captions)).toEqual(["0:00 Home"]);
  });

  it("draws the caption's text as text, not HTML", () => {
    const html = captionHtml('<img src=x onerror="alert(1)"> & more');
    expect(html).toContain("&lt;img src=x onerror=&quot;alert(1)&quot;&gt; &amp; more");
    expect(html).not.toContain("<img");
  });
});
