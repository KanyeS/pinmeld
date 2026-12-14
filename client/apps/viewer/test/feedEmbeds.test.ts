import { describe, expect, it } from "vitest";
import { fillFeedEmbed } from "../src/docs/doc-view/feedEmbeds";

function placeholder(attrs: string) {
  const el = document.createElement("span");
  el.innerHTML = `<span class="doc-feed-embed" data-feed-url="https://example.com/feed.xml" ${attrs}><a href="https://example.com/feed.xml">feed</a></span>`;
  return el.firstElementChild as HTMLElement;
}

describe("![[feed:…]] in the reading view", () => {
  it("shows the feed's newest entries as text, as many as the link asks for", () => {
    const el = placeholder('data-feed-count="2"');
    fillFeedEmbed(el, {
      feed: {
        url: "https://example.com/feed.xml",
        title: "Ship log",
        link: "https://example.com/",
        items: [
          {
            title: "<b>Release</b>",
            link: "https://example.com/1",
            published: "2026-12-14T09:30:00Z",
            summary: "New feeds.",
          },
          { title: "Second", link: null, published: null, summary: "An entry without a link." },
          { title: "Third", link: "https://example.com/3", published: null, summary: null },
        ],
      },
    });
    const head = el.querySelector(".doc-feed-head a") as HTMLAnchorElement;
    expect([head.textContent, head.href, head.target, head.rel]).toEqual([
      "Ship log",
      "https://example.com/",
      "_blank",
      "noopener noreferrer",
    ]);
    const items = [...el.querySelectorAll("li")];
    expect(items).toHaveLength(2);
    // Text stays text: a title with HTML in it isn't turned into markup.
    expect(items[0]!.querySelector("a")!.textContent).toBe("<b>Release</b>");
    expect(items[0]!.querySelector("b")).toBeNull();
    expect(items[0]!.querySelector("time")!.dateTime).toBe("2026-12-14T09:30:00Z");
    expect(items[0]!.querySelector(".doc-feed-summary")!.textContent).toBe("New feeds.");
    expect(items[1]!.querySelector("a")).toBeNull();
  });

  it("uses the link's own name, and says when there's nothing yet", () => {
    const el = placeholder('data-feed-count="5" data-title="News"');
    fillFeedEmbed(el, { feed: { url: "https://example.com/feed.xml", title: "Ignored", link: null, items: [] } });
    expect(el.querySelector(".doc-feed-head a")!.textContent).toBe("News");
    expect(el.querySelector(".doc-feed-head a")!.getAttribute("href")).toBe("https://example.com/feed.xml");
    expect(el.querySelector(".doc-feed-empty")!.textContent).toBe("No entries yet.");
  });

  it("keeps the link to the feed, with why, when it can't be read", () => {
    const el = placeholder('data-feed-count="5"');
    fillFeedEmbed(el, { error: "That address isn't an RSS or Atom feed." });
    expect(el.classList.contains("doc-feed-unavailable")).toBe(true);
    expect(el.querySelector("a")!.title).toBe("Not shown: That address isn't an RSS or Atom feed.");
    expect(el.querySelector(".doc-feed")).toBeNull();
  });
});
