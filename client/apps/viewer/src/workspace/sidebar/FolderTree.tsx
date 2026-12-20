import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { Input } from "@pinmeld/ui/components/input";
import { cn } from "@pinmeld/ui/lib/utils";
import {
  ChevronDown,
  ChevronRight,
  FilePlus2,
  Folder,
  FolderPlus,
  Globe,
  LayoutDashboard,
  Lock,
  type LucideIcon,
  Pencil,
  Plus,
  SquareKanban,
  Trash2,
  Upload,
} from "lucide-react";
import { type DragEvent, type FormEvent, type ReactNode, useRef, useState } from "react";
import { DocIcon } from "@/components/docIcons";
import { DRAG_DOC, DRAG_FOLDER, DRAG_SPACE, type Draft, type FolderNode, INDENT_PX, isEmpty } from "@/docs/folders";
import { pathOf } from "@/docs/links";
import { type DocSummary, docPath } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { Link } from "@/lib/router";

export interface FolderTreeProps {
  /** The space these folders are in: a product's id, or null for General. */
  space: string | null;
  node: FolderNode;
  depth: number;
  orgId: string;
  activeId?: string | undefined;
  open: Set<string>;
  toggle: (path: string) => void;
  draft: Draft;
  setDraft: (draft: Draft) => void;
  canEdit: boolean;
  onSubmitDraft: (value: string) => void;
  onDrop: (folder: string) => (e: DragEvent) => void;
  onDeleteFolder: (path: string) => void;
  /** Opens the import dialog for a folder. */
  onImport: (folder: string) => void;
  /** Templates new docs can start from, offered in the add menus. */
  templates: DocSummary[];
}

/** A folder's contents: its folders (each with its own contents when open), then its docs. */
export function FolderChildren(props: FolderTreeProps) {
  const { node, depth, orgId, activeId, canEdit } = props;
  return (
    <>
      {node.folders.map((folder) => (
        <FolderItem key={folder.path} {...props} folder={folder} />
      ))}
      {node.docs.map((doc) => (
        <DocRow key={doc.id} orgId={orgId} doc={doc} active={doc.id === activeId} depth={depth} draggable={canEdit} />
      ))}
    </>
  );
}

/** One folder: its row (or the box to rename it), and when open, a new doc/folder box and its contents. */
function FolderItem(props: FolderTreeProps & { folder: FolderNode }) {
  const { folder, depth, open, draft, setDraft, onSubmitDraft } = props;
  const isOpen = open.has(folder.path.toLowerCase());
  const renaming = draft?.kind === "rename" && draft.path === folder.path;
  const creatingHere = draft && draft.kind !== "rename" && draft.parent === folder.path;
  return (
    <div>
      {renaming ? (
        <DraftInput
          kind="folder"
          depth={depth}
          initial={folder.name}
          onSubmit={onSubmitDraft}
          onCancel={() => setDraft(null)}
        />
      ) : (
        <FolderRow {...props} isOpen={isOpen} />
      )}
      {isOpen && (
        <>
          {creatingHere && (
            <DraftInput kind={draft.kind} depth={depth + 1} onSubmit={onSubmitDraft} onCancel={() => setDraft(null)} />
          )}
          <FolderChildren {...props} node={folder} depth={depth + 1} />
        </>
      )}
    </div>
  );
}

