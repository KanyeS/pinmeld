import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@pinmeld/ui/components/empty";
import { Tabs, TabsList, TabsTrigger } from "@pinmeld/ui/components/tabs";
import { useQueries } from "@tanstack/react-query";
import { ErrorText, Loading, Page, PageTitle } from "@/components/Layout";
import { OrgScopePicker } from "@/components/OrgScopePicker";
import { usePageTour } from "@/components/tour/usePageTour";
import { kanbanQueries } from "@/lib/kanbanApi";
import { useOrgFilter } from "@/lib/orgs";
import { navigate, usePath } from "@/lib/router";
import { mergeTasks, TaskGroups } from "./MyTasks";

export type TasksView = "mine" | "unassigned";

const VIEWS: Record<TasksView, { path: string; label: string; intro: string; empty: string }> = {
  mine: {
    path: "/tasks",
    label: "My tasks",
    intro: "Open tasks assigned to you, on every kanban you can see.",
    empty: "Nothing assigned to you",
  },
  unassigned: {
    path: "/tasks/unassigned",
    label: "Unassigned",
    intro: "Open tasks nobody has yet, on every kanban you can see. Open one to pick it up.",
    empty: "No unassigned tasks",
  },
};

/** Tasks: yours (the default) or nobody's, across the kanbans of the organisations picked (the one you're in, by default). */
export function TasksPage({ view }: { view: TasksView }) {
  const filter = useOrgFilter(usePath());
  const orgIds = [...filter.ids];
  const results = useQueries({
    queries: orgIds.map((id) => (view === "mine" ? kanbanQueries.myTasks(id) : kanbanQueries.unassignedTasks(id))),
  });
  const loading = results.some((r) => r.isPending);
  usePageTour("tasks", !loading);
  const error = results.find((r) => r.error)?.error;
  const tasks = mergeTasks(results.map((r) => r.data));
  const { intro, empty } = VIEWS[view];

  return (
    <Page>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <PageTitle>Tasks</PageTitle>
        <OrgScopePicker filter={filter} />
      </div>
      <Tabs value={view} onValueChange={(v) => navigate(VIEWS[v as TasksView].path)}>
        <TabsList variant="line" className="mb-4">
          {(Object.keys(VIEWS) as TasksView[]).map((v) => (
            <TabsTrigger key={v} value={v}>
              {VIEWS[v].label}
            </TabsTrigger>
          ))}
        </TabsList>
      </Tabs>
      <p className="mb-4 text-muted-foreground">{intro}</p>
      <ErrorText error={error} />
      {loading && <Loading />}
      {!loading && !error && tasks.length === 0 && (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>
              {empty} in {filter.label}
            </EmptyTitle>
            <EmptyDescription>Tasks live on kanbans, in Docs.</EmptyDescription>
          </EmptyHeader>
        </Empty>
      )}
      {tasks.length > 0 && <TaskGroups tasks={tasks} />}
    </Page>
  );
}
