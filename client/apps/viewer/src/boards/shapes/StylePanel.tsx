import { cn } from "@pinmeld/ui/lib/utils";
import {
  AlignCenterHorizontal,
  AlignCenterVertical,
  AlignEndHorizontal,
  AlignEndVertical,
  AlignHorizontalDistributeCenter,
  AlignStartHorizontal,
  AlignStartVertical,
  AlignVerticalDistributeCenter,
  ArrowDown,
  ArrowDownToLine,
  ArrowUp,
  ArrowUpToLine,
  Copy,
  Group,
  Lock,
  LockOpen,
  Trash2,
  Ungroup,
} from "lucide-react";
import type { ReactNode } from "react";
import type * as Y from "yjs";
import { arrowsOf, cardsOf, LOCAL, removeArrows, removeCards, updateArrow } from "../boardModel";
import type { Arrow, Card } from "../boardTypes";
import {
  type Alignment,
  align,
  distribute,
  duplicate,
  group,
  type Layer,
  layer,
  outerGroup,
  type Placed,
  setLocked,
  ungroup,
} from "./arrange";
import {
  type Arrowhead,
  CONTAINERS,
  FILL_COLORS,
  FONT_SIZES,
  type FontName,
  type ShapeKind,
  type ShapeStyle,
  STROKE_COLORS,
  STROKE_WIDTHS,
  writeStyle,
} from "./shapeModel";
import type { Tools } from "./tools";

/** Sets style fields on drawings (and the hand-drawn arrows between cards), in one step. */
export function restyle(doc: Y.Doc, shapeIds: string[], arrowIds: string[], change: Partial<ShapeStyle>): void {
  doc.transact(() => {
    for (const id of shapeIds) {
      const map = cardsOf(doc).get(id);
      if (map?.get("type") === "shape") writeStyle(map, change);
    }
    const { stroke, strokeWidth, strokeStyle, roughness, startHead, endHead } = change;
    for (const id of arrowIds) {
      if (!arrowsOf(doc).get(id)) continue;
      const sketch = Object.fromEntries(
        Object.entries({ strokeWidth, strokeStyle, roughness, startHead, endHead }).filter(([, v]) => v !== undefined),
      );
      updateArrow(doc, id, { ...sketch, ...("stroke" in change ? { color: stroke ?? null } : null) });
    }
  }, LOCAL);
}

export interface StylePanelProps {
  doc: Y.Doc;
  tools: Tools;
  /** What's selected. */
  cards: Card[];
  arrows: Arrow[];
  /** Where the selected cards are drawn (their measured boxes on the board). */
  boxes: () => Placed[];
  select: (ids: string[]) => void;
  canEdit: boolean;
}

/**
 * Style and arrange, beside the board: for the tool in hand (the style new drawings get), or for what's selected
 * (changing it changes them, and becomes the style for the next drawing too).
 */