/** A folder's row: open/close it, drag it, drop docs and folders on it; on hover, new doc/folder, rename and delete. */
function FolderRow({
  templates,
  space,
  folder,
  depth,
  isOpen,
  toggle,
  setDraft,
  canEdit,
  onDrop,
  onDeleteFolder,
  onImport,
}: FolderTreeProps & { folder: FolderNode; isOpen: boolean }) {
  const createHere = (kind: NewKind, template?: DocSummary) => {
    setDraft({ kind, parent: folder.path, template });
    if (!isOpen) toggle(folder.path);
  };
  const Chevron = isOpen ? ChevronDown : ChevronRight;
  return (
    <div
      className="group flex items-center rounded-md hover:bg-muted"
      style={{ paddingLeft: depth * INDENT_PX }}
      draggable={canEdit}
      onDragStart={(e) => {
        e.dataTransfer.setData(DRAG_FOLDER, folder.path);
        e.dataTransfer.setData(DRAG_SPACE, space ?? "");
      }}
      onDragOver={(e) => e.preventDefault()}
      onDrop={(e) => {
        e.stopPropagation();
        onDrop(folder.path)(e);
      }}
    >
      <button
        type="button"
        className="flex min-w-0 flex-1 items-center gap-1.5 px-1.5 py-1 text-left text-sm"
        onClick={() => toggle(folder.path)}
      >
        <Chevron className="size-3.5 shrink-0 text-muted-foreground" />
        <Folder className="size-4 shrink-0 text-muted-foreground" />
        <span className="truncate">{folder.name}</span>
      </button>
      {canEdit && (
        <span className="hidden shrink-0 items-center pr-1 group-hover:flex has-data-popup-open:flex">
          <AddMenu
            small
            where="in this folder"
            templates={templates}
            onCreate={createHere}
            onImport={() => onImport(folder.path)}
          />
          <IconButton small title="Rename" onClick={() => setDraft({ kind: "rename", path: folder.path })}>
            <Pencil />
          </IconButton>
          {isEmpty(folder) && (
            <IconButton small title="Delete empty folder" onClick={() => onDeleteFolder(folder.path)}>
              <Trash2 />
            </IconButton>
          )}
        </span>
      )}
    </div>
  );
}

/** A doc in the sidebar: its icon and title, linked; draggable into folders. */
export function DocRow({
  orgId,
  doc,
  active,
  depth,
  draggable,
  showFolder,
}: {
  orgId: string;
  doc: DocSummary;
  active: boolean;
  depth: number;
  draggable?: boolean;
  showFolder?: boolean;
}) {
  return (
    <Link
      to={docPath(orgId, doc.id)}
      data-list-item
      draggable={draggable}
      onDragStart={(e) => e.dataTransfer.setData(DRAG_DOC, doc.id)}
      className={cn(
        "flex items-center gap-1.5 rounded-md px-1.5 py-1 text-sm",
        active ? "bg-primary/12 font-medium text-foreground" : "text-foreground/85 hover:bg-muted",
      )}
      style={{ paddingLeft: depth * INDENT_PX + 22 }}
      title={pathOf(doc)}
    >
      <DocIcon
        icon={doc.icon}
        kind={doc.kind}
        color={doc.color}
        className={cn("size-3.5 shrink-0", !doc.color && "text-muted-foreground")}
      />
      <span className="truncate">{doc.title}</span>
      {doc.isLocked && (
        <span className="shrink-0 text-muted-foreground" title="Locked: only Managers, Admins and Owners can change it">
          <Lock className="size-3" aria-label="Locked" />
        </span>
      )}
      {showFolder && doc.folder && (
        <span className="ml-auto truncate pl-2 text-xs text-muted-foreground">{doc.folder}</span>
      )}
    </Link>
  );
}

/** A box for a new doc's title or a folder's name. Enter saves; Escape cancels; leaving it saves if it changed. */
export function DraftInput({
  kind,
  depth,
  initial = "",
  onSubmit,
  onCancel,
}: {
  kind: "doc" | "board" | "kanban" | "site" | "folder";
  depth: number;
  initial?: string;
  onSubmit: (value: string) => void;
  onCancel: () => void;
}) {
  const [value, setValue] = useState(initial);
  const done = useRef(false); // Enter submits; the blur that follows mustn't submit again
  const finish = (submitIt: boolean) => {
    if (done.current) return;
    done.current = true;
    if (submitIt) onSubmit(value);
    else onCancel();
  };
  const submit = (e: FormEvent) => {
    e.preventDefault();
    finish(true);
  };
  return (
    <form onSubmit={submit} className="py-0.5" style={{ paddingLeft: depth * INDENT_PX + 4 }}>
      <Input
        autoFocus
        className="h-7 text-sm"
        placeholder={DRAFT_LABELS[kind].placeholder}
        aria-label={DRAFT_LABELS[kind].label}
        value={value}
        maxLength={200}
        onChange={(e) => setValue(e.target.value)}
        onBlur={() => finish(value.trim() !== "" && value !== initial)}
        onKeyDown={(e) => e.key === "Escape" && finish(false)}
      />
    </form>
  );
}

