import { Button } from "@pinmeld/ui/components/button";
import { useEffect, useState } from "react";
import { type StateResponse, send } from "@/lib/messages";
import { activeTabId, requestSiteAccess } from "./browser";
import { CommentIcon, CursorIcon, MapIcon } from "./icons";
import { Notifications } from "./Notifications";
import { ConnectAssistant, ErrorText, Hint, OpenDocs, ScreenshotAccess } from "./parts";

const OFF_LIMITS = "(browser pages and extension stores are off limits)";

type Me = NonNullable<StateResponse["me"]>;

/** The main screen: comment on this page, live cursors, notifications and docs. */
export function SignedIn({
  state,
  me,
  onSettings,
  onSignedOut,
}: {
  state: StateResponse;
  me: Me;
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
      {/* Hidden while an administrator has turned live cursors off. */}
      {me.features.liveCursors && <LiveCursors onError={setError} />}
      <ScreenshotAccess />
      <Notifications />
      {/* Hidden while an administrator has turned site maps (or docs) off. */}
      {me.features.siteMaps && <MapThisSite />}
      {/* Hidden while an administrator has turned docs off. */}
      {me.features.docs && state.serverUrl && <OpenDocs serverUrl={state.serverUrl} organizations={me.organizations} />}
      {/* Hidden while an administrator has turned AI assistants off. */}
      {me.features.mcp && state.serverUrl && <ConnectAssistant serverUrl={state.serverUrl} />}
      <ErrorText>{error}</ErrorText>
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
      title={
        live
          ? "People in your organisations who are on this page with live cursors on see your pointer and selections. Only this tab shares."
          : "See the pointers and selections of people in your organisations on the same page, and share yours. Only this tab, until you close it."
      }
      onClick={() => void toggle()}
    >
      {live ? (
        <span aria-hidden className="size-2 rounded-full bg-[#0ACF83] shadow-[0_0_0_3px_rgb(10_207_131/0.2)]" />
      ) : (
        <CursorIcon />
      )}
      {live ? "Stop live cursors on this tab" : "Live cursors on this tab"}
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
    <div className="mt-1 flex items-center justify-between border-t pt-3">
      <Button variant="ghost" size="sm" onClick={onSettings}>
        Settings
      </Button>
      <Button
        variant={paused ? "default" : "ghost"}
        size="sm"
        title={paused ? undefined : "Hide Pinmeld on every page and stop it running, until you resume"}
        onClick={() => void setPaused(!paused)}
      >
        {paused ? "Resume" : "Pause"}
      </Button>
      <Button variant="ghost" size="sm" onClick={() => void signOut()}>
        Sign out
      </Button>
    </div>
  );
}
