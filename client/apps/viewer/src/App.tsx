import { useQuery } from "@tanstack/react-query";
import { createContext, lazy, type ReactNode, Suspense, useContext } from "react";
import { AnnouncementBanners } from "./components/Announcements";
import { GlobalShortcuts } from "./components/GlobalShortcuts";
import { Layout, Loading, Page, PageTitle } from "./components/Layout";
import { StorageWarnings } from "./components/StorageWarnings";
import { SetupWizard } from "./components/setup/SetupWizard";
import { UpdateBanner } from "./components/UpdateBanner";
import { UpdateNotice } from "./components/UpdateNotice";
import { DesktopTitleBar, WindowFrame } from "./components/WindowControls";
import { WelcomeGuide } from "./components/welcome/WelcomeGuide";
import { ApiError, type Me } from "./lib/api";
import { AccentColor, DocLookProvider } from "./lib/appearance";
import { useCurrentOrg } from "./lib/orgs";
import { queries } from "./lib/queries";
import { findRoute, match, type Route, usePath } from "./lib/router";
import { AdminPage } from "./pages/AdminPage";
import { CommentPage } from "./pages/CommentPage";
import { HomePage } from "./pages/HomePage";
import { OrganizationPage } from "./pages/OrganizationPage";
import { PagesPage } from "./pages/PagesPage";
import { ProjectPage } from "./pages/ProjectPage";
import { SettingsPage } from "./pages/SettingsPage";
import { SignInPage } from "./pages/SignInPage";

// The docs app (editor, live editing, graph) loads only when someone opens docs.
const DocsPage = lazy(() => import("./docs/DocsPage").then((m) => ({ default: m.DocsPage })));
const GraphPage = lazy(() => import("./docs/GraphPage").then((m) => ({ default: m.GraphPage })));
const TasksPage = lazy(() => import("./kanban/TasksPage").then((m) => ({ default: m.TasksPage })));
const SchemaPage = lazy(() => import("./metrics/schema/SchemaPage").then((m) => ({ default: m.SchemaPage })));
const SitesPage = lazy(() => import("./sites/SitesPage").then((m) => ({ default: m.SitesPage })));
// Share links: for guests, with nothing of the signed-in app.
const SharePage = lazy(() => import("./pages/SharePage").then((m) => ({ default: m.SharePage })));

const MeContext = createContext<{ me: Me } | null>(null);

export function useMe() {
  const value = useContext(MeContext);
  if (!value) throw new Error("useMe outside a signed-in page");
  return value;
}

/** The signed-in person, or null on pages anyone can open. */
export function useOptionalMe(): Me | null {
  return useContext(MeContext)?.me ?? null;
}

export function App() {
  const path = usePath();
  const share = match("/s/:token", path);
  return (
    <>
      <AccentColor />
      <WindowFrame />
      <UpdateNotice />
      {share ? (
        <Suspense fallback={null}>
          <DesktopTitleBar />
          <SharePage token={share.token!} />
        </Suspense>
      ) : (
        <SignedInApp path={path} />
      )}
    </>
  );
}

function SignedInApp({ path }: { path: string }) {
  const { data: me, error, isPending } = useQuery(queries.me());

  // Without the app's top bar, the desktop app's window still needs a title bar.
  if (isPending)
    return (
      <div className="grid min-h-svh place-items-center">
        <DesktopTitleBar />
        <Loading />
      </div>
    );
  if (error instanceof ApiError && error.status === 401)
    return (
      <>
        <DesktopTitleBar />
        <SignInPage />
      </>
    );
  if (error || !me)
    return (
      <div className="grid min-h-svh place-items-center p-6 text-destructive">
        <DesktopTitleBar />
        Couldn't reach the server: {error?.message}
      </div>
    );

  return (
    <MeContext.Provider value={{ me }}>
      <GlobalShortcuts />
      {me.isSystemAdmin && <SetupWizard />}
      <WelcomeGuide />
      <CurrentOrgLook path={path}>
        <Layout wide={isWide(path)} fill={isFill(path)}>
          <AnnouncementBanners />
          <UpdateBanner enabled={me.isSystemAdmin} />
          <StorageWarnings
            enabled={me.isSystemAdmin || me.organizations.some((o) => o.role === "Admin" || o.role === "Owner")}
          />
          <Suspense fallback={<Loading />}>{pageFor(path, me)}</Suspense>
        </Layout>
      </CurrentOrgLook>
    </MeContext.Provider>
  );
}

