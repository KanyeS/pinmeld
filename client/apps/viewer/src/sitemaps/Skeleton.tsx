import type { SiteMapSkeleton, SkeletonBlock } from "@pinmeld/api";
import { cn } from "@pinmeld/ui/lib/utils";
import { memo } from "react";
import { type CheckCount, KIND_LABELS } from "./checklists";
import { type PageIssue, SEVERITY_COLORS } from "./siteMapModel";

/** The order boxes are drawn in, so regions sit behind what's in them. */
const LAYER: Record<string, number> = {
  landmark: 0,
  form: 1,
  text: 2,
  media: 2,
  image: 2,
  heading: 3,
  link: 4,
  field: 4,
  button: 4,
  clickable: 5,
};

/** How far down text lines go, in page pixels. */
const LINE = 22;

/**
 * A page drawn as boxes: its regions, headings, text, images, buttons, forms, fields and links, with no styles or
 * words, and its problems outlined in red (errors) or amber (warnings). <paramref name="crop"/> cuts it off at that
 * many times its width, for the diagram's cards.
 */
export const SkeletonView = memo(function SkeletonView({
  skeleton,
  issues,
  selected = null,
  crop,
  className,
  label,
  checks,
  picked = null,
  onPick,
}: {
  skeleton: SiteMapSkeleton;
  issues: PageIssue[];
  /** An issue's key: it's drawn on top and the others fade. */
  selected?: string | null;
  crop?: number;
  className?: string;
  label: string;
  /** How far the checklists on elements have got, by selector: they're marked. */
  checks?: Map<string, CheckCount>;
  /** The selector of the element whose checklist is open: outlined. */
  picked?: string | null;
  /** Makes each box with a selector clickable, to open its checklist. */
  onPick?: ((block: SkeletonBlock) => void) | undefined;
}) {
  const width = Math.max(skeleton.w, 320);
  const height = Math.max(Math.min(skeleton.h, crop ? width * crop : skeleton.h), 200);
  const blocks = skeleton.blocks
    .filter((b) => (b.r[1] ?? 0) < height)
    .sort((a, b) => (LAYER[a.k] ?? 9) - (LAYER[b.k] ?? 9));
  const marked = selected
    ? [...issues.filter((i) => i.key !== selected), ...issues.filter((i) => i.key === selected)]
    : issues;
  // Lines are thinner the smaller the drawing: a card is about 220 pixels wide, so 1 pixel there is width/220 here.
  const stroke = width / (crop ? 160 : 300);

  return (
    <svg
      viewBox={`0 0 ${width} ${height}`}
      className={cn("sitemap-skeleton", className)}
      role="img"
      aria-label={label}
      preserveAspectRatio="xMidYMin meet"
    >
      <rect x={0} y={0} width={width} height={height} className="sitemap-sk-page" />
      {blocks.map((b, i) => (
        <Block key={i} block={b} stroke={stroke} />
      ))}
      {marked.flatMap((issue) =>
        issue.elements
          .filter((e) => e.box)
          .map((e, i) => {
            const [x = 0, y = 0, w = 0, h = 0] = e.box!;
            const faded = selected !== null && issue.key !== selected;
            const on = issue.key === selected;
            return (
              <rect
                key={`${issue.key}-${i}`}
                x={x - stroke * 2}
                y={y - stroke * 2}
                width={w + stroke * 4}
                height={h + stroke * 4}
                rx={stroke * 2}
                fill={SEVERITY_COLORS[issue.severity]}
                fillOpacity={faded ? 0.05 : on ? 0.3 : 0.18}
                stroke={SEVERITY_COLORS[issue.severity]}
                strokeOpacity={faded ? 0.25 : 1}
                strokeWidth={stroke * (on ? 3 : 1.6)}
                className={cn(on && "sitemap-sk-pulse")}
              >
                <title>{issue.title}</title>
              </rect>
            );
          }),
      )}
      {checks &&
        blocks.map((b, i) => {
          const c = b.s ? checks.get(b.s) : undefined;
          if (!c) return null;
          const [x = 0, y = 0, w = 0, h = 0] = b.r;
          const all = c.done === c.total;
          const r = Math.max(stroke * 4, 6);
          return (
            <g key={`check-${i}`} className={cn("sitemap-sk-checked", all && "sitemap-sk-checked-all")}>
              <rect
                x={x - stroke}
                y={y - stroke}
                width={w + stroke * 2}
                height={h + stroke * 2}
                rx={stroke * 2}
                strokeWidth={stroke * 1.2}
                strokeDasharray={`${stroke * 3} ${stroke * 2}`}
              />
              <circle cx={x + w} cy={y} r={r} />
              <title>{`Checklist: ${c.done} of ${c.total} ticked`}</title>
            </g>
          );
        })}
      {onPick &&
        blocks.map((b, i) => {
          if (!b.s) return null;
          const [x = 0, y = 0, w = 0, h = 0] = b.r;
          return (
            <rect
              key={`pick-${i}`}
              x={x}
              y={y}
              width={w}
              height={h}
              className={cn("sitemap-sk-hit", b.s === picked && "sitemap-sk-picked")}
              strokeWidth={stroke * (b.s === picked ? 3 : 2)}
              onClick={() => onPick(b)}
            >
              <title>{`${KIND_LABELS[b.k] ?? b.k}${b.t ? `: ${b.t}` : ""}: click for its checklist`}</title>
            </rect>
          );
        })}
    </svg>
  );
});

