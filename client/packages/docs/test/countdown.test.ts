import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { inlineLeft, startCountdowns, timeLeft } from "../src/countdown";
import { portableMarkdown } from "../src/docExport";
import { countdownAt, extractLinks } from "../src/docMarkdown";
import { renderMarkdown } from "../src/reading";

const render = (text: string, guest = false) => renderMarkdown(text, { doc: () => null, guest });

describe("countdowns: parsing", () => {
  it("takes a date, a date and time, and a zone, and writes them for new Date()", () => {
    expect(countdownAt("2027-01-31")).toEqual({ at: "2027-01-31T00:00:00", shown: "2027-01-31" });
    expect(countdownAt(" 2027-01-31 17:00 ")).toEqual({ at: "2027-01-31T17:00:00", shown: "2027-01-31 17:00" });
    expect(countdownAt("2027-01-31T17:00:30")?.at).toBe("2027-01-31T17:00:30");
    expect(countdownAt("2027-01-31 17:00 utc")).toEqual({ at: "2027-01-31T17:00:00Z", shown: "2027-01-31 17:00 UTC" });
    expect(countdownAt("2027-01-31T17:00Z")?.at).toBe("2027-01-31T17:00:00Z");
    expect(countdownAt("2027-01-31 17:00+01:00")?.at).toBe("2027-01-31T17:00:00+01:00");
    expect(countdownAt("2027-01-31 17:00 -0530")?.at).toBe("2027-01-31T17:00:00-05:30");
    expect(countdownAt("2027-01-31 17:00 +09")?.at).toBe("2027-01-31T17:00:00+09:00");
  });

  it("refuses dates and times that aren't real ones", () => {
    for (const bad of [
      "",
      "tomorrow",
      "2027-02-29",
      "2027-13-01",
      "2027-01-32",
      "2027-01-31 24:00",
      "2027-01-31 17:60",
      "2027-01-31 17:00 +15:00",
      "2027-01-31Z",
      "31/01/2027",
    ]) {
      expect(countdownAt(bad), bad).toBeNull();
    }
    expect(countdownAt("2028-02-29")).not.toBeNull();
  });

  it("is a link of its own, never to a doc, with or without !", () => {
    const [a, b] = extractLinks("![[countdown:2027-01-31 17:00|Launch]] and [[Countdown: 2027-01-31]]");
    expect([a?.countdown?.at, a?.alias, a?.embed, a?.target]).toEqual(["2027-01-31T17:00:00", "Launch", true, null]);
    expect([b?.countdown?.at, b?.embed]).toEqual(["2027-01-31T00:00:00", false]);
    expect(extractLinks("![[countdown:soon]]")).toEqual([]);
  });
});

describe("countdowns: in the reading view", () => {
  it("is the date as text, for everyone, until it's started", () => {
    const block = render("![[countdown:2027-01-31 17:00 UTC|Launch <b>]]");
    expect(block).toContain(
      '<span class="doc-countdown doc-countdown-block" data-countdown-at="2027-01-31T17:00:00Z" data-title="Launch &lt;b&gt;">Launch &lt;b&gt;: 2027-01-31 17:00 UTC</span>',
    );
    expect(render("[[countdown:2027-01-31]]", true)).toContain(
      '<span class="doc-countdown" data-countdown-at="2027-01-31T00:00:00" data-date-only>Countdown to 2027-01-31</span>',
    );
  });

  it("exports as the date", () => {
    const context = {
      doc: () => null,
      comment: () => ({ label: "", url: "" }),
      task: () => null,
      person: () => undefined,
    };
    expect(portableMarkdown("Ships ![[countdown:2027-01-31 17:00|Launch]].", context as never)).toBe(
      "Ships Launch: 2027-01-31 17:00.",
    );
  });
});

describe("countdowns: ticking", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2027-01-28T12:00:00Z"));
  });
  afterEach(() => {
    vi.useRealTimers();
    document.body.replaceChildren();
  });

  it("splits the time left, and never goes below zero", () => {
    expect(timeLeft((3 * 86_400 + 4 * 3_600 + 12 * 60 + 9) * 1000)).toEqual({
      days: 3,
      hours: 4,
      minutes: 12,
      seconds: 9,
    });
    expect(timeLeft(-5000)).toEqual({ days: 0, hours: 0, minutes: 0, seconds: 0 });
    expect(inlineLeft(1500)).toBe("00:00:02");
    expect(inlineLeft(86_400_000 + 61_000)).toBe("1d 00:01:01");
  });

  it("ticks every second, says when it has ended, and stops when it's gone from the page", () => {
    document.body.innerHTML = render(
      "![[countdown:2027-01-31 17:00 UTC|Launch]]\n\nShips [[countdown:2027-01-28 12:00:03 UTC|Beta]] soon",
    );
    startCountdowns(document.body);
    const box = document.querySelector<HTMLElement>(".doc-countdown-block")!;
    const line = document.querySelector<HTMLElement>(".doc-countdown:not(.doc-countdown-block)")!;
    const values = () => [...box.querySelectorAll(".doc-countdown-value")].map((v) => v.textContent);
    expect(box.getAttribute("role")).toBe("timer");
    expect(box.querySelector(".doc-countdown-title")?.textContent).toBe("Launch");
    expect(values()).toEqual(["3", "05", "00", "00"]);
    expect(line.textContent).toBe("Beta in 00:00:03");

    // Each tick lands just after the second turns over.
    vi.advanceTimersByTime(1005);
    expect(values()).toEqual(["3", "04", "59", "59"]);
    expect(line.textContent).toBe("Beta in 00:00:02");

    vi.advanceTimersByTime(3000);
    expect(line.textContent).toBe("Beta has ended");
    expect(line.classList.contains("doc-countdown-ended")).toBe(true);

    // Started again on the same page (a redraw): the ones already ticking aren't built twice.
    startCountdowns(document.body);
    expect(box.querySelectorAll(".doc-countdown-units")).toHaveLength(1);

    document.body.replaceChildren();
    vi.advanceTimersByTime(1000);
    expect(vi.getTimerCount()).toBe(0);
  });
});
