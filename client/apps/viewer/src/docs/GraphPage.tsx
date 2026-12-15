import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Input } from "@pinmeld/ui/components/input";
import { Label } from "@pinmeld/ui/components/label";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { ArrowLeft, Flame, MessageSquare, Search, TextSearch } from "lucide-react";
import { type KeyboardEvent, useEffect, useMemo, useRef, useState } from "react";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { useDocLook } from "@/lib/appearance";
import { queries } from "@/lib/queries";
import { Link, navigate } from "@/lib/router";
import { useShortcuts } from "@/lib/shortcuts";
import { type DocSearchResult, docsApi } from "./docsApi";
import { GraphCanvas, type GraphFocus } from "./graph/GraphCanvas";
import {
  activityOf,
  buildGraph,
  hottest,
  inRange,
  NODE_SIZE,
  type Node,
  type SliderRange,
  SPACING,
} from "./graph/graphModel";
import { type GraphHit, searchGraph, textHitsById } from "./graph/graphSearch";
import { Snippet } from "./QuickSwitcher";
import { TagPill } from "./tags";

/** How many search results the list shows; the graph lights up all of them. */
const MAX_RESULTS = 8;

/**
 * The organisation's docs as a graph, like Obsidian's: each doc as its icon in its colour (chosen in the doc's header),
 * sized by how linked it is, and a line per link. It's Home in the top bar.
 * Comments that link docs (or are linked from them) and tags can be shown too, and the graph can be narrowed to docs
 * with chosen tags. Drag to pan, scroll to zoom, drag a node to move it, hover to see its neighbours, click to open.
 * The search finds docs by title or by their words (and tags and comments on the graph): what it finds lights up, and
 * choosing a result glides the graph to it.
 */
export function GraphPage({ orgId }: { orgId: string }) {
  const graph = useQuery(queries.docGraph(orgId));
  const tree = useQuery(queries.docTree(orgId));
  const [showComments, setShowComments] = useState(true);
  const [showTags, setShowTags] = useState(false);
  const [nodeSize, setNodeSize] = useStoredSetting("pinmeld.graph.nodeSize", NODE_SIZE);
  const [spacing, setSpacing] = useStoredSetting("pinmeld.graph.spacing", SPACING);
  const [allTitles, setAllTitles] = useState(() => localStorage.getItem(ALL_TITLES_KEY) === "1");
  const changeAllTitles = (on: boolean) => {
    setAllTitles(on);
    localStorage.setItem(ALL_TITLES_KEY, on ? "1" : "0");
  };
  // On unless turned off.
  const [showActivity, setShowActivity] = useState(() => localStorage.getItem(ACTIVITY_KEY) !== "0");
  const changeShowActivity = (on: boolean) => {
    setShowActivity(on);
    localStorage.setItem(ACTIVITY_KEY, on ? "1" : "0");
  };
  // Only docs with any of these tags; empty for every doc.
  const [onlyTags, setOnlyTags] = useState<ReadonlySet<string>>(new Set());
  const toggleTag = (tag: string) =>
    setOnlyTags((current) => {
      const next = new Set(current);
      if (!next.delete(tag)) next.add(tag);
      return next;
    });
  const look = useDocLook();
  const data = useMemo(
    () =>
      graph.data && tree.data
        ? buildGraph(orgId, graph.data, tree.data, { showComments, showTags, onlyTags }, look)
        : null,
    [orgId, graph.data, tree.data, showComments, showTags, onlyTags, look],
  );
  const search = useGraphSearch(orgId, data?.nodes ?? []);
  usePageTour("graph", !!data);

  if (graph.error || tree.error)
    return (
      <div className="p-6">
        <ErrorText error={graph.error ?? tree.error} />
      </div>
    );
  if (!graph.data || !tree.data || !data)
    return (
      <div className="p-6">
        <Loading />
      </div>
    );

  return (
    <div className="relative min-h-0 flex-1 overflow-hidden">
      <div className="graph-controls" data-tour="graph-options">
        <Button
          variant="ghost"
          size="sm"
          className="-ml-2 self-start"
          nativeButton={false}
          render={<Link to={`/orgs/${orgId}/docs`} />}
        >
          <ArrowLeft data-icon="inline-start" />
          Docs
        </Button>
        <GraphSearchBox search={search} />
        <Label className="flex items-center gap-2 font-normal">
          <Checkbox checked={showComments} onCheckedChange={(v) => setShowComments(v === true)} />
          Page comments
        </Label>
        <Label className="flex items-center gap-2 font-normal">
          <Checkbox checked={showTags} onCheckedChange={(v) => setShowTags(v === true)} />
          Tags
        </Label>
        <Label className="flex items-center gap-2 font-normal">
          <Checkbox checked={allTitles} onCheckedChange={(v) => changeAllTitles(v === true)} />
          Always show titles
        </Label>
        <Label
          className="flex items-center gap-2 font-normal"
          title="How many times each doc was opened and edited this week. Each person counts once a day, and who isn't recorded."
        >
          <Checkbox checked={showActivity} onCheckedChange={(v) => changeShowActivity(v === true)} />
          Activity this week
        </Label>
        {showActivity && <HotDocs nodes={data.nodes} onChoose={(id) => search.setFocus(id)} />}
        <GraphSlider label="Node size" range={NODE_SIZE} value={nodeSize} onChange={setNodeSize} />
        <GraphSlider label="Spacing" range={SPACING} value={spacing} onChange={setSpacing} />
        {(tree.data.tags?.length ?? 0) > 0 && (
          <div className="flex flex-col gap-1.5">
            <div className="flex items-center justify-between text-xs text-muted-foreground">
              <span>Only docs tagged</span>
              {onlyTags.size > 0 && (
                <button type="button" className="hover:text-foreground" onClick={() => setOnlyTags(new Set())}>
                  Clear
                </button>
              )}
            </div>
            <div className="flex max-h-40 flex-wrap gap-1 overflow-y-auto">
              {tree.data.tags!.map((t) => (
                <TagPill key={t.tag} tag={t} active={onlyTags.has(t.tag)} onClick={() => toggleTag(t.tag)} />
              ))}
            </div>
          </div>
        )}
        <p className="text-xs text-muted-foreground">
          {onlyTags.size > 0 && `${tree.data.docs.filter((d) => d.tags.some((t) => onlyTags.has(t))).length} of `}
          {graph.data.nodes.filter((n) => n.kind === "doc").length} docs · {graph.data.edges.length} links
        </p>
      </div>
      <GraphCanvas
        data={data}
        highlight={search.highlight}
        focus={search.focus}
        onClearFocus={() => search.setFocus(null)}
        nodeSize={nodeSize}
        spacing={spacing}
        allTitles={allTitles}
        showActivity={showActivity}
      />
    </div>
  );
}

