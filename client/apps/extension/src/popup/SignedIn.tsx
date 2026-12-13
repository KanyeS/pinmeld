import { Button } from "@pinmeld/ui/components/button";
import { useEffect, useState } from "react";
import { type StateResponse, send } from "@/lib/messages";
import { activeTabId, openInNewTab, requestSiteAccess } from "./browser";
import { CommentIcon, CursorIcon, GearIcon, MapIcon, PauseIcon, PlayIcon } from "./icons";
import { Notifications, type useInbox } from "./Notifications";
import { ConnectAssistant, ErrorText, Hint, ScreenshotAccess } from "./parts";

const OFF_LIMITS = "(browser pages and extension stores are off limits)";

type Me = NonNullable<StateResponse["me"]>;

/** What the main screen shows: this page's tools, the notifications (the bell) or the organisations to open (Open Pinmeld). */
export type Panel = "tools" | "inbox" | "orgs";

/** The main screen, under the header's bell and Open Pinmeld: this page's tools or what those opened, then the footer. */
export function SignedIn({
  state,
  me,
  panel,
  inbox,
  onPanel,
  onSettings,
  onSignedOut,
}: {
  state: StateResponse;
  me: Me;
  panel: Panel;
  inbox: ReturnType<typeof useInbox>;
  onPanel: (panel: Panel) => void;
  onSettings: () => void;
  onSignedOut: () => Promise<void>;
}) {
  const [error, setError] = useState("");
  /** Pausing and resuming, signing out: the popup reads the state again. */
  const footer = <Footer paused={state.paused} onSettings={onSettings} onChanged={onSignedOut} />;

  if (state.paused) {
    return (
      <>
        <p className="font-medium">Pinmeld is paused</p>
        <Hint>
          Nothing runs on the pages you visit and nothing is checked in the background. Comments and notifications come
          back when you resume. Pages you had open before pausing are cleared until they reload.
        </Hint>
        {footer}
      </>
    );
  }

  if (me.organizations.length === 0) {
    return (
      <>
        <p>You're signed in, but not a member of any organisation yet. Ask an administrator to invite you.</p>
        {footer}
      </>
    );
  }

  /** Opens the Pinmeld panel on the current page. Its Activity tab holds the activity log. */
  const openPanel = async () => {
    if (!(await requestSiteAccess())) {
      setError("Site access is needed to show comments on pages.");
      return;
    }
    const tabId = await activeTabId();
    if (!tabId) return;
    try {
      await send({ type: "openLive", tabId, view: "comments" });
      window.close();
    } catch {
      setError(`Pinmeld can't open on this page ${OFF_LIMITS}.`);
    }
  };

  if (panel === "inbox") {
    return (
      <>
        <Notifications box={inbox.box} reload={inbox.reload} />
        {footer}
      </>
    );
  }

  if (panel === "orgs" && state.serverUrl) {
    const serverUrl = state.serverUrl;
    return (
      <>
        <h2 className="text-xs font-semibold tracking-wide text-muted-foreground uppercase">Open Pinmeld in</h2>
        <div className="flex flex-col gap-1">
          {/* Organisations first, then the vault, which says it's only yours. */}
          {[...me.organizations]
            .sort((a, b) => Number(!!a.isVault) - Number(!!b.isVault))
            .map((o) => (
              <Button
                key={o.id}
                variant="ghost"
                className="justify-start"
                onClick={() => void openInNewTab(`${serverUrl}/orgs/${encodeURIComponent(o.id)}/docs`)}
              >
                {o.name}
                {o.isVault && <span className="text-muted-foreground">(only you)</span>}
              </Button>
            ))}
        </div>
        <Button variant="link" size="sm" className="self-start px-0" onClick={() => onPanel("tools")}>
          Back
        </Button>
        {footer}
      </>
    );
  }

  return (
    <>
      <Button
        size="lg"
        title="Comments appear on the page for everyone in your projects who has the extension."
        onClick={() => void openPanel()}
      >
        <CommentIcon />
        Comment on this page
      </Button>
      {/* Each hidden while an administrator has turned it off. */}
      {me.features.liveCursors && <LiveCursors onError={setError} />}
      {me.features.siteMaps && <MapThisSite />}
      <ErrorText>{error}</ErrorText>
      <ScreenshotAccess />
      {/* Hidden while an administrator has turned AI assistants off. */}
      {me.features.mcp && state.serverUrl && <ConnectAssistant serverUrl={state.serverUrl} />}
      {footer}
    </>
  );
}

