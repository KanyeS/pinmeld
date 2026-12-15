import type { ReactNode } from "react";
import type { Me } from "@/lib/api";
import type { TourStep } from "./Tour";

/*
 * A tour of each main page: a bubble on each of its main buttons, saying what it's for. Targets are CSS selectors;
 * a step whose element isn't on screen (a button only editors get, a feature that's off) is left out by itself.
 * Prefer `[data-tour="…"]` on the element over its classes or labels, which change for other reasons.
 */

export type PageTourId = "docs" | "board" | "kanban" | "site" | "sitemap" | "comments" | "tasks" | "sites" | "graph";

function P({ children }: { children: ReactNode }) {
  return <p className="text-sm leading-relaxed [&:not(:first-child)]:mt-2">{children}</p>;
}

function List({ children }: { children: ReactNode }) {
  return (
    <ul className="mt-2 list-disc space-y-1 pl-5 text-sm leading-relaxed marker:text-muted-foreground">{children}</ul>
  );
}

function Kbd({ children }: { children: ReactNode }) {
  return <kbd className="rounded-md border bg-muted px-1.5 py-0.5 font-mono text-xs">{children}</kbd>;
}

const tour = (target: string) => `[data-tour="${target}"]`;

/** The org picker on the Comments, Tasks and Sites lists. */
const orgScope: TourStep = {
  id: "org-scope",
  target: tour("org-scope"),
  title: "Which organisations",
  body: <P>This list shows the organisation you're in. Pick others, or all of yours, to see theirs too.</P>,
};

function docs(me: Me): TourStep[] {
  const f = me.features;
  const kinds = ["docs", "folders", f.boards && "boards", f.kanban && "kanbans", f.sites && "hosted sites"].filter(
    Boolean,
  );
  return [
    {
      id: "tree",
      target: ".docs-sidebar",
      title: "Your organisation's docs",
      body: (
        <>
          <P>Every doc, in folders, with a section for each product's own docs. Drag a doc onto a folder to move it.</P>
          <P>Tags and Deleted docs are at the bottom.</P>
        </>
      ),
    },
    {
      id: "find",
      target: tour("docs-find"),
      title: "Find a doc",
      body: (
        <P>
          Search titles, the words in docs and #tags, or type a new title to create one. Press <Kbd>/</Kbd> anywhere in
          docs.
        </P>
      ),
    },
    {
      id: "graph",
      target: tour("docs-graph"),
      title: "Graph of links",
      body: <P>Every doc, tag and page comment as a dot, with lines where they link to each other.</P>,
    },
    {
      id: "add",
      target: ".docs-sidebar [data-tour='docs-add']",
      title: "Add",
      body: (
        <P>
          Make {kinds.slice(0, -1).join(", ")} or {kinds.at(-1)}, or start from a template. Import brings in Markdown
          files, or a zip of them from Obsidian, Notion or a wiki.
        </P>
      ),
    },
    {
      id: "title",
      target: 'main [aria-label="Title"]',
      title: "Title and icon",
      body: <P>Click the title to rename the doc, and the icon beside it to pick another icon and colour.</P>,
    },
    {
      id: "mode",
      target: tour("doc-mode"),
      title: "Read or edit",
      body: (
        <P>
          Docs open ready to read. Edit to change it: everyone editing sees each other's changes as they type, and it
          saves by itself.
        </P>
      ),
    },
    {
      id: "cheat-sheet",
      target: 'main [aria-label="Markdown cheat sheet"]',
      title: "Markdown cheat sheet",
      body: (
        <P>
          Headings, lists, tables, <code className="rounded bg-muted px-1">[[links]]</code>, #tags and everything else a
          doc can hold, with buttons to put them in.
        </P>
      ),
    },
    {
      id: "links",
      target: tour("doc-links"),
      title: "Links and outline",
      body: <P>The doc's headings, what it links to, and the docs and comments that link back to it.</P>,
    },
    {
      id: "more",
      target: tour("doc-more"),
      title: "More",
      body: (
        <List>
          <li>History: every version, and who changed what.</li>
          <li>Copy it, or make it a template.</li>
          <li>Export as Markdown, PDF, a web page or a zip.</li>
          {f.sharing && <li>Share it publicly, or with another organisation.</li>}
          <li>Lock it against edits, or delete it.</li>
        </List>
      ),
    },
  ];
}

