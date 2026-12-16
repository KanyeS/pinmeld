import type { SiteMapRunResponse, SiteMapServerResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { Field, FieldDescription, FieldGroup, FieldLabel, FieldLegend, FieldSet } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Check, Copy, Server, Square } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ErrorText, Loading } from "@/components/Layout";
import { dateTime } from "@/lib/format";
import { useAction } from "@/lib/query";
import { siteMapApi, siteMapQueries } from "./siteMapApi";

const PAGE_LIMITS = [50, 200, 500, 2000] as const;
const DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

/** This browser's time zone, for a new schedule. */
const localZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";

const hhmm = (minute: number) =>
  `${String(Math.floor(minute / 60)).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;

/**
 * Running the map on Pinmeld's server: now, or on a schedule, with a test account or header to sign in. The server's
 * crawler only maps sites that publish the map's line at /.well-known/pinmeld.txt, and Pinmeld's own hosted sites.
 */
export function ServerRunsButton({ docId }: { docId: string }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button variant="outline" onClick={() => setOpen(true)}>
        <Server data-icon="inline-start" />
        On the server
      </Button>
      <Dialog open={open} onOpenChange={setOpen}>
        <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-xl">
          <DialogHeader>
            <DialogTitle>Run on Pinmeld's server</DialogTitle>
            <DialogDescription>
              Pinmeld's server maps the site in its own browser, now or on a schedule, without your computer. Each run
              is added to this map, so the Changes tab shows what's different.
            </DialogDescription>
          </DialogHeader>
          {open && <ServerSettings docId={docId} onDone={() => setOpen(false)} />}
        </DialogContent>
      </Dialog>
    </>
  );
}

function ServerSettings({ docId, onDone }: { docId: string; onDone: () => void }) {
  const server = useQuery(siteMapQueries.server(docId));
  if (server.error) return <ErrorText error={server.error} />;
  if (!server.data) return <Loading />;
  if (!server.data.available)
    return (
      <p className="text-sm text-muted-foreground">
        This Pinmeld doesn't have a crawler set up, so maps run only from the extension. The server's administrator can
        turn it on (the crawler service in the deployment guide).
      </p>
    );
  return <ServerForm docId={docId} server={server.data} onDone={onDone} />;
}

function ServerForm({ docId, server, onDone }: { docId: string; server: SiteMapServerResponse; onDone: () => void }) {
  const client = useQueryClient();
  const action = useAction();
  const [maxPages, setMaxPages] = useState(200);
  const schedule = server.schedule;
  const [kind, setKind] = useState(schedule.kind);
  const [day, setDay] = useState(schedule.day);
  const [time, setTime] = useState(hhmm(schedule.kind === "none" ? 9 * 60 : schedule.minute));
  const [zone] = useState(schedule.kind === "none" ? localZone() : schedule.timeZone);
  const [scheduleMax, setScheduleMax] = useState(schedule.maxPages);
  const login = server.login;
  const [loginKind, setLoginKind] = useState(login.kind);
  const [loginUrl, setLoginUrl] = useState(login.url ?? "");
  const [username, setUsername] = useState(login.username ?? "");
  const [password, setPassword] = useState("");
  const [totp, setTotp] = useState("");
  const [headerName, setHeaderName] = useState(login.headerName ?? "");
  const [headerValue, setHeaderValue] = useState("");
  const [saved, setSaved] = useState(false);

  const refresh = () => client.invalidateQueries({ queryKey: ["sitemaps", docId] });

  const runNow = async () => {
    const queued = await action.run(() => siteMapApi.runOnServer(docId, maxPages));
    if (queued.ok) {
      await refresh();
      onDone();
    }
  };

  const save = async (e: FormEvent) => {
    e.preventDefault();
    setSaved(false);
    const [h = 0, m = 0] = time.split(":").map(Number);
    const result = await action.run(() =>
      siteMapApi.setServer(docId, {
        schedule: { kind, day, minute: h * 60 + m, timeZone: zone, maxPages: scheduleMax },
        login:
          loginKind === "form"
            ? {
                kind: "form",
                url: loginUrl,
                username,
                // Left empty, what's saved stays.
                password: password || null,
                totp: totp || null,
              }
            : loginKind === "header"
              ? { kind: "header", headerName, headerValue: headerValue || null }
              : { kind: "none" },
      }),
    );
    if (result.ok) {
      setPassword("");
      setTotp("");
      setHeaderValue("");
      setSaved(true);
      await refresh();
    }
  };

  return (
    <div className="flex flex-col gap-6 text-sm">
      {!server.hosted && <Verification server={server} />}

      <section className="flex flex-col gap-2">
        <h3 className="font-medium">Run it now</h3>
        <div className="flex flex-wrap items-center gap-2">
          <NativeSelect
            aria-label="How many pages"
            value={String(maxPages)}
            onChange={(e) => setMaxPages(Number(e.target.value))}
            className="w-auto"
          >
            {PAGE_LIMITS.map((n) => (
              <NativeSelectOption key={n} value={String(n)}>
                {n === 2000 ? "Until it's done (up to 2,000 pages)" : `At most ${n} pages`}
              </NativeSelectOption>
            ))}
          </NativeSelect>
          <Button onClick={() => void runNow()} disabled={action.pending}>
            <Server data-icon="inline-start" />
            Run on the server
          </Button>
        </div>
        <p className="text-muted-foreground">
          It waits its turn if the server is mapping something else, then fills in as it goes. Save any changes to
          signing in first.
        </p>
      </section>

      <form className="flex flex-col gap-6" onSubmit={save}>
        <FieldSet>
          <FieldLegend>Schedule</FieldLegend>
          <FieldGroup className="gap-3">
            <div className="flex flex-wrap items-center gap-2">
              <NativeSelect
                aria-label="How often"
                value={kind}
                onChange={(e) => setKind(e.target.value as typeof kind)}
                className="w-auto"
              >
                <NativeSelectOption value="none">Not scheduled</NativeSelectOption>
                <NativeSelectOption value="daily">Every day</NativeSelectOption>
                <NativeSelectOption value="weekly">Every week</NativeSelectOption>
              </NativeSelect>
              {kind === "weekly" && (
                <NativeSelect
                  aria-label="Day"
                  value={String(day)}
                  onChange={(e) => setDay(Number(e.target.value))}
                  className="w-auto"
                >
                  {DAYS.map((d, i) => (
                    <NativeSelectOption key={d} value={String(i)}>
                      on {d}
                    </NativeSelectOption>
                  ))}
                </NativeSelect>
              )}
              {kind !== "none" && (
                <>
                  <label htmlFor="sm-schedule-time">at</label>
                  <Input
                    id="sm-schedule-time"
                    type="time"
                    value={time}
                    onChange={(e) => setTime(e.target.value)}
                    className="w-auto"
                  />
                  <NativeSelect
                    aria-label="Pages per scheduled run"
                    value={String(scheduleMax)}
                    onChange={(e) => setScheduleMax(Number(e.target.value))}
                    className="w-auto"
                  >
                    {PAGE_LIMITS.map((n) => (
                      <NativeSelectOption key={n} value={String(n)}>
                        {n === 2000 ? "until it's done" : `at most ${n} pages`}
                      </NativeSelectOption>
                    ))}
                  </NativeSelect>
                </>
              )}
            </div>
            {kind !== "none" && (
              <FieldDescription>
                {zone} time.
                {server.nextRunAt && schedule.kind !== "none" && ` Next run: ${dateTime(server.nextRunAt)}.`} A quiet
                hour is best: the server is slower for everyone while it maps.
              </FieldDescription>
            )}
          </FieldGroup>
        </FieldSet>

        {!server.hosted && (
          <FieldSet>
            <FieldLegend>Signing in</FieldLegend>
            <FieldGroup className="gap-3">
              <NativeSelect
                aria-label="How to sign in"
                value={loginKind}
                onChange={(e) => setLoginKind(e.target.value as typeof loginKind)}
                className="w-auto"
              >
                <NativeSelectOption value="none">Don't sign in (public pages only)</NativeSelectOption>
                <NativeSelectOption value="form">With a test account</NativeSelectOption>
                <NativeSelectOption value="header">With a header the site accepts</NativeSelectOption>
              </NativeSelect>
              {loginKind === "form" && (
                <>
                  <FieldDescription>
                    Use an account made for testing, never a real person's: the server signs in with it every run, and
                    again if the site signs it out partway through (up to 3 times a run). Sign-in forms with a CAPTCHA,
                    a passkey or single sign-on can't be filled in this way.
                  </FieldDescription>
                  <Field>
                    <FieldLabel htmlFor="sm-login-url">Sign-in page</FieldLabel>
                    <Input
                      id="sm-login-url"
                      type="url"
                      placeholder={`${new URL(server.startUrl).origin}/login`}
                      value={loginUrl}
                      onChange={(e) => setLoginUrl(e.target.value)}
                    />
                  </Field>
                  <Field>
                    <FieldLabel htmlFor="sm-login-user">Username or email</FieldLabel>
                    <Input
                      id="sm-login-user"
                      autoComplete="off"
                      value={username}
                      onChange={(e) => setUsername(e.target.value)}
                    />
                  </Field>
                  <Field>
                    <FieldLabel htmlFor="sm-login-password">Password</FieldLabel>
                    <Input
                      id="sm-login-password"
                      type="password"
                      autoComplete="new-password"
                      placeholder={login.hasPassword ? "Saved. Type a new one to change it." : ""}
                      value={password}
                      onChange={(e) => setPassword(e.target.value)}
                    />
                  </Field>
                  <Field>
                    <FieldLabel htmlFor="sm-login-totp">One-time code secret (optional)</FieldLabel>
                    <Input
                      id="sm-login-totp"
                      autoComplete="off"
                      placeholder={login.hasTotp ? "Saved. Type a new one to change it." : "JBSW Y3DP EHPK 3PXP"}
                      value={totp}
                      onChange={(e) => setTotp(e.target.value)}
                    />
                    <FieldDescription>
                      For an account with two-step sign-in: the key the site shows when you set up an authenticator app.
                    </FieldDescription>
                  </Field>
                </>
              )}
              {loginKind === "header" && (
                <>
                  <FieldDescription>
                    For a site you run: a header it treats as signed in (a test token). It's sent with every request to
                    the site, and never to other sites its pages load from.
                  </FieldDescription>
                  <Field>
                    <FieldLabel htmlFor="sm-header-name">Header</FieldLabel>
                    <Input
                      id="sm-header-name"
                      placeholder="X-Test-Login"
                      value={headerName}
                      onChange={(e) => setHeaderName(e.target.value)}
                    />
                  </Field>
                  <Field>
                    <FieldLabel htmlFor="sm-header-value">Value</FieldLabel>
                    <Input
                      id="sm-header-value"
                      type="password"
                      autoComplete="new-password"
                      placeholder={login.hasHeaderValue ? "Saved. Type a new one to change it." : ""}
                      value={headerValue}
                      onChange={(e) => setHeaderValue(e.target.value)}
                    />
                  </Field>
                </>
              )}
              <FieldDescription>Passwords and secrets are kept encrypted and never shown again.</FieldDescription>
            </FieldGroup>
          </FieldSet>
        )}

        <ErrorText error={action.error} />
        <div className="flex items-center justify-end gap-2">
          {saved && (
            <span className="inline-flex items-center gap-1 text-muted-foreground">
              <Check className="size-4" /> Saved
            </span>
          )}
          <Button type="submit" disabled={action.pending}>
            Save
          </Button>
        </div>
      </form>
    </div>
  );
}

/** What the site must publish before the server maps it. */
function Verification({ server }: { server: SiteMapServerResponse }) {
  const [copied, setCopied] = useState(false);
  return (
    <section className="flex flex-col gap-2 rounded-md border p-3">
      <h3 className="font-medium">First, show the site is yours</h3>
      <p className="text-muted-foreground">
        The server only maps sites that ask it to. Add this line to{" "}
        <a
          href={server.verifyUrl ?? "#"}
          target="_blank"
          rel="noopener noreferrer"
          className="text-primary hover:underline"
        >
          {server.verifyUrl}
        </a>{" "}
        (a plain text file; other lines can stay):
      </p>
      <div className="flex items-center gap-2">
        <code className="truncate rounded bg-muted px-2 py-1">{server.verifyLine}</code>
        <Button
          type="button"
          variant="ghost"
          size="sm"
          onClick={async () => {
            await navigator.clipboard.writeText(server.verifyLine);
            setCopied(true);
            window.setTimeout(() => setCopied(false), 1500);
          }}
        >
          {copied ? <Check data-icon="inline-start" /> : <Copy data-icon="inline-start" />}
          {copied ? "Copied" : "Copy"}
        </Button>
      </div>
      <p className="text-muted-foreground">Each run checks it first, and stops saying so if it's missing.</p>
    </section>
  );
}

/** Stops a server run: a queued one at once, a running one after the page it's on. */
export function StopServerRunButton({ docId, run }: { docId: string; run: SiteMapRunResponse }) {
  const client = useQueryClient();
  const action = useAction();
  if (run.stopRequested) return <span className="text-muted-foreground">· stopping…</span>;
  return (
    <>
      <Button
        variant="ghost"
        size="sm"
        disabled={action.pending}
        onClick={async () => {
          const stopped = await action.run(() => siteMapApi.stop(docId, run.id));
          if (stopped.ok) await client.invalidateQueries({ queryKey: ["sitemaps", docId] });
        }}
      >
        <Square data-icon="inline-start" />
        Stop
      </Button>
      <ErrorText error={action.error} />
    </>
  );
}
