import { Button } from "@pinmeld/ui/components/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@pinmeld/ui/components/empty";
import { useQuery } from "@tanstack/react-query";
import { Bot, ChevronRight } from "lucide-react";
import { useLayoutEffect } from "react";
import { Page, PageTitle } from "@/components/Layout";
import { type CardItem, LinkCards } from "@/components/LinkCards";
import { MyTasks } from "@/kanban/MyTasks";
import { useMe } from "@/lib/me";
import { homeGraph, useCurrentOrg } from "@/lib/orgs";
import { queries } from "@/lib/queries";
import { Link } from "@/lib/router";
import { organizationsOf, vaultOf } from "@/lib/vault";

/** Sections that used to sit on Home and now live in Settings; older links (the extension, the server) use these anchors. */
const MOVED_TO_SETTINGS = ["connected-apps", "tracker-accounts"];

/**
 * Home is the current organisation's graph: this sends / on to it. The list of organisations below is only what's left
 * when there's no graph to go to (no organisation yet, or docs turned off). Connecting apps and accounts is under
 * Settings.
 */
export function HomePage() {
  const { me } = useMe();
  const graph = homeGraph(me.features.docs, useCurrentOrg("/")?.id);
  useForwardMovedSections(graph);
  if (graph) return null;
  const items: CardItem[] = organizationsOf(me).map((o) => ({
    key: o.id,
    to: `/orgs/${o.id}`,
    title: o.name,
    badge: o.role,
  }));
  const vault = vaultOf(me);
  if (vault) items.push({ key: vault.id, to: `/orgs/${vault.id}/docs`, title: vault.name, badge: "Only you" });
  return (
    <Page>
      <PageTitle>Organisations</PageTitle>
      {items.length === 0 ? (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>You're not a member of any organisation yet</EmptyTitle>
            <EmptyDescription>
              {me.isSystemAdmin ? (
                <>
                  Create one on the <Link to="/admin/organisations">Admin</Link> page.
                </>
              ) : (
                "Ask an administrator to invite you."
              )}
            </EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <LinkCards items={items} />
      )}
      {me.features.kanban && <MyTasks orgs={me.organizations} />}
      {me.features.mcp && <ConnectAssistantPrompt />}
    </Page>
  );
}

/** A one-line nudge to connect Claude or an editor, until the person has connected one. */
function ConnectAssistantPrompt() {
  const apps = useQuery(queries.connectedApps());
  if (!apps.data || apps.data.length > 0) return null;
  return (
    <div className="mt-10 flex flex-wrap items-center gap-3 rounded-2xl border px-4 py-3 text-sm">
      <Bot className="size-5 shrink-0 text-muted-foreground" />
      <span className="min-w-0 flex-1">
        <span className="font-medium">Use Pinmeld from Claude or your editor.</span>{" "}
        <span className="text-muted-foreground">Read and reply to comments and edit docs from your AI assistant.</span>
      </span>
      <Button variant="outline" size="sm" nativeButton={false} render={<Link to="/settings/connected-apps" />}>
        Set it up
        <ChevronRight data-icon="inline-end" />
      </Button>
    </div>
  );
}

/**
 * Sends /#connected-apps and /#tracker-accounts on to their Settings pages, keeping the query (a connect error), and
 * otherwise / on to the graph when there is one. Both replace the address, so Back skips /.
 */
function useForwardMovedSections(graph: string | null) {
  useLayoutEffect(() => {
    const id = location.hash.slice(1);
    const to = MOVED_TO_SETTINGS.includes(id) ? `/settings/${id}${location.search}` : graph;
    if (!to) return;
    history.replaceState(history.state, "", to);
    window.dispatchEvent(new Event("pinmeld:navigate"));
  }, [graph]);
}
