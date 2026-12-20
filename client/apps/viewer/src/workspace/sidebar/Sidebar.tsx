import { asList, isString, parseJson } from "@pinmeld/json";
import { cn } from "@pinmeld/ui/lib/utils";
import { Boxes, Building2, Network, PanelLeftClose, Search, Trash2 } from "lucide-react";
import { type DragEvent, useCallback, useEffect, useMemo, useState } from "react";
import { DocIcon } from "@/components/docIcons";
import { ErrorText } from "@/components/Layout";
import {
  buildTree,
  canDropFolder,
  countTags,
  DRAG_DOC,
  DRAG_FOLDER,
  DRAG_SPACE,
  type Draft,
  folderChain,
  isWithin,
  joinPath,
  nameOf,
  parentOf,
} from "@/docs/folders";
import { rewriteLinks } from "@/docs/links";
import { TagPill, tagOf } from "@/docs/tags";
import { deletedDocsPath } from "@/lib/docPaths";
import {
  type DocSpace,
  type DocSummary,
  type DocTagInfo,
  type DocTree,
  docPath,
  docsApi,
  type SharedDoc,
} from "@/lib/docsApi";
import { useProductFilter } from "@/lib/orgs";
import { useAction } from "@/lib/query";
import { Link, navigate } from "@/lib/router";
import { formatKeys, useShortcuts } from "@/lib/shortcuts";
import { ImportDialog } from "../importer/ImportDialog";
import { AddMenu, DocRow, DraftInput, FolderChildren, IconButton } from "./FolderTree";
import { ResizeHandle, type SidebarLayout } from "./resize";

export interface SidebarProps {
  orgId: string;
  orgName: string;
  tree: DocTree;
  activeId?: string | undefined;
  tag: string | null;
  onTag: (tag: string | null) => void;
  onSearch: () => void;
  /** The deleted docs list is open (highlights its link). */
  showingDeleted?: boolean | undefined;
  /** Its width and whether it's collapsed. */
  layout: SidebarLayout;
}

/** A space's key: its product's id, or "" for General. */
const keyOf = (space: string | null) => space ?? "";

/**
 * Which folders are open, remembered per organisation in the browser, per space (General's are kept as plain paths, as
 * before spaces). Opens the folders down to the doc shown.
 */
function useOpenFolders(orgId: string, tree: DocTree, activeId: string | undefined) {
  const storageKey = `pinmeld.docs.open.${orgId}`;
  const [open, setOpen] = useState<Set<string>>(
    () => new Set(asList(parseJson(localStorage.getItem(storageKey)), isString)),
  );
  const keyIn = (space: string | null, path: string) => (space ? `${space}|` : "") + path.toLowerCase();

  const toggle = useCallback(
    (space: string | null, path: string) => {
      setOpen((current) => {
        const next = new Set(current);
        const key = (space ? `${space}|` : "") + path.toLowerCase();
        if (!next.delete(key)) next.add(key);
        localStorage.setItem(storageKey, JSON.stringify([...next]));
        return next;
      });
    },
    [storageKey],
  );

  const openFolder = useCallback((space: string | null, folder: string) => {
    setOpen((current) => new Set([...current, ...folderChain(folder).map((f) => (space ? `${space}|` : "") + f)]));
  }, []);

  useEffect(() => {
    const doc = tree.docs.find((d) => d.id === activeId);
    if (doc?.folder) openFolder(doc.projectId ?? null, doc.folder);
  }, [activeId, tree, openFolder]);

  /** The open folders of one space, as the folder tree reads them (lowercase paths). */
  const openIn = (space: string | null) =>
    new Set(
      [...open].flatMap((key) => {
        if (!space) return key.includes("|") ? [] : [key];
        return key.startsWith(`${space}|`) ? [key.slice(space.length + 1)] : [];
      }),
    );
  return { openIn, toggle, openFolder, keyIn };
}

/**
 * The docs sidebar: the organisation, search and add buttons, the folder trees of the spaces shown (General and each
 * product the person can see, or only the products picked in the organisation menu), or the docs with one tag, and the
 * tags. Docs and folders can be dragged between folders, and docs between spaces; moving them rewrites links to them.
 */
