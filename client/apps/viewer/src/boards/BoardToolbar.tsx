import { Input } from "@pinmeld/ui/components/input";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Panel, useReactFlow } from "@xyflow/react";
import {
  ArrowRight,
  Circle,
  Columns3,
  Diamond,
  Eraser,
  FilePlus2,
  FileText,
  Grid3x3,
  Hand,
  Image,
  LineChart,
  Link2,
  Lock,
  LockOpen,
  MessageSquare,
  Minus,
  MousePointer2,
  Network,
  Orbit,
  Pencil,
  Redo2,
  Square,
  StickyNote,
  Type,
  Undo2,
  Wand,
  Waypoints,
} from "lucide-react";
import { type FormEvent, type ReactNode, useEffect, useMemo, useRef, useState } from "react";
import type * as Y from "yjs";
import { DocIcon } from "@/components/docIcons";
import { spaceOf } from "@/docs/links";
import { type DocTree, docsApi } from "@/lib/docsApi";
import { fuzzyScore } from "@/lib/fuzzy";
import { useMe } from "@/lib/me";
import { refreshAll } from "@/lib/query";
import { MetricEditor } from "@/metrics/MetricEditor";
import { metricQueries, RANGES, rangeName } from "@/metrics/metricsApi";
import { useBoard } from "./boardContext";
import { type addCard, setBoardRange } from "./boardModel";
import { useBoardRange } from "./boardRange";
import { addImage, addLink, asUrl } from "./media";
import type { Tool as ToolName, Tools } from "./shapes/tools";

type NewCard = Parameters<typeof addCard>[2];

export interface BoardToolbarProps {
  orgId: string;
  boardId: string;
  tree: DocTree;
  canEdit: boolean;
  /** The board's folder: new docs made from the board go there. */
  folder: string;
  onAddDoc: (docId: string, at?: { x: number; y: number }, expanded?: boolean) => void;
  onAdd: (card: NewCard) => void;
  showLinks: boolean;
  setShowLinks: (on: boolean) => void;
  showComments: boolean;
  setShowComments: (on: boolean) => void;
  undo: Y.UndoManager;
  /** Whether the board has charts (then it shows the time they cover). */
  hasCharts: boolean;
  tools: Tools;
  /** Show the board as a graph, a dot per card (see BoardGraph); spread the cards out the way it lays them out. */
  graph: { show: () => void; spreadOut: () => void };
  /** Shown under the toolbar: the style panel. */
  children?: ReactNode;
}

/** The drawing tools, in the order their number keys go. */
const DRAW_TOOLS: { tool: ToolName; title: string; icon: ReactNode }[] = [
  { tool: "select", title: "Select (V or 1)", icon: <MousePointer2 /> },
  { tool: "hand", title: "Move the board (H)", icon: <Hand /> },
  { tool: "rectangle", title: "Rectangle (R or 2)", icon: <Square /> },
  { tool: "diamond", title: "Diamond (D or 3)", icon: <Diamond /> },
  { tool: "ellipse", title: "Ellipse (O or 4)", icon: <Circle /> },
  { tool: "arrow", title: "Arrow (A or 5): from card to card to tie them", icon: <ArrowRight /> },
  { tool: "line", title: "Line (L or 6)", icon: <Minus /> },
  { tool: "draw", title: "Draw (P or 7)", icon: <Pencil /> },
  { tool: "text", title: "Text (T or 8)", icon: <Type /> },
  { tool: "eraser", title: "Eraser (E or 0)", icon: <Eraser /> },
  { tool: "laser", title: "Laser pointer (K)", icon: <Wand /> },
];

type Popup = "doc" | "link" | "chart" | null;

