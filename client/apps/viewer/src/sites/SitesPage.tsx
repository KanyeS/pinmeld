import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyTitle } from "@pinmeld/ui/components/empty";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pinmeld/ui/components/table";
import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, ArrowDown, ArrowUp, ArrowUpDown, Ban, CheckCircle2, ExternalLink, Search } from "lucide-react";
import { useMemo, useState } from "react";
import { DocIcon } from "@/components/docIcons";
import { ErrorText, Loading, Page, PageTitle } from "@/components/Layout";
import { OrgScopePicker } from "@/components/OrgScopePicker";
import { usePageTour } from "@/components/tour/usePageTour";
import { docPath } from "@/lib/docPaths";
import { dateTime, timeAgo } from "@/lib/format";
import { useOrgFilter } from "@/lib/orgs";
import { Link, usePath } from "@/lib/router";
import { type SiteSummary, siteQueries } from "./siteApi";

/** The viewer's address for the list. (/sites/ itself is where the sites are served.) */
export const SITES_PAGE_PATH = "/hosted-sites";

type SortKey = "site" | "org" | "open" | "comments" | "activity";
type Filter = "all" | "open" | "warnings" | "blocked" | "empty";

const total = (s: SiteSummary) => s.openComments + s.resolvedComments;

const compare: Record<SortKey, (a: SiteSummary, b: SiteSummary) => number> = {
  site: (a, b) => a.title.localeCompare(b.title),
  org: (a, b) => a.organizationName.localeCompare(b.organizationName),
  open: (a, b) => a.openComments - b.openComments,
  comments: (a, b) => total(a) - total(b),
  activity: (a, b) => a.lastActivityAt.localeCompare(b.lastActivityAt),
};

const matches: Record<Filter, (s: SiteSummary) => boolean> = {
  all: () => true,
  open: (s) => s.openComments > 0,
  warnings: (s) => s.scanStatus === "warnings",
  blocked: (s) => s.scanStatus === "blocked",
  empty: (s) => s.liveVersion == null,
};

/** Every hosted site in the organisations picked (the one you're in, by default): what each one is, its live version and its comments. */
export function SitesPage() {
  const all = useQuery(siteQueries.list());
  usePageTour("sites", !!all.data);
  const filter = useOrgFilter(usePath());
  const sites = all.data?.filter((s) => filter.shows(s.organizationId, s.projectId ?? null));
  return (
    <Page>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <PageTitle>Sites</PageTitle>
        <OrgScopePicker filter={filter} />
      </div>
      <p className="mb-4 text-muted-foreground">
        Prototypes uploaded to Pinmeld. Open one to comment on it with the extension. New sites are made in an
        organisation's docs.
      </p>
      <ErrorText error={all.error} />
      {!all.data && !all.error && <Loading />}
      {sites?.length === 0 && (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>No hosted sites{all.data?.length ? ` in ${filter.label}` : " yet"}</EmptyTitle>
            <EmptyDescription>
              In an organisation's docs, choose + then "Hosted site" in the sidebar and upload a built prototype as a
              zip.
            </EmptyDescription>
          </EmptyHeader>
          {!!all.data?.length && (
            <EmptyContent>
              <Button variant="outline" size="sm" onClick={() => filter.setScope({ kind: "all" })}>
                Show all organisations
              </Button>
            </EmptyContent>
          )}
        </Empty>
      )}
      {sites && sites.length > 0 && <SitesTable sites={sites} />}
    </Page>
  );
}

