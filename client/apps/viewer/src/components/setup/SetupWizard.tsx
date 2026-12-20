import type { SetupStateResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@pinmeld/ui/components/dialog";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Check, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { queryClient } from "@/lib/query";
import { closeSetup, openSetup, useSetupOpen } from "./setup-store";
import { type SetupStep, setupSteps } from "./steps";

/** Remembers where setup got to: closed (or still going) on a step, or finished. */
function save(state: SetupStateResponse["state"] & ("dismissed" | "finished"), step?: string) {
  return api
    .put("/api/admin/setup", { body: { state, step } })
    .then(() => queryClient.invalidateQueries({ queryKey: queries.admin.setup().queryKey }))
    .catch(() => undefined);
}

/**
 * The first-run setup guide for instance administrators: pick a preset, then each Admin setting in turn, every one
 * skippable. It opens by itself once, for the first administrator of a new server, and from Admin → Setup any time.
 * Each step is the Admin section itself, so whatever is saved here is saved for good.
 */
export function SetupWizard() {
  const { me } = useMe();
  const setup = useQuery({ ...queries.admin.setup(), enabled: me.isSystemAdmin });
  const open = useSetupOpen();
  const steps = setupSteps(me);
  const [index, setIndex] = useState(0);
  const [seen, setSeen] = useState<Set<string>>(new Set());
  const autoOpened = useRef(false);

  // A new server: open once. Saving "dismissed" straight away means it won't open by itself again.
  useEffect(() => {
    if (setup.data?.state === "new" && !autoOpened.current) {
      autoOpened.current = true;
      void save("dismissed", steps[0]?.id);
      openSetup();
    }
  }, [setup.data?.state, steps]);

  // Opening carries on from the step it was left on, or the one asked for.
  useEffect(() => {
    if (!open.isOpen) return;
    const from = open.step ?? (setup.data?.state === "finished" ? undefined : setup.data?.step);
    const at = Math.max(
      0,
      steps.findIndex((s) => s.id === from),
    );
    setIndex(at);
    setSeen(new Set());
    // Only when it opens: the steps change as features are switched on and off.
    // biome-ignore lint/correctness/useExhaustiveDependencies: see above
  }, [open.isOpen, open.step]);

  if (!me.isSystemAdmin || steps.length === 0) return null;
  // Turning features off on the first step can take later steps away.
  const at = Math.min(index, steps.length - 1);
  const step: SetupStep | undefined = steps[at];
  if (!step) return null;
  const last = at >= steps.length - 1;

  const go = (to: number) => {
    setSeen((before) => new Set(before).add(step.id));
    const next = steps[to];
    if (next) {
      setIndex(to);
      void save("dismissed", next.id);
    }
  };
  const dismiss = () => {
    void save("dismissed", step.id);
    closeSetup();
  };
  const finish = () => {
    void save("finished");
    closeSetup();
  };

  return (
    <Dialog open={open.isOpen} onOpenChange={(isOpen) => !isOpen && dismiss()}>
      <DialogContent className="flex h-[min(52rem,calc(100svh-2rem))] max-w-5xl flex-col gap-0 overflow-hidden p-0 md:flex-row">
        <nav
          aria-label="Setup steps"
          className="flex shrink-0 gap-1 overflow-x-auto border-b bg-muted/30 p-3 md:w-60 md:flex-col md:overflow-y-auto md:border-r md:border-b-0 md:p-4"
        >
          <p className="mb-2 hidden px-2 text-xs font-medium tracking-wide text-muted-foreground uppercase md:block">
            Set up Pinmeld
          </p>
          {steps.map((s, i) => {
            const Icon = s.icon;
            return (
              <button
                key={s.id}
                type="button"
                onClick={() => go(i)}
                aria-current={i === at ? "step" : undefined}
                className={cn(
                  "flex shrink-0 items-center gap-2.5 rounded-2xl px-3 py-1.5 text-left text-sm whitespace-nowrap transition-colors",
                  i === at ? "bg-accent font-medium text-accent-foreground" : "text-muted-foreground hover:bg-muted",
                )}
              >
                {seen.has(s.id) && i !== at ? <Check className="size-4" /> : <Icon className="size-4" />}
                {s.label}
              </button>
            );
          })}
        </nav>

        <div className="flex min-h-0 min-w-0 flex-1 flex-col">
          <header className="flex items-start gap-3 border-b px-6 py-4">
            <div className="min-w-0 flex-1">
              <p className="text-xs text-muted-foreground">
                Step {at + 1} of {steps.length}
              </p>
              <DialogTitle className="text-lg">{step.title}</DialogTitle>
              <DialogDescription className="mt-1">{step.intro}</DialogDescription>
            </div>
            <Button variant="ghost" size="icon" aria-label="Close setup" onClick={dismiss}>
              <X />
            </Button>
          </header>

          <div className="min-h-0 flex-1 overflow-y-auto px-6 py-5">{step.render()}</div>

          <footer className="flex flex-wrap items-center gap-2 border-t px-6 py-3">
            <Button variant="outline" disabled={at === 0} onClick={() => go(at - 1)}>
              Back
            </Button>
            <p className="mr-auto hidden text-xs text-muted-foreground sm:block">
              Everything here can be changed later in Admin, where setup stays too.
            </p>
            {!last && (
              <Button variant="ghost" onClick={() => go(at + 1)}>
                Skip
              </Button>
            )}
            {last ? <Button onClick={finish}>Finish</Button> : <Button onClick={() => go(at + 1)}>Next</Button>}
          </footer>
        </div>
      </DialogContent>
    </Dialog>
  );
}