/** Add notes, docs, columns, links and pictures; show or hide the arrows for links and comments; undo and redo. */
export function BoardToolbar(props: BoardToolbarProps) {
  const { canEdit, onAdd, undo, tools } = props;
  const [popup, setPopup] = useState<Popup>(null);
  const [error, setError] = useState<string | null>(null);
  const file = useRef<HTMLInputElement>(null);
  const { doc, boardId } = useBoard();
  const { me } = useMe();
  const range = useBoardRange(doc);
  const flow = useReactFlow();
  const [, setStacks] = useState(0);

  // Undo and redo buttons follow what there is to undo.
  useEffect(() => {
    const bump = () => setStacks((n) => n + 1);
    undo.on("stack-item-added", bump);
    undo.on("stack-item-popped", bump);
    undo.on("stack-cleared", bump);
    return () => {
      undo.off("stack-item-added", bump);
      undo.off("stack-item-popped", bump);
      undo.off("stack-cleared", bump);
    };
  }, [undo]);

  const centre = () => {
    const { x, y, zoom } = flow.getViewport();
    const box = document.querySelector(".board-canvas")?.getBoundingClientRect();
    return { x: (-x + (box?.width ?? 800) / 2) / zoom - 130, y: (-y + (box?.height ?? 600) / 2) / zoom - 100 };
  };

  const run = (work: Promise<unknown>) =>
    work.then(
      () => setError(null),
      (e: unknown) => setError(e instanceof Error ? e.message : String(e)),
    );

  return (
    <Panel position="top-left" className="board-toolbar-wrap">
      <div className="board-toolbar">
        {canEdit && (
          <>
            <span className="contents" data-tour="board-draw">
              {DRAW_TOOLS.map((t) => (
                <Tool key={t.tool} title={t.title} active={tools.tool === t.tool} onClick={() => tools.setTool(t.tool)}>
                  {t.icon}
                </Tool>
              ))}
              <Tool
                title={tools.keepTool ? "Keep the tool after drawing: on (Q)" : "Keep the tool after drawing: off (Q)"}
                active={tools.keepTool}
                onClick={() => tools.setKeepTool(!tools.keepTool)}
              >
                {tools.keepTool ? <Lock /> : <LockOpen />}
              </Tool>
              <Tool title="Snap to grid (Ctrl ')" active={tools.grid} onClick={() => tools.setGrid(!tools.grid)}>
                <Grid3x3 />
              </Tool>
            </span>
            <span className="board-toolbar-gap" />
            <span className="contents" data-tour="board-add">
              <Tool title="Note (or double-click the board)" onClick={() => onAdd({ type: "note" })}>
                <StickyNote />
              </Tool>
              <Tool title="Add a doc" active={popup === "doc"} onClick={() => setPopup(popup === "doc" ? null : "doc")}>
                <FileText />
              </Tool>
              <Tool title="Column" onClick={() => onAdd({ type: "column", title: "Column" })}>
                <Columns3 />
              </Tool>
              <Tool
                title="Link to a web page"
                active={popup === "link"}
                onClick={() => setPopup(popup === "link" ? null : "link")}
              >
                <Link2 />
              </Tool>
              <Tool title="Picture" onClick={() => file.current?.click()}>
                <Image />
              </Tool>
              {me.features.dataSources && (
                <Tool
                  title="Chart from a data source"
                  active={popup === "chart"}
                  onClick={() => setPopup(popup === "chart" ? null : "chart")}
                >
                  <LineChart />
                </Tool>
              )}
            </span>
            <input
              ref={file}
              type="file"
              accept="image/png,image/jpeg,image/webp,image/gif"
              className="hidden"
              onChange={(e) => {
                const picked = e.target.files?.[0];
                e.target.value = "";
                if (picked) void run(addImage(doc, boardId, picked, centre()));
              }}
            />
            <span className="board-toolbar-gap" />
          </>
        )}
        {props.hasCharts && (
          <select
            className="board-range"
            value={range}
            disabled={!canEdit}
            title="The time the board's charts show (a chart can have its own)"
            aria-label="Time the charts show"
            onChange={(e) => setBoardRange(doc, e.target.value)}
          >
            {RANGES.map((r) => (
              <option key={r} value={r}>
                {rangeName(r)}
              </option>
            ))}
          </select>
        )}
        <span className="contents" data-tour="board-show">
          <Tool
            title="Arrows for [[links]] between docs"
            active={props.showLinks}
            onClick={() => props.setShowLinks(!props.showLinks)}
          >
            <Network />
          </Tool>
          <Tool
            title="Page comments the docs link to"
            active={props.showComments}
            onClick={() => props.setShowComments(!props.showComments)}
          >
            <MessageSquare />
          </Tool>
        </span>
        <span className="board-toolbar-gap" />
        <Tool title="Graph view: a dot per card, easier to read on a big board" onClick={props.graph.show}>
          <Waypoints />
        </Tool>
        {canEdit && (
          <Tool
            title="Spread out like the graph: cards tied by arrows cluster together (one step to undo)"
            onClick={props.graph.spreadOut}
          >
            <Orbit />
          </Tool>
        )}
        {canEdit && (
          <>
            <span className="board-toolbar-gap" />
            <span className="contents" data-tour="board-undo">
              <Tool title="Undo (Ctrl Z)" disabled={undo.undoStack.length === 0} onClick={() => undo.undo()}>
                <Undo2 />
              </Tool>
              <Tool title="Redo (Ctrl Shift Z)" disabled={undo.redoStack.length === 0} onClick={() => undo.redo()}>
                <Redo2 />
              </Tool>
            </span>
          </>
        )}
      </div>
      {popup === "doc" && <DocPicker {...props} onError={setError} onDone={() => setPopup(null)} />}
      {popup === "chart" && <ChartPicker {...props} onDone={() => setPopup(null)} />}
      {popup === "link" && (
        <LinkForm
          onSubmit={(url) => {
            setPopup(null);
            void run(addLink(doc, boardId, url, centre()));
          }}
        />
      )}
      {error && <p className="board-toolbar-error">{error}</p>}
      {props.children}
    </Panel>
  );
}

