import { closeTour, openTour, useActiveTour } from "@/components/tour/tour-store";

/** The welcome tour is one of the app's tours: opened by itself once, or from the account menu. */
export const WELCOME = "welcome";

export const openWelcome = () => openTour(WELCOME);
export const closeWelcome = closeTour;

export function useWelcomeOpen(): boolean {
  return useActiveTour() === WELCOME;
}