export function StylePanel({ doc, tools, cards, arrows, boxes, select, canEdit }: StylePanelProps) {
  if (!canEdit) return null;
  const shapes = cards.filter((c): c is Extract<Card, { type: "shape" }> => c.type === "shape");
  const sketched = arrows.filter((a) => a.sketch);
  const drawingTool = !["select", "hand", "eraser", "laser"].includes(tools.tool);
  const kinds = new Set<ShapeKind | "bound-arrow">(
    shapes.length || sketched.length
      ? [...shapes.map((s) => s.kind), ...(sketched.length ? (["bound-arrow"] as const) : [])]
      : drawingTool
        ? [tools.tool as ShapeKind]
        : [],
  );
  if (!kinds.size && !cards.length) return null;

  // What the controls show: the first selected drawing's style, else the style picked for new ones.
  const first = shapes[0];
  const shown: ShapeStyle =
    first ?? (sketched[0]?.sketch ? { ...tools.style, ...sketched[0].sketch, stroke: sketched[0].color } : tools.style);
  const set = (change: Partial<ShapeStyle>) => {
    tools.setStyle(change);
    if (shapes.length || sketched.length)
      restyle(
        doc,
        shapes.map((s) => s.id),
        sketched.map((a) => a.id),
        change,
      );
  };

  const any = (pick: (k: ShapeKind | "bound-arrow") => boolean) => [...kinds].some(pick);
  const fillable = any((k) => k !== "bound-arrow" && CONTAINERS.has(k));
  const lined = any((k) => k !== "text");
  const texty = any((k) => k === "text" || (k !== "bound-arrow" && CONTAINERS.has(k)));
  const arrowy = any((k) => k === "arrow" || k === "bound-arrow");
  const edged = any((k) => k === "rectangle" || k === "line" || k === "arrow");
  const sketchy = any((k) => k !== "text" && k !== "draw");

  const ids = cards.map((c) => c.id);
  const grouped = cards.some((c) => outerGroup(c));
  const locked = cards.length > 0 && cards.every((c) => c.locked);

  return (
    <section className="board-style-panel nodrag nowheel" aria-label="Style">
      {lined && (
        <Row label="Stroke">
          {STROKE_COLORS.map((c) => (
            <Swatch
              key={c || "ink"}
              color={c}
              active={(shown.stroke ?? "") === c}
              onClick={() => set({ stroke: c || undefined })}
            />
          ))}
          <CustomColor value={shown.stroke ?? "#1e1e1e"} onChange={(c) => set({ stroke: c })} />
        </Row>
      )}
      {texty && !lined && (
        <Row label="Colour">
          {STROKE_COLORS.map((c) => (
            <Swatch
              key={c || "ink"}
              color={c}
              active={(shown.stroke ?? "") === c}
              onClick={() => set({ stroke: c || undefined })}
            />
          ))}
          <CustomColor value={shown.stroke ?? "#1e1e1e"} onChange={(c) => set({ stroke: c })} />
        </Row>
      )}
      {fillable && (
        <>
          <Row label="Background">
            {FILL_COLORS.map((c) => (
              <Swatch key={c} color={c} active={shown.fill === c} onClick={() => set({ fill: c })} />
            ))}
            <CustomColor
              value={shown.fill === "transparent" ? "#ffffff" : shown.fill}
              onChange={(c) => set({ fill: c })}
            />
          </Row>
          {shown.fill !== "transparent" && (
            <Row label="Fill">
              <Choice
                active={shown.fillStyle === "hachure"}
                title="Hatched"
                onClick={() => set({ fillStyle: "hachure" })}
              >
                <FillIcon pattern="hachure" />
              </Choice>
              <Choice
                active={shown.fillStyle === "cross-hatch"}
                title="Cross-hatched"
                onClick={() => set({ fillStyle: "cross-hatch" })}
              >
                <FillIcon pattern="cross-hatch" />
              </Choice>
              <Choice active={shown.fillStyle === "solid"} title="Solid" onClick={() => set({ fillStyle: "solid" })}>
                <FillIcon pattern="solid" />
              </Choice>
            </Row>
          )}
        </>
      )}
      {lined && (
        <>
          <Row label="Stroke width">
            {STROKE_WIDTHS.map((w, i) => (
              <Choice
                key={w}
                active={shown.strokeWidth === w}
                title={["Thin", "Bold", "Extra bold"][i]!}
                onClick={() => set({ strokeWidth: w })}
              >
                <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
                  <line
                    x1="3"
                    y1="10"
                    x2="17"
                    y2="10"
                    stroke="currentColor"
                    strokeWidth={w * 1.25}
                    strokeLinecap="round"
                  />
                </svg>
              </Choice>
            ))}
          </Row>
          <Row label="Stroke style">
            {(["solid", "dashed", "dotted"] as const).map((s) => (
              <Choice
                key={s}
                active={shown.strokeStyle === s}
                title={s[0]!.toUpperCase() + s.slice(1)}
                onClick={() => set({ strokeStyle: s })}
              >
                <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
                  <line
                    x1="3"
                    y1="10"
                    x2="17"
                    y2="10"
                    stroke="currentColor"
                    strokeWidth="2"
                    strokeLinecap="round"
                    strokeDasharray={s === "dashed" ? "4 3" : s === "dotted" ? "0.5 3.5" : undefined}
                  />
                </svg>
              </Choice>
            ))}
          </Row>
        </>
      )}
      {sketchy && (
        <Row label="Sloppiness">
          {[0, 1, 2].map((r) => (
            <Choice
              key={r}
              active={shown.roughness === r}
              title={["Neat", "Sketchy", "Very sketchy"][r]!}
              onClick={() => set({ roughness: r })}
            >
              <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
                <path
                  d={
                    [
                      "M3 13 C7 13 13 7 17 7",
                      "M3 13 C6 12 8 8 11 10 S15 7 17 7",
                      "M3 14 C5 9 7 15 9 9 S13 13 14 7 S16 9 17 6",
                    ][r]
                  }
                  fill="none"
                  stroke="currentColor"
                  strokeWidth="1.75"
                  strokeLinecap="round"
                />
              </svg>
            </Choice>
          ))}
        </Row>
      )}
      {edged && (
        <Row label="Edges">
          <Choice active={shown.edges === "sharp"} title="Sharp" onClick={() => set({ edges: "sharp" })}>
            <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
              <path d="M4 16 V4 H16" fill="none" stroke="currentColor" strokeWidth="2" />
            </svg>
          </Choice>
          <Choice active={shown.edges === "round"} title="Round" onClick={() => set({ edges: "round" })}>
            <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
              <path d="M4 16 V10 Q4 4 10 4 H16" fill="none" stroke="currentColor" strokeWidth="2" />
            </svg>
          </Choice>
        </Row>
      )}
      {arrowy && (
        <Row label="Arrowheads">
          <HeadPicker value={shown.startHead} onChange={(h) => set({ startHead: h })} label="Start" />
          <HeadPicker value={shown.endHead} onChange={(h) => set({ endHead: h })} label="End" />
        </Row>
      )}
      {texty && (
        <>
          <Row label="Font size">
            {FONT_SIZES.map((s, i) => (
              <Choice
                key={s}
                active={shown.fontSize === s}
                title={`${["Small", "Medium", "Large", "Very large"][i]} (${s})`}
                onClick={() => set({ fontSize: s })}
              >
                <span className="text-xs font-semibold">{["S", "M", "L", "XL"][i]}</span>
              </Choice>
            ))}
          </Row>
          <Row label="Font">
            {(["sans", "mono"] as FontName[]).map((f) => (
              <Choice
                key={f}
                active={shown.font === f}
                title={{ sans: "Normal", mono: "Code" }[f]}
                onClick={() => set({ font: f })}
              >
                <span className={cn("text-xs", f === "mono" && "font-mono")}>Aa</span>
              </Choice>
            ))}
          </Row>
          <Row label="Text align">
            {(["left", "center", "right"] as const).map((a) => (
              <Choice key={a} active={shown.align === a} title={`Align ${a}`} onClick={() => set({ align: a })}>
                <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
                  {[5, 10, 15].map((y, i) => {
                    const len = i === 1 ? 8 : 13;
                    const x = a === "left" ? 3 : a === "right" ? 17 - len : 10 - len / 2;
                    return (
                      <line
                        key={y}
                        x1={x}
                        y1={y}
                        x2={x + len}
                        y2={y}
                        stroke="currentColor"
                        strokeWidth="1.75"
                        strokeLinecap="round"
                      />
                    );
                  })}
                </svg>
              </Choice>
            ))}
          </Row>
        </>
      )}
      {kinds.size > 0 && !(kinds.size === 1 && kinds.has("bound-arrow")) && (
        <Row label={`Opacity ${shown.opacity}`}>
          <input
            type="range"
            min={0}
            max={100}
            step={10}
            value={shown.opacity}
            className="w-full accent-primary"
            aria-label="Opacity"
            onChange={(e) => set({ opacity: Number(e.target.value) })}
          />
        </Row>
      )}
      {cards.length > 0 && (
        <>
          <Row label="Layers">
            {(
              [
                ["back", "Send to back (Ctrl Shift [)", <ArrowDownToLine key="b" />],
                ["backward", "Send backward (Ctrl [)", <ArrowDown key="bw" />],
                ["forward", "Bring forward (Ctrl ])", <ArrowUp key="fw" />],
                ["front", "Bring to front (Ctrl Shift ])", <ArrowUpToLine key="f" />],
              ] as [Layer, string, ReactNode][]
            ).map(([how, title, icon]) => (
              <Choice key={how} title={title} onClick={() => layer(doc, ids, how)}>
                {icon}
              </Choice>
            ))}
          </Row>
          {cards.length > 1 && (
            <Row label="Align">
              {(
                [
                  ["left", "Align left edges", <AlignStartVertical key="l" />],
                  ["center", "Centre horizontally", <AlignCenterVertical key="c" />],
                  ["right", "Align right edges", <AlignEndVertical key="r" />],
                  ["top", "Align top edges", <AlignStartHorizontal key="t" />],
                  ["middle", "Centre vertically", <AlignCenterHorizontal key="m" />],
                  ["bottom", "Align bottom edges", <AlignEndHorizontal key="b" />],
                ] as [Alignment, string, ReactNode][]
              ).map(([how, title, icon]) => (
                <Choice key={how} title={title} onClick={() => align(doc, boxes(), how)}>
                  {icon}
                </Choice>
              ))}
              {cards.length > 2 && (
                <>
                  <Choice title="Space out across" onClick={() => distribute(doc, boxes(), "x")}>
                    <AlignHorizontalDistributeCenter />
                  </Choice>
                  <Choice title="Space out down" onClick={() => distribute(doc, boxes(), "y")}>
                    <AlignVerticalDistributeCenter />
                  </Choice>
                </>
              )}
            </Row>
          )}
          <Row label="Actions">
            <Choice title="Duplicate (Ctrl D)" onClick={() => select(duplicate(doc, ids))}>
              <Copy />
            </Choice>
            {cards.length > 1 && !(grouped && new Set(cards.map((c) => outerGroup(c) ?? c.id)).size === 1) && (
              <Choice title="Group (Ctrl G)" onClick={() => group(doc, ids)}>
                <Group />
              </Choice>
            )}
            {grouped && (
              <Choice title="Ungroup (Ctrl Shift G)" onClick={() => ungroup(doc, ids)}>
                <Ungroup />
              </Choice>
            )}
            <Choice
              title={locked ? "Unlock (Ctrl Shift L)" : "Lock (Ctrl Shift L)"}
              active={locked}
              onClick={() => setLocked(doc, ids, !locked)}
            >
              {locked ? <Lock /> : <LockOpen />}
            </Choice>
            {!locked && (
              <Choice
                title="Delete"
                onClick={() => {
                  removeCards(
                    doc,
                    cards.filter((c) => !c.locked).map((c) => c.id),
                  );
                  removeArrows(
                    doc,
                    arrows.map((a) => a.id),
                  );
                }}
              >
                <Trash2 />
              </Choice>
            )}
          </Row>
        </>
      )}
    </section>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <fieldset className="board-style-row">
      <legend>{label}</legend>
      <div className="board-style-options">{children}</div>
    </fieldset>
  );
}