function Tool({
  title,
  onClick,
  active,
  disabled,
  children,
}: {
  title: string;
  onClick: () => void;
  active?: boolean;
  disabled?: boolean;
  children: ReactNode;
}) {
  return (
    <button
      type="button"
      className={cn("board-tool", active && "board-tool-active")}
      title={title}
      aria-label={title}
      aria-pressed={active}
      disabled={disabled}
      onClick={onClick}
    >
      {children}
    </button>
  );
}

/** Find a doc to put on the board, or make a new one there. */
function DocPicker({
  orgId,
  tree,
  boardId,
  folder,
  onAddDoc,
  onError,
  onDone,
}: BoardToolbarProps & { onError: (message: string | null) => void; onDone: () => void }) {
  const [q, setQ] = useState("");
  const found = useMemo(() => {
    const docs = [...tree.docs, ...(tree.shared ?? []).map((d) => ({ ...d, folder: d.from.name, tags: [] }))].filter(
      (d) => d.id !== boardId,
    );
    if (!q.trim()) return [...docs].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt)).slice(0, 8);
    return docs
      .map((d) => ({ d, score: fuzzyScore(q, d.title) }))
      .filter((x) => x.score !== null)
      .sort((a, b) => (b.score ?? 0) - (a.score ?? 0))
      .slice(0, 8)
      .map((x) => x.d);
  }, [q, tree, boardId]);
  const exact = tree.docs.some((d) => d.title.toLowerCase() === q.trim().toLowerCase() && d.folder === folder);

  const create = async () => {
    try {
      const created = await docsApi.create(orgId, q.trim(), folder, "doc", spaceOf(tree, boardId));
      await refreshAll();
      onAddDoc(created.id, undefined, true);
      onDone();
    } catch (e) {
      onError(e instanceof Error ? e.message : String(e));
    }
  };

  return (
    <div className="board-popup">
      <Input
        autoFocus
        className="h-8"
        placeholder="Find a doc, or type a new title"
        aria-label="Find a doc"
        value={q}
        onChange={(e) => setQ(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") onDone();
          if (e.key === "Enter" && found[0]) {
            onAddDoc(found[0].id);
            onDone();
          }
        }}
      />
      <ul className="mt-1 max-h-72 overflow-y-auto">
        {found.map((d) => (
          <li key={d.id}>
            <button
              type="button"
              className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-sm hover:bg-muted"
              onClick={() => {
                onAddDoc(d.id);
                onDone();
              }}
            >
              <DocIcon
                icon={d.icon}
                kind={d.kind}
                color={d.color}
                className={cn("size-4 shrink-0", !d.color && "text-muted-foreground")}
              />
              <span className="truncate">{d.title}</span>
              {d.folder && <span className="ml-auto truncate pl-2 text-xs text-muted-foreground">{d.folder}</span>}
            </button>
          </li>
        ))}
        {q.trim() && !exact && (
          <li>
            <button
              type="button"
              className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-sm hover:bg-muted"
              onClick={() => void create()}
            >
              <FilePlus2 className="size-4 shrink-0 text-muted-foreground" />
              New doc “{q.trim()}”{folder && <span className="text-xs text-muted-foreground"> in {folder}</span>}
            </button>
          </li>
        )}
      </ul>
    </div>
  );
}