function Block({ block, stroke }: { block: SkeletonBlock; stroke: number }) {
  const [x = 0, y = 0, w = 0, h = 0] = block.r;
  const title = block.t ? <title>{block.t}</title> : null;
  switch (block.k) {
    case "landmark":
      return (
        <rect
          x={x}
          y={y}
          width={w}
          height={h}
          className="sitemap-sk-landmark"
          strokeWidth={stroke}
          strokeDasharray={`${stroke * 4} ${stroke * 3}`}
        >
          {title}
        </rect>
      );
    case "text": {
      const lines = Math.max(1, Math.min(40, Math.floor(h / LINE)));
      return (
        <g className="sitemap-sk-text">
          {Array.from({ length: lines }, (_, i) => (
            <rect
              key={i}
              x={x}
              y={y + i * LINE + 4}
              width={i === lines - 1 && lines > 1 ? w * 0.6 : w}
              height={Math.min(10, h)}
              rx={3}
            />
          ))}
        </g>
      );
    }
    case "heading":
      return (
        <rect
          x={x}
          y={y + h * 0.15}
          width={Math.min(w, Math.max(80, (block.t?.length ?? 10) * 14))}
          height={h * 0.7}
          rx={4}
          className="sitemap-sk-heading"
        >
          {title}
        </rect>
      );
    case "image":
    case "media":
      return (
        <g className="sitemap-sk-image">
          <rect x={x} y={y} width={w} height={h} rx={4} />
          {block.k === "media" ? (
            <path
              d={`M${x + w / 2 - h / 8} ${y + h / 2 - h / 7} l${h / 4} ${h / 7} l${-h / 4} ${h / 7}z`}
              className="sitemap-sk-mark"
            />
          ) : (
            <path
              d={`M${x} ${y + h} L${x + w * 0.35} ${y + h * 0.5} L${x + w * 0.55} ${y + h * 0.75} L${x + w * 0.75} ${y + h * 0.4} L${x + w} ${y + h}z`}
              className="sitemap-sk-mark"
            />
          )}
          {title}
        </g>
      );
    case "button":
      return (
        <rect x={x} y={y} width={w} height={h} rx={Math.min(8, h / 2)} className="sitemap-sk-button">
          {title}
        </rect>
      );
    case "link":
      return (
        <rect x={x} y={y + h * 0.25} width={w} height={h * 0.5} rx={3} className="sitemap-sk-link">
          {title}
        </rect>
      );
    case "form":
      return (
        <rect
          x={x}
          y={y}
          width={w}
          height={h}
          rx={6}
          className="sitemap-sk-form"
          strokeWidth={stroke}
          strokeDasharray={`${stroke * 3} ${stroke * 2}`}
        >
          {title}
        </rect>
      );
    case "field":
      return (
        <rect x={x} y={y} width={w} height={h} rx={4} className="sitemap-sk-field" strokeWidth={stroke}>
          {title}
        </rect>
      );
    default:
      return (
        <rect
          x={x}
          y={y}
          width={w}
          height={h}
          rx={4}
          className="sitemap-sk-clickable"
          strokeWidth={stroke}
          strokeDasharray={`${stroke} ${stroke * 2}`}
        >
          {title}
        </rect>
      );
  }
}
