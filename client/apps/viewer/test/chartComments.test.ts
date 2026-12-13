import { describe, expect, it } from "vitest";
import { type MetricComment, pinsOf, threadsOf } from "../src/metrics/ChartComments";

const comment = (id: string, over: Partial<MetricComment> = {}): MetricComment => ({
  id,
  time: "2024-05-02T10:00:00Z",
  series: "Visits",
  parentId: null,
  text: `Comment ${id}`,
  author: { id: "u1", displayName: "Ada" },
  createdAt: "2024-05-03T00:00:00Z",
  updatedAt: null,
  resolvedAt: null,
  canEdit: false,
  canDelete: false,
  ...over,
});

describe("comments on charts", () => {
  it("groups replies under the comment they answer, and draws a dot a thread", () => {
    const list = [
      comment("a"),
      comment("b", { parentId: "a", text: "Yes" }),
      comment("c", { series: null, time: "2024-05-04T00:00:00Z", resolvedAt: "2024-05-05T00:00:00Z" }),
      comment("d", { parentId: "a" }),
    ];
    expect(threadsOf(list).map((t) => [t.root.id, t.replies.map((r) => r.id)])).toEqual([
      ["a", ["b", "d"]],
      ["c", []],
    ]);
    expect(pinsOf(list)).toEqual([
      {
        id: "a",
        time: Date.parse("2024-05-02T10:00:00Z"),
        series: "Visits",
        count: 3,
        resolved: false,
        preview: "Ada: Comment a (+2)",
      },
      {
        id: "c",
        time: Date.parse("2024-05-04T00:00:00Z"),
        series: null,
        count: 1,
        resolved: true,
        preview: "Ada: Comment c",
      },
    ]);
  });
});