function LinkForm({ onSubmit }: { onSubmit: (url: string) => void }) {
  const [value, setValue] = useState("");
  const url = asUrl(value);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (url) onSubmit(url);
  };
  return (
    <form className="board-popup" onSubmit={submit}>
      <Input
        autoFocus
        className="h-8"
        placeholder="https://…"
        aria-label="Web address"
        value={value}
        onChange={(e) => setValue(e.target.value)}
      />
      <p className="mt-1 px-1 text-xs text-muted-foreground">
        {url || !value
          ? "Press Enter to add it. You can also paste a link straight onto the board."
          : "That isn't a web address."}
      </p>
    </form>
  );
}

/** Pick one of the space's charts to put on the board, or make a new one. */
function ChartPicker({ orgId, tree, boardId, onAdd, onDone }: BoardToolbarProps & { onDone: () => void }) {
  const space = { orgId, projectId: spaceOf(tree, boardId) };
  const metrics = useQuery(metricQueries.metrics(space));
  const [q, setQ] = useState("");
  const [creating, setCreating] = useState(false);
  const found = (metrics.data ?? []).filter((m) => m.name.toLowerCase().includes(q.trim().toLowerCase()));
  const add = (metricId: string) => {
    onAdd({ type: "chart", metricId });
    onDone();
  };

  return (
    <div className="board-popup">
      <Input
        autoFocus
        className="h-8"
        placeholder="Find a chart"
        aria-label="Find a chart"
        value={q}
        onChange={(e) => setQ(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") onDone();
          if (e.key === "Enter" && found[0]) add(found[0].id);
        }}
      />
      <ul className="mt-1 max-h-72 overflow-y-auto">
        {found.map((m) => (
          <li key={m.id}>
            <button
              type="button"
              className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-sm hover:bg-muted"
              onClick={() => add(m.id)}
            >
              <LineChart className="size-4 shrink-0 text-muted-foreground" />
              <span className="truncate">{m.name}</span>
              <span className="ml-auto truncate pl-2 text-xs text-muted-foreground">{m.dataSourceName}</span>
            </button>
          </li>
        ))}
        {metrics.isSuccess && found.length === 0 && (
          <li className="px-2 py-1.5 text-sm text-muted-foreground">
            {q ? "No charts match." : "No charts in this space yet."}
          </li>
        )}
      </ul>
      <button
        type="button"
        className="mt-1 flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-sm font-medium hover:bg-muted"
        onClick={() => setCreating(true)}
      >
        <FilePlus2 className="size-4 shrink-0" /> New chart…
      </button>
      {creating && (
        <MetricEditor
          space={space}
          open={creating}
          onOpenChange={(open) => {
            setCreating(open);
          }}
          onSaved={(metric) => add(metric.id)}
        />
      )}
    </div>
  );
}