export function Sidebar({
  orgId,
  orgName,
  tree,
  activeId,
  tag,
  onTag,
  onSearch,
  showingDeleted,
  layout,
}: SidebarProps) {
  const { openIn, toggle, openFolder } = useOpenFolders(orgId, tree, activeId);
  const products = useProductFilter(orgId);
  /** What's being typed, and in which space. */
  const [editing, setEditing] = useState<{ space: string | null; draft: Draft }>({ space: null, draft: null });
  /** The space and folder the import dialog is open for, or null when it's closed. */
  const [importInto, setImportInto] = useState<{ space: string | null; folder: string } | null>(null);
  const { run, error } = useAction();

  // Servers from before spaces send no list: everything is General then.
  const allSpaces = useMemo<DocSpace[]>(
    () => tree.spaces ?? [{ projectId: null, name: "General", canEdit: tree.canEdit, folders: tree.folders }],
    [tree],
  );
  const spaces = allSpaces.filter((x) => products.shows(x.projectId ?? null));
  // Templates aren't listed: they're offered in the + menus (and found by search) instead.
  const shownDocs = useMemo(
    () => tree.docs.filter((d) => !d.isTemplate && products.shows(d.projectId ?? null)),
    [tree, products.shows],
  );
  // The server lists tags with counts and their icons and colours; count them here if it didn't, or if filtered.
  const tags = useMemo<DocTagInfo[]>(
    () => (products.ids.length === 0 && tree.tags ? tree.tags : countTags(shownDocs)),
    [tree, shownDocs, products.ids.length],
  );
  /** With only General to show (no products, or none picked), the tree looks as it did before spaces: no headings. */
  const single = spaces.length === 1 ? spaces[0] : null;

  // C: a new doc, named in the sidebar, in the first space you can add to.
  const createIn = spaces.find((x) => x.canEdit);
  useShortcuts(
    createIn
      ? [
          {
            id: "new-doc",
            keys: ["c"],
            title: "New doc",
            group: "Docs",
            run: () => {
              layout.setCollapsed(false);
              setEditing({ space: createIn.projectId ?? null, draft: { kind: "doc", parent: "" } });
            },
          },
        ]
      : [],
  );
  // Templates from every space: a new doc can start from any of them, wherever it goes.
  const templates = useMemo(() => tree.docs.filter((d) => d.isTemplate), [tree]);

  /**
   * Moves a folder (with everything in it) within its space, or to `target`'s space, and rewrites links to the docs
   * that moved.
   */
  const moveFolder = async (space: string | null, from: string, to: string, target: string | null = space) => {
    if (target === space && from.toLowerCase() === to.toLowerCase()) return;
    const moved = tree.docs.filter((d) => (d.projectId ?? null) === space && isWithin(d.folder, from));
    const result = await docsApi.moveFolder(orgId, from, to, space, target === space ? undefined : target);
    await rewriteLinks(
      result.relinkDocs,
      moved.map((d) => ({ from: d, to: { folder: to + d.folder.slice(from.length), title: d.title } })),
    );
  };

  /** Moves a doc to a folder in a space: to another space first if it's not already there, then to the folder. */
  const moveDoc = (docId: string, space: string | null, folder: string) =>
    run(async () => {
      let info = await docsApi.doc(docId);
      if ((info.projectId ?? null) !== space) {
        info = (await docsApi.moveSpace(docId, info.version, space)).doc;
      }
      if (info.folder.toLowerCase() === folder.toLowerCase()) return;
      const result = await docsApi.update(docId, { version: info.version, folder });
      await rewriteLinks(result.relinkDocs, [{ from: info, to: { folder, title: info.title } }]);
    });

  const createDoc = async (
    space: string | null,
    parent: string,
    title: string,
    kind: "doc" | "board" | "kanban" | "site" = "doc",
  ) => {
    const doc = await docsApi.create(orgId, title, parent, kind, space);
    navigate(docPath(orgId, doc.id));
  };

  /** A new doc (or board) in `parent` of `space`, starting as a copy of a template. */
  const createFromTemplate = async (space: string | null, parent: string, title: string, template: DocSummary) => {
    const doc = await docsApi.copy(template.id, { title, folder: parent, projectId: space });
    navigate(docPath(orgId, doc.id));
  };

  const createFolder = async (space: string | null, parent: string, name: string) => {
    await docsApi.createFolder(orgId, joinPath(parent, name), space);
    if (parent) openFolder(space, parent);
  };

  /** The name typed in the sidebar's box: create the doc or folder, or rename the folder. */
  const submitDraft = (value: string) => {
    const name = value.trim();
    const { space, draft: current } = editing;
    setEditing({ space: null, draft: null });
    if (!name || !current) return run(async () => undefined);
    if (current.kind === "rename") {
      return run(() => moveFolder(space, current.path, joinPath(parentOf(current.path), name)));
    }
    const { kind, parent, template } = current;
    if (template) return run(() => createFromTemplate(space, parent, name, template));
    if (kind !== "folder") return run(() => createDoc(space, parent, name, kind));
    return run(() => createFolder(space, parent, name));
  };

  /** A doc or folder dropped on `folder` ("" for the top level) of `space`, maybe from another space. */
  const onDrop = (space: string | null) => (folder: string) => (e: DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    const docId = e.dataTransfer.getData(DRAG_DOC);
    const fromFolder = e.dataTransfer.getData(DRAG_FOLDER);
    const fromSpace = e.dataTransfer.getData(DRAG_SPACE) || null;
    if (docId) void moveDoc(docId, space, folder);
    else if (fromFolder && fromSpace !== space) {
      void run(() => moveFolder(fromSpace, fromFolder, joinPath(folder, nameOf(fromFolder)), space));
    } else if (fromFolder && canDropFolder(fromFolder, folder)) {
      void run(() => moveFolder(space, fromFolder, joinPath(folder, nameOf(fromFolder))));
    }
  };

  const tree0 = (x: DocSpace) => {
    const space = x.projectId ?? null;
    const draft = editing.space === space ? editing.draft : null;
    const setDraft = (next: Draft) => setEditing({ space, draft: next });
    const docs = tree.docs.filter((d) => !d.isTemplate && (d.projectId ?? null) === space);
    return (
      <>
        {draft && draft.kind !== "rename" && draft.parent === "" && (
          <DraftInput kind={draft.kind} depth={0} onSubmit={submitDraft} onCancel={() => setDraft(null)} />
        )}
        <FolderChildren
          space={space}
          node={buildTree({ folders: x.folders, docs })}
          depth={0}
          orgId={orgId}
          activeId={activeId}
          open={openIn(space)}
          toggle={(path) => toggle(space, path)}
          draft={draft}
          setDraft={setDraft}
          canEdit={x.canEdit}
          onSubmitDraft={submitDraft}
          onDrop={onDrop(space)}
          onDeleteFolder={(path) => run(() => docsApi.deleteFolder(orgId, path, space))}
          onImport={(path) => setImportInto({ space, folder: path })}
          templates={templates}
        />
        {docs.length === 0 && x.folders.length === 0 && (
          <p className="px-2 py-2 text-sm text-muted-foreground">
            No docs yet.{x.canEdit && " Add one with the + button."}
          </p>
        )}
      </>
    );
  };

  return (
    <aside
      className="docs-sidebar"
      data-collapsed={layout.collapsed || undefined}
      aria-hidden={layout.collapsed || undefined}
    >
      {!layout.collapsed && <ResizeHandle layout={layout} />}
      <div className="docs-sidebar-scroll">
        <div className="flex items-center justify-between gap-2 px-3 pt-4 pb-2">
          <Link
            to={`/orgs/${orgId}`}
            className="truncate font-heading text-sm font-semibold hover:underline"
            title="Organisation"
          >
            {orgName}
          </Link>
          <div className="flex shrink-0 items-center">
            <IconButton title={`Find a doc (${formatKeys("/")})`} onClick={onSearch} tour="docs-find">
              <Search />
            </IconButton>
            <IconButton title="Graph of links" onClick={() => navigate(`/orgs/${orgId}/graph`)} tour="docs-graph">
              <Network />
            </IconButton>
            {single?.canEdit && (
              <AddMenu
                templates={templates}
                onCreate={(kind, template) =>
                  setEditing({ space: single.projectId ?? null, draft: { kind, parent: "", template } })
                }
                onImport={() => setImportInto({ space: single.projectId ?? null, folder: "" })}
              />
            )}
            <span className="hidden md:contents">
              <IconButton title={`Hide sidebar (${formatKeys("Mod+\\")})`} onClick={() => layout.setCollapsed(true)}>
                <PanelLeftClose />
              </IconButton>
            </span>
          </div>
        </div>
        <div className="px-3">
          <ErrorText error={error} />
        </div>
        {products.ids.length > 0 && (
          <p className="mx-3 mb-2 flex items-center justify-between gap-2 rounded-lg bg-muted px-2.5 py-1.5 text-xs text-muted-foreground">
            <span>Only {products.ids.length === 1 ? "one product" : `${products.ids.length} products`}</span>
            <button
              type="button"
              className="font-medium text-foreground hover:underline"
              onClick={() => products.set([])}
            >
              Show all
            </button>
          </p>
        )}

        {tag ? (
          <TaggedDocs
            orgId={orgId}
            tree={{ ...tree, docs: shownDocs }}
            tag={tag}
            activeId={activeId}
            onClear={() => onTag(null)}
          />
        ) : single ? (
          <nav
            className="px-2 pb-4"
            onDragOver={(e) => e.preventDefault()}
            onDrop={onDrop(single.projectId ?? null)("")}
            aria-label="Docs"
          >
            {tree0(single)}
          </nav>
        ) : (
          spaces.map((x) => {
            const space = x.projectId ?? null;
            return (
              <section
                key={keyOf(space)}
                className="px-2 pb-3"
                onDragOver={(e) => e.preventDefault()}
                onDrop={onDrop(space)("")}
                aria-label={x.name}
              >
                <div className="group flex items-center gap-1.5 px-2 pt-1 pb-0.5">
                  {space ? (
                    <Boxes className="size-3.5 shrink-0 text-muted-foreground" />
                  ) : (
                    <Building2 className="size-3.5 shrink-0 text-muted-foreground" />
                  )}
                  <h2
                    className="min-w-0 flex-1 truncate text-xs font-semibold tracking-wide text-muted-foreground uppercase"
                    title={
                      space
                        ? `${x.name}: only people with access to this product see these`
                        : "Everyone in the organisation"
                    }
                  >
                    {x.name}
                  </h2>
                  {x.canEdit && (
                    <AddMenu
                      small
                      where={`in ${x.name}`}
                      templates={templates}
                      onCreate={(kind, template) => setEditing({ space, draft: { kind, parent: "", template } })}
                      onImport={() => setImportInto({ space, folder: "" })}
                    />
                  )}
                </div>
                {tree0(x)}
              </section>
            );
          })
        )}

        {!tag && products.ids.length === 0 && tree.shared && tree.shared.length > 0 && (
          <SharedDocs orgId={orgId} docs={tree.shared} activeId={activeId} />
        )}

        {tags.length > 0 && <TagList tags={tags} active={tag} onTag={onTag} />}

        <div className="border-t px-2 py-2">
          <Link
            to={deletedDocsPath(orgId)}
            className={cn(
              "flex items-center gap-2 rounded-lg px-2 py-1.5 text-sm text-muted-foreground hover:bg-muted hover:text-foreground",
              showingDeleted && "bg-muted text-foreground",
            )}
          >
            <Trash2 className="size-4" />
            Deleted docs
          </Link>
        </div>
        {allSpaces.some((x) => x.canEdit) && (
          <ImportDialog
            orgId={orgId}
            space={importInto?.space ?? null}
            folder={importInto?.folder ?? ""}
            tree={tree}
            open={importInto !== null}
            onOpenChange={(open) => {
              if (!open) setImportInto(null);
            }}
          />
        )}
      </div>
    </aside>
  );
}

