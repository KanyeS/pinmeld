import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { useQuery } from "@tanstack/react-query";
import { SectionTitle } from "@/components/Layout";
import { timeAgo } from "@/lib/format";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { openSetup } from "./setup-store";
import { setupSteps } from "./steps";

/** Admin → Setup guide: open the guide again, where it was left, from the start or on any one step. */
export function SetupSection() {
  const { me } = useMe();
  const setup = useQuery(queries.admin.setup());
  const steps = setupSteps(me);
  const finished = setup.data?.state === "finished";
  const leftOn = finished ? undefined : steps.find((s) => s.id === setup.data?.step);

  return (
    <section>
      <SectionTitle>Setup guide</SectionTitle>
      <p className="mb-4 max-w-2xl text-sm text-muted-foreground">
        A step-by-step walk through this server's settings: pick a preset of features, then sign-in, network access,
        email, connected apps, storage, appearance and updates, and your first organisation. Skip anything you don't
        need. Everything it sets is also here in Admin.
      </p>
      <div className="mb-6 flex flex-wrap items-center gap-3">
        <Button onClick={() => openSetup(leftOn?.id)}>
          {leftOn && leftOn.id !== steps[0]?.id ? `Carry on from ${leftOn.label}` : "Open the setup guide"}
        </Button>
        {leftOn && leftOn.id !== steps[0]?.id && (
          <Button variant="outline" onClick={() => openSetup(steps[0]?.id)}>
            Start from the beginning
          </Button>
        )}
        {setup.data && (
          <span className="flex items-center gap-2 text-sm text-muted-foreground">
            <Badge variant={finished ? "secondary" : "outline"}>{finished ? "Finished" : "Not finished"}</Badge>
            {setup.data.updatedAt && timeAgo(setup.data.updatedAt)}
          </span>
        )}
      </div>
      <ol className="max-w-2xl divide-y rounded-xl border">
        {steps.map((s, i) => {
          const Icon = s.icon;
          return (
            <li key={s.id} className="flex items-center gap-3 px-4 py-2.5">
              <Icon className="size-4 shrink-0 text-muted-foreground" />
              <span className="min-w-0 flex-1 text-sm">
                <span className="text-muted-foreground">{i + 1}.</span> {s.title}
              </span>
              <Button variant="ghost" size="sm" onClick={() => openSetup(s.id)}>
                Open
              </Button>
            </li>
          );
        })}
      </ol>
    </section>
  );
}