function SitesTable({ sites }: { sites: SiteSummary[] }) {
  const [sort, setSort] = useState<{ key: SortKey; desc: boolean }>({ key: "activity", desc: true });
  const [filter, setFilter] = useState<Filter>("all");
  const [query, setQuery] = useState("");
  const showOrg = new Set(sites.map((s) => s.organizationId)).size > 1;

  const shown = useMemo(() => {
    const q = query.trim().toLowerCase();
    const rows = sites.filter(
      (s) =>
        matches[filter](s) &&
        (!q || `${s.title} ${s.description} ${s.organizationName} ${s.folder}`.toLowerCase().includes(q)),
    );
    const by = compare[sort.key];
    return rows.sort((a, b) => (sort.desc ? by(b, a) : by(a, b)) || compare.activity(b, a));
  }, [sites, filter, query, sort]);

  const header = (key: SortKey, label: string, className?: string) => {
    const active = sort.key === key;
    const Icon = !active ? ArrowUpDown : sort.desc ? ArrowDown : ArrowUp;
    return (
      <TableHead className={className} aria-sort={active ? (sort.desc ? "descending" : "ascending") : "none"}>
        <button
          type="button"
          className="inline-flex items-center gap-1 hover:text-foreground"
          onClick={() => setSort(active ? { key, desc: !sort.desc } : { key, desc: key !== "site" && key !== "org" })}
        >
          {label}
          <Icon className={active ? "size-3.5" : "size-3.5 opacity-40"} />
        </button>
      </TableHead>
    );
  };

  const openCount = sites.reduce((n, s) => n + s.openComments, 0);
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <div className="relative min-w-56 flex-1">
          <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input
            className="pl-8"
            placeholder="Filter by name, description or organisation"
            aria-label="Filter sites"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
        </div>
        <NativeSelect aria-label="Show" value={filter} onChange={(e) => setFilter(e.target.value as Filter)}>
          <NativeSelectOption value="all">All sites</NativeSelectOption>
          <NativeSelectOption value="open">With open comments</NativeSelectOption>
          <NativeSelectOption value="warnings">With warnings</NativeSelectOption>
          <NativeSelectOption value="blocked">Blocked</NativeSelectOption>
          <NativeSelectOption value="empty">Nothing uploaded</NativeSelectOption>
        </NativeSelect>
      </div>
      <p className="text-sm text-muted-foreground">
        {shown.length === sites.length
          ? `${sites.length} site${sites.length === 1 ? "" : "s"}`
          : `${shown.length} of ${sites.length} sites`}{" "}
        · {openCount} open comment{openCount === 1 ? "" : "s"} in all
      </p>
      <Table className="table-fixed">
        <TableHeader>
          <TableRow>
            {header("site", "Site")}
            {showOrg && header("org", "Organisation", "w-40")}
            <TableHead className="w-36">Version</TableHead>
            {header("open", "Open", "w-20")}
            {header("comments", "Total", "w-20")}
            {header("activity", "Last activity", "w-32")}
            <TableHead className="w-24">
              <span className="sr-only">Open</span>
            </TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {shown.map((s) => (
            <SiteRow key={s.docId} site={s} showOrg={showOrg} />
          ))}
        </TableBody>
      </Table>
      {shown.length === 0 && <p className="text-sm text-muted-foreground">No sites match.</p>}
    </div>
  );
}

function SiteRow({ site: s, showOrg }: { site: SiteSummary; showOrg: boolean }) {
  return (
    <TableRow data-list-item>
      <TableCell className="align-top whitespace-normal">
        <Link
          to={docPath(s.organizationId, s.docId)}
          className="flex items-center gap-2 font-medium hover:underline"
          title={s.folder ? `${s.folder}/${s.title}` : s.title}
        >
          <DocIcon icon={s.icon} kind="site" color={s.color} className="size-4 shrink-0 text-muted-foreground" />
          <span className="truncate">{s.title}</span>
        </Link>
        {s.description ? (
          <p className="mt-1 line-clamp-2 text-sm text-muted-foreground" title={s.description}>
            {s.description}
          </p>
        ) : (
          <p className="mt-1 text-sm text-muted-foreground/60 italic">No description</p>
        )}
      </TableCell>
      {showOrg && <TableCell className="truncate align-top">{s.organizationName}</TableCell>}
      <TableCell className="align-top">
        <Status site={s} />
      </TableCell>
      <TableCell className="align-top">
        {s.openComments > 0 ? <Badge>{s.openComments}</Badge> : <span className="text-muted-foreground">0</span>}
      </TableCell>
      <TableCell className="align-top text-muted-foreground">{total(s)}</TableCell>
      <TableCell className="align-top text-muted-foreground" title={dateTime(s.lastActivityAt)}>
        {timeAgo(s.lastActivityAt)}
      </TableCell>
      <TableCell className="align-top">
        {s.liveVersion != null && (
          <Button size="sm" variant="outline" render={<a href={s.url} target="_blank" rel="noopener noreferrer" />}>
            <ExternalLink data-icon="inline-start" />
            Open
          </Button>
        )}
      </TableCell>
    </TableRow>
  );
}

function Status({ site: s }: { site: SiteSummary }) {
  if (s.liveVersion == null)
    return (
      <span className="text-sm text-muted-foreground">
        {s.uploadedAt ? (
          <span className="flex items-center gap-1 text-destructive">
            <Ban className="size-3.5" />
            Blocked
          </span>
        ) : (
          "Nothing uploaded"
        )}
      </span>
    );
  const Icon = s.scanStatus === "warnings" ? AlertTriangle : s.scanStatus === "blocked" ? Ban : CheckCircle2;
  return (
    <div className="text-sm">
      <span className="flex items-center gap-1">
        <Icon
          className={
            s.scanStatus === "warnings"
              ? "size-3.5 text-amber-600 dark:text-amber-400"
              : s.scanStatus === "blocked"
                ? "size-3.5 text-destructive"
                : "size-3.5 text-emerald-600 dark:text-emerald-400"
          }
        />
        Version {s.liveVersion}
      </span>
      {s.uploadedBy && (
        <span className="block truncate text-xs text-muted-foreground">by {s.uploadedBy.displayName}</span>
      )}
    </div>
  );
}
