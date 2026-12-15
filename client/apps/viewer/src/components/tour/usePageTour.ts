import { useEffect, useRef } from "react";
import { useMe } from "@/App";
import { useSetupOpen } from "@/components/setup/setup-store";
import { activeTour, hasSeenTour, openTour, setPageTour } from "./tour-store";

/** Long enough for the page to settle (lazy parts, fonts) before the tour measures it. */
const SETTLE_MS = 700;

/**
 * Offers this page's tour (account menu → Tour this page) while the page is on screen, and opens it by itself the
 * first time someone arrives here once they've had the welcome, unless guides are turned off. `ready` is when the
 * page's buttons are there to point at.
 */
export function usePageTour(id: string, ready: boolean) {
  const { me } = useMe();
  const setupOpen = useSetupOpen().isOpen;
  // Read when the timer fires, not followed: a tour only opens on arriving at a page.
  const now = useRef({ me, setupOpen });
  now.current = { me, setupOpen };

  useEffect(() => {
    if (!ready || !me.features.welcomeGuide) return;
    setPageTour(id);
    return () => setPageTour(null);
  }, [id, ready, me.features.welcomeGuide]);

  useEffect(() => {
    if (!ready) return;
    const { me } = now.current;
    if (!me.features.welcomeGuide || !me.welcomed || hasSeenTour(me.id, id)) return;
    const timer = window.setTimeout(() => {
      if (!activeTour() && !now.current.setupOpen && !document.querySelector("[role=dialog][data-open]")) openTour(id);
    }, SETTLE_MS);
    return () => window.clearTimeout(timer);
  }, [id, ready]);
}