/** Whether titles show at every zoom (Always show titles), remembered in the browser. */
const ALL_TITLES_KEY = "pinmeld.graph.allTitles";
/** Whether docs' activity shows on the graph, remembered in the browser. */
const ACTIVITY_KEY = "pinmeld.graph.activity";
/** How many of the busiest docs the Hot this week list shows. */
const HOT_DOCS = 5;

/** The busiest docs this week, each with its count; choosing one glides the graph to it. */
function HotDocs({ nodes, onChoose }: { nodes: readonly Node[]; onChoose: (id: string) => void }) {
  const hot = hottest(nodes, HOT_DOCS);
  return (
    <div className="flex flex-col gap-1">
      <span className="text-xs text-muted-foreground">Hot this week</span>
      {hot.length === 0 && <p className="text-xs text-muted-foreground">No activity yet this week.</p>}
      {hot.map((n) => (
        <button
          key={n.id}
          type="button"
          className="flex items-center gap-2 rounded-lg px-2 py-1 text-left text-sm hover:bg-accent hover:text-accent-foreground"
          onClick={() => onChoose(n.id)}
          onDoubleClick={() => n.href && navigate(n.href)}
          title={`${n.views ?? 0} views, ${n.edits ?? 0} edits this week · double-click to open`}
        >
          <Flame className="size-3.5 shrink-0 text-orange-500" aria-hidden />
          <span className="min-w-0 flex-1 truncate">{n.label}</span>
          <span className="text-xs tabular-nums text-muted-foreground">{activityOf(n)}</span>
        </button>
      ))}
    </div>
  );
}

/** One of the graph's sliders, remembered in the browser. */
function useStoredSetting(key: string, range: SliderRange): [number, (value: number) => void] {
  const [value, setValue] = useState(() => inRange(range, localStorage.getItem(key)));
  const set = (next: number) => {
    const v = inRange(range, next);
    setValue(v);
    localStorage.setItem(key, String(v));
  };
  return [value, set];
}

/** A labelled slider showing its value as a percentage; double-click puts it back to its default. */
function GraphSlider(props: { label: string; range: SliderRange; value: number; onChange: (value: number) => void }) {
  const { label, range, value, onChange } = props;
  return (
    <Label className="flex flex-col items-stretch gap-1.5 font-normal">
      <span className="flex items-center justify-between text-xs text-muted-foreground">
        {label}
        <span className="tabular-nums">{Math.round(value * 100)}%</span>
      </span>
      <input
        type="range"
        className="w-full accent-primary"
        min={range.min}
        max={range.max}
        step={range.step}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
        onDoubleClick={() => onChange(range.default)}
        title="Double-click to reset"
      />
    </Label>
  );
}

type GraphSearch = ReturnType<typeof useGraphSearch>;

/**
 * The search's state: the query, what it finds (by title now, by words a moment after typing stops), the result
 * picked in the list, and the node chosen to glide to.
 */
