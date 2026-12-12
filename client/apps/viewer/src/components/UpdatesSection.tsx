import type { UpdaterStatus } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { useQuery } from "@tanstack/react-query";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { api } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

/**
 * Updates of Pinmeld itself, for instance administrators: the version running, the newest release, whether releases
 * install by themselves, and the updater that installs them (an opt-in container: `docker compose --profile updates`).
 */
export function UpdatesSection() {
  const updates = useQuery(queries.admin.updates());
  const action = useAction();
  const u = updates.data;

  const setAuto = (auto: boolean) => action.run(() => api.put("/api/admin/updates", { body: { auto } }));
  const check = () => action.run(() => api.post("/api/admin/updates/check"));
  const install = () => action.run(() => api.post("/api/admin/updates/install"));

  if (!u) {
    return (
      <section>
        <SectionTitle>Updates</SectionTitle>
        {updates.error ? <ErrorText error={updates.error} /> : <Loading />}
      </section>
    );
  }

  const hour = `${String(u.installHour).padStart(2, "0")}:00`;
  const updaterReady = u.updater.connected && !u.updater.problem;
  return (
    <section className="max-w-2xl space-y-5">
      <SectionTitle>Updates</SectionTitle>
      <ErrorText error={action.error} />

      <div className="space-y-2 rounded-xl border px-4 py-3 text-sm">
        <p>
          This server runs Pinmeld <span className="font-medium">{u.current}</span>.
        </p>
        {u.checksOff ? (
          <p className="text-muted-foreground">{u.checksOff}</p>
        ) : u.updateAvailable && u.latest ? (
          <p className="flex flex-wrap items-center gap-2">
            <Badge>New</Badge>
            Pinmeld {u.latest.version} is available.
            {u.latest.url && (
              <a href={u.latest.url} target="_blank" rel="noreferrer" className="underline underline-offset-2">
                What's new
              </a>
            )}
          </p>
        ) : (
          <p className="text-muted-foreground">Up to date{u.checkedAt ? `, checked ${timeAgo(u.checkedAt)}` : ""}.</p>
        )}
        <div className="flex flex-wrap gap-2 pt-1">
          {!u.checksOff && (
            <Button variant="outline" size="sm" disabled={action.pending} onClick={() => void check()}>
              Check now
            </Button>
          )}
          {u.updateAvailable && u.latest && updaterReady && !u.installRequested && (
            <Button size="sm" disabled={action.pending} onClick={() => void install()}>
              Install {u.latest.version} now
            </Button>
          )}
        </div>
        {u.installRequested && (
          <p className="text-muted-foreground">
            The updater installs {u.installRequested} within the next few minutes, after backing up the database. The
            server restarts, so people may see it reconnect.
          </p>
        )}
      </div>

      <div className="flex items-start gap-3 rounded-xl border px-4 py-3">
        <Checkbox
          id="updates-auto"
          className="mt-1"
          checked={u.auto}
          disabled={action.pending}
          onCheckedChange={(checked) => void setAuto(checked === true)}
        />
        <label htmlFor="updates-auto" className="min-w-0 flex-1 cursor-pointer text-sm">
          <span className="font-medium">Install updates automatically</span>
          <span className="mt-0.5 block text-muted-foreground">
            Each new release installs at {hour} (server time), after a backup of the database. If a release doesn't
            start properly, the updater goes back to the version before and doesn't try it again by itself.
            Administrators are emailed either way, and when a release comes out.
          </span>
        </label>
      </div>

      <UpdaterCard updater={u.updater} auto={u.auto} />

      {u.lastInstall && (
        <p className="text-sm text-muted-foreground">
          {u.lastInstall.ok
            ? `Updated from ${u.lastInstall.from} to ${u.lastInstall.to} ${timeAgo(u.lastInstall.at)}.`
            : `Couldn't update to ${u.lastInstall.to} ${timeAgo(u.lastInstall.at)}; ${u.lastInstall.from} kept running. ${u.lastInstall.message}`}
        </p>
      )}
    </section>
  );
}

/** Whether the updater (the container that installs releases) is running, and how to add it. */
function UpdaterCard({ updater, auto }: { updater: UpdaterStatus; auto: boolean }) {
  return (
    <div className="space-y-1 rounded-xl border px-4 py-3 text-sm">
      <p className="font-medium">The updater</p>
      {updater.connected && !updater.problem ? (
        <p className="text-muted-foreground">
          Running{updater.seenAt ? `, last asked ${timeAgo(updater.seenAt)}` : ""}
          {updater.image ? ` (${updater.image})` : ""}.
        </p>
      ) : updater.connected ? (
        <p className="text-muted-foreground">Running, but it can't install releases: {updater.problem}</p>
      ) : (
        <div className="space-y-1 text-muted-foreground">
          <p>
            Not running, so releases don't install by themselves{auto ? " even with automatic updates on" : ""}. You'll
            still hear about them.
          </p>
          <p>
            To add it, run the server's image from the registry (
            <code>PINMELD_IMAGE=ghcr.io/kanyes/pinmeld-server</code> with a version) and start the stack with{" "}
            <code>docker compose --profile updates up -d</code>. The updater has access to Docker on the host, which it
            needs to restart the server.
          </p>
        </div>
      )}
    </div>
  );
}