/** Opens the site map page for the current tab's site: it follows the site's links and maps the pages it reaches. */
function MapThisSite() {
  const open = async () => {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    const url = tab?.url && /^https?:/i.test(tab.url) ? tab.url : "";
    await chrome.tabs.create({ url: chrome.runtime.getURL(`sitemap.html?url=${encodeURIComponent(url)}`) });
    window.close();
  };
  return (
    <Button
      variant="outline"
      title="Follow this site's links and map the pages they reach, with broken links and pages keyboard users can't get to"
      onClick={() => void open()}
    >
      <MapIcon />
      Map this site
    </Button>
  );
}

/** Turns live cursors on or off for the current tab only. */
function LiveCursors({ onError }: { onError: (message: string) => void }) {
  const [live, setLive] = useState<boolean | null>(null);
  useEffect(() => {
    void (async () => {
      const tabId = await activeTabId();
      if (tabId !== null) setLive(await send({ type: "presenceState", tabId }).catch(() => false));
    })();
  }, []);

  const toggle = async () => {
    // The permission request has to come first, inside the click.
    if (!live && !(await requestSiteAccess())) {
      onError("Site access is needed to show live cursors on pages.");
      return;
    }
    const tabId = await activeTabId();
    if (tabId === null) return;
    try {
      await send({ type: "setPresence", tabId, on: !live });
      setLive(!live);
      onError("");
    } catch {
      onError(`Live cursors can't run on this page ${OFF_LIMITS}.`);
    }
  };

  return (
    <Button
      variant={live ? "secondary" : "outline"}
      disabled={live === null}
      aria-pressed={live === true}
      title={
        live
          ? "On for this tab: people in your organisations who are on this page with live cursors on see your pointer and selections. Click to stop."
          : "Off for this tab. See the pointers and selections of people in your organisations on the same page, and share yours. Only this tab, until you close it."
      }
      onClick={() => void toggle()}
    >
      {live ? (
        <span aria-hidden className="size-2 rounded-full bg-[#0ACF83] shadow-[0_0_0_3px_rgb(10_207_131/0.2)]" />
      ) : (
        <CursorIcon />
      )}
      Live cursors
    </Button>
  );
}

function Footer({
  paused,
  onSettings,
  onChanged,
}: {
  paused: boolean;
  onSettings: () => void;
  onChanged: () => Promise<void>;
}) {
  const signOut = async () => {
    await send({ type: "signOut" });
    await onChanged();
  };
  const setPaused = async (on: boolean) => {
    await send({ type: "setPaused", on });
    await onChanged();
  };
  return (
    <div className="mt-2 flex items-center justify-between border-t pt-3">
      <div className="flex items-center gap-1">
        <Button variant="ghost" size="icon-sm" aria-label="Settings" title="Settings" onClick={onSettings}>
          <GearIcon />
        </Button>
        {paused ? (
          <Button size="sm" title="Run Pinmeld on pages again" onClick={() => void setPaused(false)}>
            <PlayIcon />
            Resume
          </Button>
        ) : (
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label="Pause Pinmeld"
            title="Pause: hide Pinmeld on every page and stop it running, until you resume"
            onClick={() => void setPaused(true)}
          >
            <PauseIcon />
          </Button>
        )}
      </div>
      <Button variant="ghost" size="sm" onClick={() => void signOut()}>
        Sign out
      </Button>
    </div>
  );
}