function useGraphSearch(orgId: string, nodes: readonly Node[]) {
  const [query, setQuery] = useState("");
  const [textResults, setTextResults] = useState<DocSearchResult[]>([]);
  const [selected, setSelected] = useState(0);
  const [focus, setFocusState] = useState<GraphFocus | null>(null);
  const seq = useRef(0);
  const setFocus = (id: string | null) => setFocusState(id ? { id, seq: ++seq.current } : null);

  // The words in docs, a moment after typing stops; "#…" searches tags only.
  useEffect(() => {
    const q = query.trim();
    if (q.length < 2 || q.startsWith("#")) {
      setTextResults([]);
      return;
    }
    let current = true;
    const timer = window.setTimeout(() => {
      docsApi
        .search(orgId, q)
        .then((found) => current && setTextResults(found))
        .catch(() => current && setTextResults([]));
    }, 200);
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [orgId, query]);

  const hits = useMemo(() => searchGraph(nodes, query, textHitsById(textResults)), [nodes, query, textResults]);
  const highlight = useMemo(() => (query.trim() ? new Set(hits.map((h) => h.node.id)) : null), [hits, query]);

  // A new query starts at the first result and lets go of the chosen node.
  // biome-ignore lint/correctness/useExhaustiveDependencies: these reset whenever the query changes
  useEffect(() => {
    setSelected(0);
    setFocusState(null);
  }, [query]);

  return { query, setQuery, hits, highlight, selected, setSelected, focus, setFocus };
}

/** The search box, with its results under it. */
function GraphSearchBox({ search }: { search: GraphSearch }) {
  const { query, setQuery, hits, selected, setSelected, focus, setFocus } = search;
  const input = useRef<HTMLInputElement>(null);
  const shown = hits.slice(0, MAX_RESULTS);

  // "/" from anywhere on the page goes to the search.
  useShortcuts([
    {
      id: "graph-search",
      keys: ["/"],
      title: "Search the graph",
      group: "Graph",
      run: () => {
        input.current?.focus();
        input.current?.select();
      },
    },
  ]);

  const open = (hit: GraphHit | undefined, newTab: boolean) => {
    const href = hit?.node.href;
    if (!href) return;
    if (newTab) window.open(href, "_blank", "noopener");
    else navigate(href);
  };

  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === "ArrowDown") {
      e.preventDefault();
      setSelected(Math.min(shown.length - 1, selected + 1));
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      setSelected(Math.max(0, selected - 1));
    } else if (e.key === "Enter") {
      e.preventDefault();
      const hit = shown[selected];
      if (!hit) return;
      if (e.metaKey || e.ctrlKey) open(hit, e.shiftKey);
      else setFocus(hit.node.id);
    } else if (e.key === "Escape") {
      if (query) e.preventDefault();
      setQuery("");
    }
  };

  return (
    <div className="flex flex-col gap-1.5">
      <div className="relative">
        <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
        <Input
          ref={input}
          className="pl-8"
          placeholder="Search the graph…"
          aria-label="Search docs, tags and comments in the graph"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={onKeyDown}
          role="combobox"
          aria-expanded={query.trim() !== ""}
          aria-controls="graph-search-results"
        />
      </div>
      {query.trim() && (
        <>
          <div id="graph-search-results" role="listbox" className="flex max-h-72 flex-col overflow-y-auto">
            {shown.length === 0 && <p className="px-2 py-2 text-xs text-muted-foreground">Nothing found.</p>}
            {shown.map((hit, i) => (
              <div key={hit.node.id} role="option" tabIndex={-1} aria-selected={i === selected}>
                <button
                  type="button"
                  onMouseEnter={() => setSelected(i)}
                  onClick={(e) => (e.metaKey || e.ctrlKey ? open(hit, true) : setFocus(hit.node.id))}
                  onDoubleClick={() => open(hit, false)}
                  className={cn(
                    "flex w-full items-start gap-2 rounded-lg px-2 py-1.5 text-left text-sm",
                    i === selected && "bg-accent text-accent-foreground",
                    focus?.id === hit.node.id && "font-medium",
                  )}
                >
                  <HitIcon hit={hit} />
                  <span className="min-w-0">
                    <span className="block truncate">{hit.node.label}</span>
                    {hit.snippet && <Snippet text={hit.snippet} />}
                  </span>
                </button>
              </div>
            ))}
          </div>
          <p className="text-xs text-muted-foreground">
            {hits.length > shown.length && `${hits.length} found · `}Enter to find · Ctrl+Enter to open
          </p>
        </>
      )}
    </div>
  );
}

function HitIcon({ hit }: { hit: GraphHit }) {
  const className = "mt-0.5 size-4 shrink-0 text-muted-foreground";
  if (hit.node.kind === "comment") return <MessageSquare className={className} />;
  if (hit.node.kind === "tag") return <span className={cn(className, "text-center leading-4")}>#</span>;
  return <TextSearch className={className} />;
}