/** The docs with one tag, instead of the folder tree. */
function TaggedDocs({
  orgId,
  tree,
  tag,
  activeId,
  onClear,
}: {
  orgId: string;
  tree: DocTree;
  tag: string;
  activeId?: string | undefined;
  onClear: () => void;
}) {
  const docs = tree.docs.filter((d) => d.tags.includes(tag));
  return (
    <div className="px-2 pb-4">
      <div className="mx-1 mb-2 flex items-center justify-between gap-2 px-1 text-sm">
        <span className="text-muted-foreground">Tagged</span>
        <TagPill tag={tagOf(tree, tag)} active onRemove={onClear} />
      </div>
      {docs.map((d) => (
        <DocRow key={d.id} orgId={orgId} doc={d} active={d.id === activeId} depth={0} showFolder />
      ))}
    </div>
  );
}

/** Docs other organisations share with this one: the same live docs, listed apart from this organisation's folders. */
function SharedDocs({ orgId, docs, activeId }: { orgId: string; docs: SharedDoc[]; activeId?: string | undefined }) {
  return (
    <div className="border-t px-2 py-3">
      <h2 className="mb-1 flex items-center gap-1.5 px-2 text-xs font-semibold tracking-wide text-muted-foreground uppercase">
        <Building2 className="size-3.5" />
        Shared with us
      </h2>
      {docs.map((d) => (
        <Link
          key={d.id}
          to={docPath(orgId, d.id)}
          className={cn(
            "flex items-center gap-1.5 rounded-md px-2 py-1 text-sm",
            d.id === activeId ? "bg-primary/12 font-medium text-foreground" : "text-foreground/85 hover:bg-muted",
          )}
          title={`From ${d.from.name}${d.canEdit ? "" : " (read only)"}`}
        >
          <DocIcon
            icon={d.icon}
            kind={d.kind}
            color={d.color}
            className={cn("size-3.5 shrink-0", !d.color && "text-muted-foreground")}
          />
          <span className="min-w-0 flex-1 truncate">{d.title}</span>
          <span className="max-w-24 shrink-0 truncate text-xs text-muted-foreground">{d.from.name}</span>
        </Link>
      ))}
    </div>
  );
}

/** Every tag with its count; click one to show only its docs (again to show all). */
function TagList({
  tags,
  active,
  onTag,
}: {
  tags: DocTagInfo[];
  active: string | null;
  onTag: (tag: string | null) => void;
}) {
  return (
    <div className="border-t px-3 py-4">
      <h2 className="mb-2 text-xs font-semibold tracking-wide text-muted-foreground uppercase">Tags</h2>
      <div className="flex flex-wrap gap-1.5">
        {tags.map((t) => (
          <TagPill key={t.tag} tag={t} active={active === t.tag} onClick={() => onTag(active === t.tag ? null : t.tag)}>
            <span className="opacity-60">{t.count}</span>
          </TagPill>
        ))}
      </div>
    </div>
  );
}