/** The docs look of the organisation you're in, for everything below. */
function CurrentOrgLook({ path, children }: { path: string; children: ReactNode }) {
  const org = useCurrentOrg(path);
  return <DocLookProvider orgId={org?.id}>{children}</DocLookProvider>;
}

type Params = Record<string, string>;

/** Every signed-in page, by address. Docs pages are shown only while docs are turned on. */
function routes(me: Me): Route<(params: Params) => ReactNode>[] {
  const docsOn = () => me.features.docs;
  const sitesOn = () => !!me.features.sites;
  const kanbanOn = () => !!me.features.kanban;
  const param = (p: Params, name: string) => p[name] ?? "";
  return [
    { pattern: "/", page: () => <HomePage /> },
    { pattern: "/admin", page: () => <AdminPage /> },
    { pattern: "/admin/:section", page: (p) => <AdminPage section={param(p, "section")} /> },
    { pattern: "/settings", page: () => <SettingsPage /> },
    { pattern: "/settings/:section", page: (p) => <SettingsPage section={param(p, "section")} /> },
    { pattern: "/comments", page: () => <PagesPage /> },
    { pattern: "/tasks", enabled: kanbanOn, page: () => <TasksPage view="mine" /> },
    { pattern: "/tasks/unassigned", enabled: kanbanOn, page: () => <TasksPage view="unassigned" /> },
    // The list's old address.
    { pattern: "/pages", page: () => <PagesPage /> },
    // Not /sites: that's where the sites themselves are served.
    { pattern: "/hosted-sites", enabled: sitesOn, page: () => <SitesPage /> },
    { pattern: "/orgs/:orgId", page: (p) => <OrganizationPage orgId={param(p, "orgId")} /> },
    { pattern: "/orgs/:orgId/docs", enabled: docsOn, page: (p) => <DocsPage orgId={param(p, "orgId")} /> },
    {
      pattern: "/orgs/:orgId/docs/deleted",
      enabled: docsOn,
      page: (p) => <DocsPage key={p.orgId} orgId={param(p, "orgId")} deleted />,
    },
    {
      pattern: "/orgs/:orgId/data-sources/:sourceId/schema",
      enabled: () => !!me.features.dataSources,
      page: (p) => <SchemaPage orgId={param(p, "orgId")} sourceId={param(p, "sourceId")} />,
    },
    { pattern: "/orgs/:orgId/graph", enabled: docsOn, page: (p) => <GraphPage orgId={param(p, "orgId")} /> },
    {
      pattern: "/orgs/:orgId/docs/:docId",
      enabled: docsOn,
      page: (p) => <DocsPage key={p.orgId} orgId={param(p, "orgId")} docId={param(p, "docId")} />,
    },
    { pattern: "/comments/:commentId", page: (p) => <CommentPage commentId={param(p, "commentId")} /> },
    { pattern: "/projects/:projectId", page: (p) => <ProjectPage projectId={param(p, "projectId")} /> },
  ];
}

function pageFor(path: string, me: Me): ReactNode {
  const found = findRoute(routes(me), path);
  if (!found) return <NotFound />;
  if (found.route.enabled && !found.route.enabled())
    return (
      <TurnedOff
        what={
          found.route.pattern.startsWith("/tasks")
            ? "Kanbans are"
            : found.route.pattern.includes("/data-sources/")
              ? "Data sources are"
              : "Docs are"
        }
      />
    );
  return found.route.page(found.params);
}

/** The graph fills the window below the header and banners, without scrolling it. */
function isFill(path: string): boolean {
  return /^\/orgs\/[^/]+\/graph\/?$/.test(path);
}

/** Docs and the graph use the whole window; other pages sit in a centred column. */
function isWide(path: string): boolean {
  return path.startsWith("/orgs/") && /\/(docs|graph|schema)(\/|$)/.test(path);
}

function TurnedOff({ what }: { what: string }) {
  return (
    <Page>
      <PageTitle>{what} turned off</PageTitle>
      <p className="text-muted-foreground">An administrator has turned this off on this server.</p>
    </Page>
  );
}

function NotFound() {
  return (
    <Page>
      <PageTitle>Not found</PageTitle>
      <p className="text-muted-foreground">That page doesn't exist.</p>
    </Page>
  );
}
