import type { PerformanceFeatureResponse, PerformanceStatsResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pinmeld/ui/components/table";
import { cn } from "@pinmeld/ui/lib/utils";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { ChevronRight, RefreshCw } from "lucide-react";
import { useState } from "react";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";

const WINDOWS = [
  { minutes: 15, label: "Last 15 minutes" },
  { minutes: 60, label: "Last hour" },
  { minutes: 360, label: "Last 6 hours" },
  { minutes: 1440, label: "Last 24 hours" },
];

/** 0.4 ms, 12 ms, 1.2 s, 3.5 min. */
function duration(ms: number): string {
  if (ms < 10) return `${ms.toFixed(1)} ms`;
  if (ms < 1000) return `${Math.round(ms)} ms`;
  if (ms < 60_000) return `${(ms / 1000).toFixed(1)} s`;
  if (ms < 3_600_000) return `${(ms / 60_000).toFixed(1)} min`;
  return `${(ms / 3_600_000).toFixed(1)} h`;
}

const count = (n: number) => n.toLocaleString();
const percent = (fraction: number) => `${Math.round(fraction * 100)}%`;

/**
 * Admin › Performance: which features the server spends its time on, so the one hitting it hardest stands out. Every
 * request, live message (cursors, doc editing) and background query is timed by the server and kept in memory for a day.
 */
export function PerformanceSection() {
  const [minutes, setMinutes] = useState(60);
  const performance = useQuery({ ...queries.admin.performance(minutes), placeholderData: keepPreviousData });
  const [open, setOpen] = useState<string | null>(null);

  const data = performance.data;
  const top = data?.features[0];

  return (
    <section>
      <SectionTitle>Performance</SectionTitle>
      <p className="mb-4 max-w-2xl text-sm text-muted-foreground">
        Where this server's time goes, feature by feature. Every request, live message (cursors and doc editing) and
        background database query is timed. It's kept in memory for a day and starts over when the server restarts.
        Times are end to end, so big uploads and downloads include the time the other end's connection takes.
      </p>

      <div className="mb-4 flex flex-wrap items-center gap-2">
        <NativeSelect
          aria-label="Time window"
          value={String(minutes)}
          onChange={(e) => {
            setMinutes(Number(e.target.value));
            setOpen(null);
          }}
        >
          {WINDOWS.map((w) => (
            <NativeSelectOption key={w.minutes} value={w.minutes}>
              {w.label}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        <Button
          variant="outline"
          size="sm"
          onClick={() => void performance.refetch()}
          disabled={performance.isFetching}
        >
          <RefreshCw className={cn(performance.isFetching && "animate-spin")} />
          Refresh
        </Button>
        {data && (
          <span className="text-xs text-muted-foreground">
            Server started {timeAgo(data.serverStartedAt)}
            {data.from === data.serverStartedAt && ", so this covers less than the window"}
          </span>
        )}
      </div>

      <ErrorText error={performance.error} />
      {!data ? (
        !performance.error && <Loading />
      ) : data.features.length === 0 || !top ? (
        <p className="rounded-xl border p-4 text-sm text-muted-foreground">
          Nothing has been recorded in this window yet.
        </p>
      ) : (
        <>
          <div className="mb-4 grid max-w-3xl gap-3 sm:grid-cols-3">
            <div className="rounded-xl border p-4 sm:col-span-3">
              <p className="text-sm text-muted-foreground">Hitting the server hardest</p>
              <p className="text-lg font-semibold">
                {top.stats.name}
                <span className="ml-2 text-sm font-normal text-muted-foreground">
                  {percent(top.share)} of the server's time · {duration(top.stats.totalMs)} over{" "}
                  {count(top.stats.calls)} calls
                </span>
              </p>
              {top.operations[0] && top.operations.length > 1 && (
                <p className="mt-1 text-sm text-muted-foreground">
                  Mostly <span className="font-mono text-xs text-foreground">{top.operations[0].name}</span> (
                  {percent(top.operations[0].totalMs / Math.max(top.stats.totalMs, 1))} of it)
                </p>
              )}
            </div>
            <Tile label="Calls" value={count(data.calls)} />
            <Tile label="Server time" value={duration(data.totalMs)} />
            <Tile
              label="In the database"
              value={`${duration(data.dbMs)} (${percent(data.totalMs > 0 ? data.dbMs / data.totalMs : 0)})`}
            />
          </div>

          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Feature</TableHead>
                <TableHead className="w-40">Share of time</TableHead>
                <TableHead className="text-right">Total</TableHead>
                <TableHead className="text-right">Calls</TableHead>
                <TableHead className="text-right">Average</TableHead>
                <TableHead className="text-right" title="95% of calls finished within this">
                  95th %
                </TableHead>
                <TableHead className="text-right">Slowest</TableHead>
                <TableHead className="text-right">Database</TableHead>
                <TableHead className="text-right">Errors</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {data.features.map((f) => (
                <FeatureRows
                  key={f.stats.name}
                  feature={f}
                  open={open === f.stats.name}
                  onToggle={() => setOpen(open === f.stats.name ? null : f.stats.name)}
                />
              ))}
            </TableBody>
          </Table>
          <p className="mt-2 text-xs text-muted-foreground">
            Select a feature to see its endpoints and live messages. Background work is database time spent outside any
            request, such as saving doc edits and sending email.
          </p>
        </>
      )}
    </section>
  );
}

function Tile({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-xl border p-4">
      <p className="text-sm text-muted-foreground">{label}</p>
      <p className="text-lg font-semibold tabular-nums">{value}</p>
    </div>
  );
}

function FeatureRows({
  feature,
  open,
  onToggle,
}: {
  feature: PerformanceFeatureResponse;
  open: boolean;
  onToggle: () => void;
}) {
  return (
    <>
      <TableRow className="cursor-pointer" onClick={onToggle} aria-expanded={open}>
        <TableCell className="font-medium">
          <button
            type="button"
            className="flex items-center gap-1 text-left"
            aria-label={`${feature.stats.name}: show endpoints`}
          >
            <ChevronRight className={cn("size-4 shrink-0 transition-transform", open && "rotate-90")} />
            {feature.stats.name}
          </button>
        </TableCell>
        <TableCell>
          <div className="flex items-center gap-2">
            <div className="h-2 w-24 overflow-hidden rounded-full bg-muted">
              <div
                className="h-full rounded-full bg-primary"
                style={{ width: `${Math.max(1, feature.share * 100)}%` }}
              />
            </div>
            <span className="text-xs tabular-nums text-muted-foreground">{percent(feature.share)}</span>
          </div>
        </TableCell>
        <StatCells stats={feature.stats} />
      </TableRow>
      {open &&
        feature.operations.map((o) => (
          <TableRow key={o.name} className="bg-muted/40 text-xs">
            <TableCell className="max-w-md truncate pl-8 font-mono" title={o.name}>
              {o.name}
            </TableCell>
            <TableCell className="tabular-nums text-muted-foreground">
              {percent(feature.stats.totalMs > 0 ? o.totalMs / feature.stats.totalMs : 0)} of {feature.stats.name}
            </TableCell>
            <StatCells stats={o} />
          </TableRow>
        ))}
    </>
  );
}

function StatCells({ stats }: { stats: PerformanceStatsResponse }) {
  return (
    <>
      <TableCell className="text-right tabular-nums">{duration(stats.totalMs)}</TableCell>
      <TableCell className="text-right tabular-nums">{count(stats.calls)}</TableCell>
      <TableCell className="text-right tabular-nums">{duration(stats.averageMs)}</TableCell>
      <TableCell className="text-right tabular-nums">{duration(stats.p95Ms)}</TableCell>
      <TableCell className="text-right tabular-nums">{duration(stats.maxMs)}</TableCell>
      <TableCell className="text-right tabular-nums" title={`${count(stats.dbQueries)} queries`}>
        {duration(stats.dbMs)}
      </TableCell>
      <TableCell className={cn("text-right tabular-nums", stats.failed > 0 && "text-destructive")}>
        {count(stats.failed)}
      </TableCell>
    </>
  );
}