const DRAFT_LABELS: Record<"doc" | "board" | "kanban" | "site" | "folder", { placeholder: string; label: string }> = {
  doc: { placeholder: "Doc title", label: "New doc title" },
  board: { placeholder: "Board title", label: "New board title" },
  kanban: { placeholder: "Kanban title", label: "New kanban title" },
  site: { placeholder: "Site title", label: "New hosted site title" },
  folder: { placeholder: "Folder name", label: "Folder name" },
};

/** A small icon-only button in the sidebar, labelled by its title. */
export function IconButton({
  title,
  onClick,
  children,
  small,
  tour,
}: {
  title: string;
  onClick: () => void;
  children: ReactNode;
  small?: boolean;
  /** What a page tour calls it, to point at it. */
  tour?: string;
}) {
  return (
    <Button
      type="button"
      variant="ghost"
      size="icon"
      className={small ? "size-6 [&_svg]:size-3.5" : "size-8"}
      title={title}
      aria-label={title}
      data-tour={tour}
      onClick={onClick}
    >
      {children}
    </Button>
  );
}

type NewKind = "doc" | "board" | "kanban" | "site" | "folder";

/** What the add menu offers, in order, with a line on what each is for. */
const ADD_OPTIONS: {
  kind: NewKind;
  label: string;
  description: string;
  icon: LucideIcon;
  feature?: "boards" | "kanban" | "sites";
}[] = [
  { kind: "doc", label: "Doc", description: "A page of text, edited live together", icon: FilePlus2 },
  {
    kind: "board",
    label: "Board",
    description: "A whiteboard for shapes, notes and diagrams",
    icon: LayoutDashboard,
    feature: "boards",
  },
  {
    kind: "kanban",
    label: "Kanban",
    description: "Cards in columns, for tracking work",
    icon: SquareKanban,
    feature: "kanban",
  },
  {
    kind: "site",
    label: "Hosted site",
    description: "Upload a built prototype to share and comment on",
    icon: Globe,
    feature: "sites",
  },
  { kind: "folder", label: "Folder", description: "Group docs together", icon: FolderPlus },
];

/** One "+" button that opens a menu of everything that can be created, plus import. */
export function AddMenu({
  onCreate,
  onImport,
  templates,
  small,
  where,
}: {
  /** With a template: a new doc (or board) copied from it. */
  onCreate: (kind: NewKind, template?: DocSummary) => void;
  onImport: () => void;
  templates: DocSummary[];
  small?: boolean;
  /** Added to the button's title, e.g. "in this folder". */
  where?: string;
}) {
  const { me } = useMe();
  const title = where ? `Add ${where}` : "Add";
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className={small ? "size-6 [&_svg]:size-3.5" : "size-8"}
            title={title}
            aria-label={title}
            data-tour="docs-add"
          />
        }
      >
        <Plus />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="w-72">
        {ADD_OPTIONS.filter((o) => !o.feature || me.features[o.feature]).map(
          ({ kind, label, description, icon: Icon }) => (
            <AddItem key={kind} icon={Icon} label={label} description={description} onClick={() => onCreate(kind)} />
          ),
        )}
        {templates.length > 0 && (
          <>
            <DropdownMenuSeparator />
            <DropdownMenuLabel>From template</DropdownMenuLabel>
            {templates.map((t) => (
              <DropdownMenuItem key={t.id} onClick={() => onCreate(t.kind === "board" ? "board" : "doc", t)}>
                <DocIcon
                  icon={t.icon}
                  kind={t.kind}
                  color={t.color}
                  className={cn("shrink-0", !t.color && "text-muted-foreground")}
                />
                <span className="truncate">{t.title}</span>
              </DropdownMenuItem>
            ))}
          </>
        )}
        <DropdownMenuSeparator />
        <AddItem
          icon={Upload}
          label="Import"
          description="Markdown, Notion or Obsidian exports, kanban CSVs, boards"
          onClick={onImport}
        />
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

function AddItem({
  icon: Icon,
  label,
  description,
  onClick,
}: {
  icon: LucideIcon;
  label: string;
  description: string;
  onClick: () => void;
}) {
  return (
    <DropdownMenuItem className="items-start gap-2.5 py-2" onClick={onClick}>
      <Icon className="mt-0.5 text-muted-foreground" />
      <span className="flex min-w-0 flex-col">
        <span className="font-medium">{label}</span>
        <span className="text-xs text-muted-foreground">{description}</span>
      </span>
    </DropdownMenuItem>
  );
}
