import { useQuery } from "@tanstack/react-query";
import { useCallback, useEffect, useRef } from "react";
import { createPortal } from "react-dom";
import { useAssistantName } from "@/claude/ClaudePanel";
import { useSetupOpen } from "@/components/setup/setup-store";
import { tourSteps } from "@/components/welcome/steps";
import { WELCOME } from "@/components/welcome/welcome-store";
import { api } from "@/lib/api";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { queryClient } from "@/lib/query";
import { pageTourSteps } from "./page-tours";
import { Tour } from "./Tour";
import { closeTour, openTour, useActiveTour } from "./tour-store";

type Seen = { welcomed: true } | { tourSeen: string };

/**
 * Records on the server that they've seen the welcome or a page's tour, so it doesn't open by itself again on this or
 * any other device. The app knows straight away; the server's answer follows.
 */
async function markSeen(seen: Seen) {
  const key = queries.me().queryKey;
  queryClient.setQueryData(key, (me) =>
    !me
      ? me
      : "welcomed" in seen
        ? { ...me, welcomed: true }
        : { ...me, toursSeen: me.toursSeen.includes(seen.tourSeen) ? me.toursSeen : [...me.toursSeen, seen.tourSeen] },
  );
  try {
    await api.patch("/api/me", { body: seen });
  } catch {
    // Not worth bothering anyone about: at worst it opens once more.
  }
  await queryClient.invalidateQueries({ queryKey: key });
}

/**
 * The app's tours, one at a time: the welcome tour of the top bar, and a tour of each main page (docs, boards,
 * kanbans, sites and so on). The welcome opens by itself the first time someone signs in (in the browser or the
 * desktop app, whichever is first), unless an administrator turned guides off; each page's tour opens by itself the
 * first time they open that page after it (see usePageTour). All of them open again from the account menu.
 */
export function Tours() {
  const { me } = useMe();
  const active = useActiveTour();
  const setupOpen = useSetupOpen().isOpen;
  // A new server's first administrator sets the server up first; the welcome comes after.
  const setup = useQuery({ ...queries.admin.setup(), enabled: me.isSystemAdmin });
  const setupFirst = me.isSystemAdmin && (setup.isPending || setup.data?.state === "new");
  const autoOpened = useRef(false);
  const assistant = useAssistantName();

  useEffect(() => {
    if (me.features.welcomeGuide && !me.welcomed && !setupOpen && !setupFirst && !autoOpened.current) {
      autoOpened.current = true;
      openTour(WELCOME);
    }
  }, [me.features.welcomeGuide, me.welcomed, setupOpen, setupFirst]);

  // Closing a tour however (the X, Escape, a link, Done) counts as having seen it.
  const close = useCallback(() => {
    if (active === WELCOME) {
      if (!me.welcomed) void markSeen({ welcomed: true });
    } else if (active && !me.toursSeen.includes(active)) void markSeen({ tourSeen: active });
    closeTour();
  }, [active, me.welcomed, me.toursSeen]);

  // The setup guide's dialog comes first; a tour waits for it to close.
  if (!active || setupOpen) return null;
  const steps = active === WELCOME ? tourSteps(me, assistant) : pageTourSteps(active, me);
  if (!steps) return null;
  return createPortal(<Tour key={active} steps={steps} onClose={close} />, document.body);
}