function Choice({
  title,
  active,
  onClick,
  children,
}: {
  title: string;
  active?: boolean;
  onClick: () => void;
  children: ReactNode;
}) {
  return (
    <button
      type="button"
      className={cn("board-style-choice", active && "active")}
      title={title}
      aria-label={title}
      aria-pressed={active}
      onClick={onClick}
    >
      {children}
    </button>
  );
}

function Swatch({ color, active, onClick }: { color: string; active: boolean; onClick: () => void }) {
  const label = color === "" ? "Ink" : color === "transparent" ? "None" : color;
  return (
    <button
      type="button"
      className={cn("board-swatch", active && "active", color === "transparent" && "board-swatch-none")}
      style={{ background: color === "" ? "var(--board-ink)" : color === "transparent" ? undefined : color }}
      title={label}
      aria-label={label}
      aria-pressed={active}
      onClick={onClick}
    />
  );
}

function CustomColor({ value, onChange }: { value: string; onChange: (color: string) => void }) {
  return (
    <label className="board-swatch board-swatch-custom" title="Another colour">
      <input
        type="color"
        value={/^#[0-9a-f]{6}$/i.test(value) ? value : "#1e1e1e"}
        aria-label="Another colour"
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  );
}

function FillIcon({ pattern }: { pattern: "hachure" | "cross-hatch" | "solid" }) {
  return (
    <svg viewBox="0 0 20 20" className="size-4" aria-hidden="true">
      <rect
        x="3"
        y="3"
        width="14"
        height="14"
        rx="2"
        fill={pattern === "solid" ? "currentColor" : "none"}
        stroke="currentColor"
        strokeWidth="1.5"
      />
      {pattern !== "solid" && (
        <path d="M3 9 L9 3 M3 15 L15 3 M7 17 L17 7 M13 17 L17 13" stroke="currentColor" strokeWidth="1" />
      )}
      {pattern === "cross-hatch" && (
        <path d="M3 11 L9 17 M3 5 L15 17 M7 3 L17 13 M13 3 L17 7" stroke="currentColor" strokeWidth="1" />
      )}
    </svg>
  );
}

const HEADS: { value: Arrowhead; label: string }[] = [
  { value: "none", label: "None" },
  { value: "arrow", label: "Arrow" },
  { value: "triangle", label: "Triangle" },
  { value: "dot", label: "Dot" },
  { value: "bar", label: "Bar" },
];

function HeadPicker({ value, onChange, label }: { value: Arrowhead; onChange: (h: Arrowhead) => void; label: string }) {
  return (
    <select
      className="board-style-select"
      value={value}
      aria-label={`${label} arrowhead`}
      title={`${label} arrowhead`}
      onChange={(e) => onChange(e.target.value as Arrowhead)}
    >
      {HEADS.map((h) => (
        <option key={h.value} value={h.value}>
          {label}: {h.label}
        </option>
      ))}
    </select>
  );
}
