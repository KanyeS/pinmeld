import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { type ReactNode, useCallback, useEffect, useState } from "react";
import { type StateResponse, send } from "@/lib/messages";
import { type Choice, openInNewTab, screenFor } from "./browser";
import { BellIcon, OpenIcon } from "./icons";
import { useInbox } from "./Notifications";
import { ErrorText } from "./parts";
import { Settings, Setup, SignIn } from "./ServerScreens";
import { type Panel, SignedIn } from "./SignedIn";

/** The toolbar popup: set up the server, sign in, then comment, live cursors, notifications and docs. */
export function Popup() {
  const [state, setState] = useState<StateResponse | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [choice, setChoice] = useState<Choice>("auto");
  /** What the main screen shows under the header: this page's tools, or what the bell or Open Pinmeld opened. */
  const [panel, setPanel] = useState<Panel>("tools");
  const toggle = (p: Panel) => setPanel((open) => (open === p ? "tools" : p));

  // The bell and Open Pinmeld show on the main screen, while Pinmeld runs and the person is in an organisation.
  const me = state?.me;
  const main =
    !!state && !!me && !state.paused && me.organizations.length > 0 && screenFor(state, choice) === "signedIn";
  const inbox = useInbox(main);

  const refresh = useCallback(async () => {
    setChoice("auto");
    setPanel("tools");
    try {
      setState(await send({ type: "state" }));
      setLoadError(null);
    } catch (error) {
      setLoadError((error as Error).message);
    }
  }, []);
  useEffect(() => void refresh(), [refresh]);

  let body: ReactNode;
  if (loadError) {
    body = (
      <>
        <ErrorText>{loadError}</ErrorText>
        <Button variant="outline" onClick={() => void refresh()}>
          Retry
        </Button>
      </>
    );
  } else if (!state) {
    body = (
      <p className="flex items-center gap-2 text-muted-foreground">
        <Spinner /> Loading…
      </p>
    );
  } else {
    body = (
      <Screen
        state={state}
        choice={choice}
        onChoose={setChoice}
        refresh={refresh}
        panel={panel}
        inbox={inbox}
        onPanel={setPanel}
      />
    );
  }

  return (
    <div className="flex flex-col">
      <header className="flex items-center justify-between gap-3 border-b px-4 py-3">
        <div className="flex items-center gap-1">
          <span className="font-heading text-base font-bold tracking-tight">Pinmeld</span>
          {main && me?.features.docs && state.serverUrl && (
            <Button
              variant={panel === "orgs" ? "secondary" : "ghost"}
              size="icon-sm"
              aria-label="Open Pinmeld"
              title="Open Pinmeld"
              aria-expanded={me.organizations.length > 1 ? panel === "orgs" : undefined}
              onClick={() => {
                const [only] = me.organizations;
                if (me.organizations.length === 1 && only)
                  void openInNewTab(`${state.serverUrl}/orgs/${encodeURIComponent(only.id)}/docs`);
                else toggle("orgs");
              }}
            >
              <OpenIcon />
            </Button>
          )}
        </div>
        {main ? (
          <Bell unread={inbox.box?.unread ?? 0} open={panel === "inbox"} onClick={() => toggle("inbox")} />
        ) : (
          state?.me && <SignedInMark />
        )}
      </header>
      <main className="flex flex-col gap-2 p-4 text-sm">{body}</main>
    </div>
  );
}

function Screen({
  state,
  choice,
  onChoose,
  refresh,
  panel,
  inbox,
  onPanel,
}: {
  state: StateResponse;
  choice: Choice;
  onChoose: (choice: Choice) => void;
  refresh: () => Promise<void>;
  panel: Panel;
  inbox: ReturnType<typeof useInbox>;
  onPanel: (panel: Panel) => void;
}) {
  const changeServer = () => onChoose("setup");
  const screen = screenFor(state, choice);
  if (screen === "setup") return <Setup state={state} onDone={refresh} />;
  if (screen === "settings") return <Settings state={state} onChangeServer={changeServer} onBack={refresh} />;
  if (screen === "signIn" || !state.me) return <SignIn state={state} onDone={refresh} onChangeServer={changeServer} />;
  return (
    <SignedIn
      state={state}
      me={state.me}
      panel={panel}
      inbox={inbox}
      onPanel={onPanel}
      onSettings={() => onChoose("settings")}
      onSignedOut={refresh}
    />
  );
}

/** The bell: shows or hides the notification list, with the unread count on it. */
function Bell({ unread, open, onClick }: { unread: number; open: boolean; onClick: () => void }) {
  const label = unread > 0 ? `Notifications, ${unread} unread` : "Notifications";
  return (
    <Button
      variant={open ? "secondary" : "ghost"}
      size="icon-sm"
      className="relative"
      aria-label={label}
      aria-expanded={open}
      title={label}
      onClick={onClick}
    >
      <BellIcon />
      {unread > 0 && (
        <span
          aria-hidden
          className="absolute -top-0.5 -right-0.5 flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-[10px] leading-none font-semibold text-primary-foreground"
        >
          {unread > 99 ? "99+" : unread}
        </span>
      )}
    </Button>
  );
}

/** Shows that someone is signed in, without who: no email address or name in the extension's pages. */
function SignedInMark() {
  return (
    <span role="img" aria-label="Signed in" title="Signed in" className="text-emerald-600">
      <svg
        viewBox="0 0 24 24"
        className="size-5"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
        aria-hidden="true"
      >
        <path d="M2 21a8 8 0 0 1 13.29-6" />
        <circle cx="10" cy="8" r="5" />
        <path d="m16 19 2 2 4-4" />
      </svg>
    </span>
  );
}
