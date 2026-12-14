import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogTitle } from "@pinmeld/ui/components/dialog";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { useMe } from "@/App";
import { useSetupOpen } from "@/components/setup/setup-store";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import { queryClient } from "@/lib/query";
import { welcomePages } from "./pages";
import { closeWelcome, openWelcome, useWelcomeOpen } from "./welcome-store";

/** Records that they've seen it, so it doesn't open by itself again (on this or any other device). */
async function markWelcomed() {
  try {
    await api.patch("/api/me", { body: { welcomed: true } });
    await queryClient.invalidateQueries({ queryKey: queries.me().queryKey });
  } catch {
    // Not worth bothering anyone about: at worst it opens once more.
  }
}

/**
 * The welcome guide: a few pages on what this person can use on this server, following the features that are on and
 * their roles. It opens by itself the first time they sign in (in the browser or the desktop app, whichever is first),
 * unless an administrator turned it off, and from the account menu any time after.
 */
export function WelcomeGuide() {
  const { me } = useMe();
  const isOpen = useWelcomeOpen();
  const setupOpen = useSetupOpen().isOpen;
  // A new server's first administrator sets the server up first; the welcome comes after.
  const setup = useQuery({ ...queries.admin.setup(), enabled: me.isSystemAdmin });
  const setupFirst = me.isSystemAdmin && (setup.isPending || setup.data?.state === "new");
  const [index, setIndex] = useState(0);
  const autoOpened = useRef(false);
  const pages = welcomePages(me);

  useEffect(() => {
    if (me.features.welcomeGuide && !me.welcomed && !setupOpen && !setupFirst && !autoOpened.current) {
      autoOpened.current = true;
      openWelcome();
    }
  }, [me.features.welcomeGuide, me.welcomed, setupOpen, setupFirst]);

  useEffect(() => {
    if (isOpen) setIndex(0);
  }, [isOpen]);

  // Closing it however (the X, Escape, a link, Done) counts as having seen it.
  const wasOpen = useRef(false);
  useEffect(() => {
    if (wasOpen.current && !isOpen && !me.welcomed) void markWelcomed();
    wasOpen.current = isOpen;
  }, [isOpen, me.welcomed]);

  const at = Math.min(index, pages.length - 1);
  const page = pages[at];
  if (!page) return null;
  const last = at === pages.length - 1;

  return (
    <Dialog open={isOpen} onOpenChange={(open) => !open && closeWelcome()}>
      <DialogContent className="flex h-[min(40rem,calc(100svh-2rem))] max-w-3xl flex-col gap-0 overflow-hidden p-0 md:flex-row">
        <nav
          aria-label="Welcome guide"
          className="flex shrink-0 gap-1 overflow-x-auto border-b bg-muted/30 p-3 md:w-52 md:flex-col md:border-r md:border-b-0 md:p-4"
        >
          {pages.map((p, i) => {
            const Icon = p.icon;
            return (
              <button
                key={p.id}
                type="button"
                onClick={() => setIndex(i)}
                aria-current={i === at ? "step" : undefined}
                className={cn(
                  "flex shrink-0 items-center gap-2.5 rounded-2xl px-3 py-1.5 text-left text-sm whitespace-nowrap transition-colors",
                  i === at ? "bg-accent font-medium text-accent-foreground" : "text-muted-foreground hover:bg-muted",
                )}
              >
                <Icon className="size-4" />
                {p.label}
              </button>
            );
          })}
        </nav>

        <div className="flex min-h-0 min-w-0 flex-1 flex-col">
          <header className="flex items-start gap-3 px-6 pt-5 pb-3">
            <DialogTitle className="min-w-0 flex-1 text-lg">{page.title}</DialogTitle>
            <Button variant="ghost" size="icon" aria-label="Close the welcome guide" onClick={closeWelcome}>
              <X />
            </Button>
          </header>
          <div className="min-h-0 flex-1 overflow-y-auto px-6 pb-5">{page.body}</div>
          <footer className="flex items-center gap-2 border-t px-6 py-3">
            <Button variant="outline" disabled={at === 0} onClick={() => setIndex(at - 1)}>
              Back
            </Button>
            <span className="mr-auto text-xs text-muted-foreground">
              {at + 1} of {pages.length}
            </span>
            {!last && (
              <Button variant="ghost" onClick={closeWelcome}>
                Skip
              </Button>
            )}
            {last ? (
              <Button onClick={closeWelcome}>Done</Button>
            ) : (
              <Button onClick={() => setIndex(at + 1)}>Next</Button>
            )}
          </footer>
        </div>
      </DialogContent>
    </Dialog>
  );
}
