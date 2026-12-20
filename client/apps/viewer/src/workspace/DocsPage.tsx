import { Button } from "@pinmeld/ui/components/button";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Search } from "lucide-react";
import { lazy, type ReactNode, Suspense, useState } from "react";
import { DocIcon } from "@/components/docIcons";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { type DocTree, docPath } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { Link } from "@/lib/router";
import { useShortcuts } from "@/lib/shortcuts";
import { DeletedDocs } from "./DeletedDocs";
import { DocView } from "./DocView";
import { QuickSwitcher } from "./QuickSwitcher";
import { ExpandSidebar, useSidebarLayout } from "./sidebar/resize";
import { Sidebar } from "./sidebar/Sidebar";

// The board canvas (and its drawing library) loads only when a board is opened; a kanban's columns likewise.
const BoardView = lazy(() => import("@/boards/BoardView").then((m) => ({ default: m.BoardView })));
const KanbanView = lazy(() => import("@/kanban/KanbanView").then((m) => ({ default: m.KanbanView })));
const SiteView = lazy(() => import("@/sites/SiteView").then((m) => ({ default: m.SiteView })));
const SiteMapView = lazy(() => import("@/sitemaps/SiteMapView").then((m) => ({ default: m.SiteMapView })));

/** What a doc in the tree (or shared with the organisation) is: a doc, a board, a kanban, a hosted site or a site map. */
function kindOf(tree: DocTree, docId: string): string | undefined {
  return tree.docs.find((d) => d.id === docId)?.kind ?? tree.shared?.find((d) => d.id === docId)?.kind;
}

/** Others add and rename docs too: refresh the tree this often. */
const TREE_REFRESH_MS = 30_000;

/**
 * The docs area of an organisation, laid out like Obsidian: folders and tags on the left, the doc in the middle, its
 * links and history on the right. / opens the quick switcher.
 */
export function DocsPage({ orgId, docId, deleted }: { orgId: string; docId?: string; deleted?: boolean }) {
  const org = useQuery(queries.org(orgId));
  // Others add and rename docs too: refresh the tree now and then (only while the tab is visible).
  const tree = useQuery({ ...queries.docTree(orgId), refetchInterval: TREE_REFRESH_MS });
  const [tag, setTag] = useState<string | null>(null);
  const [switcherOpen, setSwitcherOpen] = useState(false);
  const sidebar = useSidebarLayout();

  useShortcuts([
    {
      id: "find-doc",
      keys: ["/"],
      title: "Find a doc (titles, words in docs, #tags), or create one",
      group: "Docs",
      run: () => setSwitcherOpen(true),
    },
  ]);

  if (tree.error)
    return (
      <div className="p-6">
        <ErrorText error={tree.error} />
      </div>
    );
  if (!tree.data || !org.data)
    return (
      <div className="p-6">
        <Loading />
      </div>
    );

  const kind = docId ? kindOf(tree.data, docId) : undefined;
  return (
    <div className="docs-layout" style={sidebar.style}>
      <ExpandSidebar layout={sidebar} />
      <Sidebar
        layout={sidebar}
        orgId={orgId}
        orgName={org.data.name}
        tree={tree.data}
        activeId={docId}
        tag={tag}
        onTag={setTag}
        onSearch={() => setSwitcherOpen(true)}
        showingDeleted={deleted}
      />
      {deleted ? (
        <DeletedDocs orgId={orgId} canEdit={tree.data.canEdit} />
      ) : docId && kind && OWN_VIEWS.has(kind) ? (
        <KindView kind={kind} orgId={orgId} docId={docId} tree={tree.data} />
      ) : docId ? (
        <DocView key={docId} orgId={orgId} docId={docId} tree={tree.data} onTag={setTag} />
      ) : (
        <Welcome orgId={orgId} tree={tree.data} onSearch={() => setSwitcherOpen(true)} />
      )}
      <QuickSwitcher orgId={orgId} tree={tree.data} open={switcherOpen} onOpenChange={setSwitcherOpen} onTag={setTag} />
    </div>
  );
}

/** Kinds of doc with a view of their own (anything else is a doc). */
const OWN_VIEWS = new Set(["kanban", "site", "sitemap", "board"]);

/** The view for a kind of doc in OWN_VIEWS, while its feature is on. */
function KindView({ kind, orgId, docId, tree }: { kind: string; orgId: string; docId: string; tree: DocTree }) {
  const { me } = useMe();
  switch (kind) {
    case "kanban":
      return (
        <OwnView on={me.features.kanban} off="Kanban boards are turned off on this server.">
          <KanbanView key={docId} orgId={orgId} docId={docId} tree={tree} />
        </OwnView>
      );
    case "site":
      return (
        <OwnView on={me.features.sites} off="Hosted sites are turned off on this server.">
          <SiteView key={docId} orgId={orgId} docId={docId} />
        </OwnView>
      );
    case "sitemap":
      return (
        <OwnView on={me.features.siteMaps} off="Site maps are turned off on this server.">
          <SiteMapView key={docId} orgId={orgId} docId={docId} />
        </OwnView>
      );
    default:
      return (
        <OwnView on={me.features.boards} off="Boards are turned off on this server.">
          <BoardView key={docId} orgId={orgId} docId={docId} tree={tree} />
        </OwnView>
      );
  }
}

/** A kind of doc with a view of its own, loaded when one is opened; or why it can't open while its feature is off. */
function OwnView({ on, off, children }: { on: boolean | undefined; off: string; children: ReactNode }) {
  if (!on) return <p className="p-6 text-muted-foreground xl:col-span-2">{off}</p>;
  return (
    <Suspense
      fallback={
        <div className="p-6 xl:col-span-2">
          <Loading />
        </div>
      }
    >
      {children}
    </Suspense>
  );
}

function Welcome({ orgId, tree, onSearch }: { orgId: string; tree: DocTree; onSearch: () => void }) {
  const recent = [...tree.docs].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt)).slice(0, 8);
  usePageTour("docs", true);
  return (
    <div className="mx-auto w-full max-w-2xl px-6 py-16 xl:col-span-2">
      <h1 className="font-heading text-2xl font-semibold tracking-tight">Docs</h1>
      <p className="mt-2 text-muted-foreground">
        Notes for everyone in the organisation. Link docs with <code>[[Title]]</code>, tag them with <code>#tag</code>,
        and link page comments too.
      </p>
      <Button variant="outline" className="mt-6" onClick={onSearch}>
        <Search data-icon="inline-start" />
        Find or create a doc <kbd className="ml-2 text-xs text-muted-foreground">Ctrl K</kbd>
      </Button>
      {recent.length > 0 && (
        <>
          <h2 className="mt-10 mb-3 font-heading text-base font-semibold">Recently edited</h2>
          <ul className="space-y-1">
            {recent.map((d) => (
              <li key={d.id}>
                <Link
                  to={docPath(orgId, d.id)}
                  className="flex items-center gap-2 rounded-lg px-2 py-1.5 hover:bg-muted"
                >
                  <DocIcon
                    icon={d.icon}
                    kind={d.kind}
                    color={d.color}
                    className={cn("size-4", !d.color && "text-muted-foreground")}
                  />
                  {d.title}
                  {d.folder && <span className="text-xs text-muted-foreground">{d.folder}</span>}
                </Link>
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );
}