function board(me: Me): TourStep[] {
  const f = me.features;
  return [
    {
      id: "draw",
      target: tour("board-draw"),
      title: "Draw",
      body: (
        <P>
          Pick a tool to draw shapes, arrows and text. The lock keeps the tool after drawing, and the grid snaps what
          you move.
        </P>
      ),
    },
    {
      id: "add",
      target: tour("board-add"),
      title: "Add to the board",
      body: (
        <P>
          A sticky note (or double-click the board), a doc as a card, a column, a link to a web page, a picture
          {f.dataSources ? ", or a chart of live data" : ""}.
        </P>
      ),
    },
    {
      id: "links",
      target: tour("board-show"),
      title: "Show links and comments",
      body: (
        <P>
          Arrows between docs on the board that link to each other with{" "}
          <code className="rounded bg-muted px-1">[[links]]</code>, and the page comments those docs link to.
        </P>
      ),
    },
    {
      id: "undo",
      target: tour("board-undo"),
      title: "Undo and redo",
      body: (
        <P>
          Your own changes, one at a time: <Kbd>Ctrl Z</Kbd> and <Kbd>Ctrl Shift Z</Kbd>.
        </P>
      ),
    },
    {
      id: "canvas",
      target: ".board-canvas",
      title: "The board",
      body: (
        <P>
          Edited live with everyone who has it open. Scroll to move around, and hold <Kbd>Ctrl</Kbd> while scrolling to
          zoom. With the Select tool, drag a box around things to pick several.
        </P>
      ),
    },
    {
      id: "history",
      target: tour("history"),
      title: "History",
      body: <P>Every version of the board, step by step, and who changed what.</P>,
    },
    {
      id: "export",
      target: tour("export"),
      title: "Export",
      body: <P>As a picture, an animation of how it was built, a PDF, an outline, or for Excalidraw.</P>,
    },
  ];
}

function kanban(me: Me): TourStep[] {
  return [
    {
      id: "columns",
      target: ".kanban-header-row",
      title: "Columns",
      body: (
        <P>
          Each column's menu renames it, limits how many tasks it holds, says whether it counts as to do, doing or done,
          and moves it. + adds a column.
        </P>
      ),
    },
    {
      id: "create",
      target: ".kanban-quick-add",
      title: "Create a task",
      body: (
        <P>
          Type a title and press Enter. Click a task to open its details (description, assignees, due date, tags,
          sub-tasks), and drag it to another column as the work moves.
        </P>
      ),
    },
    {
      id: "search",
      target: ".kanban-search",
      title: "Search",
      body: <P>Only the tasks whose key, title or description has these words.</P>,
    },
    {
      id: "people",
      target: ".kanban-filter-people",
      title: "Filters",
      body: <P>Only the tasks assigned to these people. The menus beside it filter by tag, type and priority.</P>,
    },
    {
      id: "group",
      target: 'label[for="kanban-group-by"]',
      title: "Group by",
      body: <P>Split the board into rows: one per assignee, or one per epic.</P>,
    },
    {
      id: "settings",
      target: tour("kanban-settings"),
      title: "Settings",
      body: (
        <P>
          How its tasks are numbered{me.features.issueTrackers ? ", and keeping it in step with a Jira project" : ""}.
        </P>
      ),
    },
    {
      id: "history",
      target: tour("history"),
      title: "History",
      body: <P>Every change to the kanban, and who made it.</P>,
    },
    {
      id: "export",
      target: tour("export"),
      title: "Export",
      body: <P>As a spreadsheet, Markdown, a PDF or a web page.</P>,
    },
  ];
}

function site(me: Me): TourStep[] {
  const steps: (TourStep | false | undefined)[] = [
    {
      id: "upload",
      target: tour("site-upload"),
      title: "Upload a version",
      body: (
        <P>
          Drop a zip of the built site here: the build folder, with an index.html at the top. Each upload is a new
          version, and goes live once it passes the checks.
        </P>
      ),
    },
    {
      id: "open",
      target: tour("site-open"),
      title: "Open the site",
      body: <P>Opens it in a new tab, to comment on with the Pinmeld extension like any other page.</P>,
    },
    me.features.siteMaps && {
      id: "map",
      target: tour("site-map"),
      title: "Map the site",
      body: <P>Follows its links to every page, marking broken links and accessibility problems.</P>,
    },
    {
      id: "versions",
      target: tour("site-versions"),
      title: "Versions",
      body: <P>Every upload. Put an older one live again if the newest has a problem.</P>,
    },
  ];
  return steps.filter((s): s is TourStep => !!s);
}

const sitemap: TourStep[] = [
  {
    id: "run",
    target: 'main select[aria-label="Run"]',
    title: "Runs",
    body: <P>Each time the site was mapped. Pick an older run to see the site as it was then.</P>,
  },
  {
    id: "again",
    target: tour("sitemap-again"),
    title: "Run it again",
    body: <P>Maps the site again with the Pinmeld extension, in your browser. The runs before are kept, to compare.</P>,
  },
  {
    id: "server",
    target: tour("sitemap-server"),
    title: "On the server",
    body: <P>Maps it from Pinmeld's server instead, now or on a schedule, without your browser.</P>,
  },
  {
    id: "tabs",
    target: 'main [role="tablist"]',
    title: "Diagram, report, changes and pages",
    body: (
      <List>
        <li>Diagram: every page and the links between them.</li>
        <li>Report: broken links and accessibility problems.</li>
        <li>Changes: what's different since the run before.</li>
        <li>Pages: every page, with its details.</li>
      </List>
    ),
  },
];

const comments: TourStep[] = [
  orgScope,
  {
    id: "pages",
    target: tour("pages-list"),
    title: "Pages with comments",
    body: (
      <P>
        Each web page people have commented on, with how many are still open. Open one to read its comments, reply and
        resolve them.
      </P>
    ),
  },
];

const tasks: TourStep[] = [
  orgScope,
  {
    id: "views",
    target: 'main [role="tablist"]',
    title: "Yours, or no one's",
    body: <P>The tasks assigned to you on every kanban, or the ones nobody has picked up yet.</P>,
  },
];

const sites: TourStep[] = [
  orgScope,
  {
    id: "filter",
    target: '[aria-label="Filter sites"]',
    title: "Find a site",
    body: <P>By name, description or organisation.</P>,
  },
  {
    id: "show",
    target: 'select[aria-label="Show"]',
    title: "Show",
    body: <P>Only sites with open comments, with warnings, blocked, or with nothing uploaded yet.</P>,
  },
];

const graph: TourStep[] = [
  {
    id: "search",
    target: '[aria-label="Search docs, tags and comments in the graph"]',
    title: "Search the graph",
    body: <P>Find a doc, tag or comment and jump to it.</P>,
  },
  {
    id: "controls",
    target: tour("graph-options"),
    title: "What it shows",
    body: <P>Page comments and tags as dots too, titles always on, the size of the dots and the space between them.</P>,
  },
  {
    id: "canvas",
    target: tour("graph-canvas"),
    title: "The graph",
    body: <P>Click a dot to open it, drag dots about, and scroll to zoom.</P>,
  },
];

/** The steps of a page's tour, for this person on this server; undefined for a tour there isn't. */
export function pageTourSteps(id: string, me: Me): TourStep[] | undefined {
  switch (id as PageTourId) {
    case "docs":
      return docs(me);
    case "board":
      return board(me);
    case "kanban":
      return kanban(me);
    case "site":
      return site(me);
    case "sitemap":
      return sitemap;
    case "comments":
      return comments;
    case "tasks":
      return tasks;
    case "sites":
      return sites;
    case "graph":
      return graph;
    default:
      return undefined;
  }
}
