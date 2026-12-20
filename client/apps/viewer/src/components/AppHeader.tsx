import { isDesktop } from "@pinmeld/docs/host";
import { Avatar, AvatarFallback, AvatarImage } from "@pinmeld/ui/components/avatar";
import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import {
  BookText,
  Boxes,
  Building2,
  Check,
  ChevronsUpDown,
  Compass,
  Footprints,
  Globe,
  House,
  LayoutGrid,
  ListChecks,
  LockKeyhole,
  LogOut,
  type LucideIcon,
  MessageSquare,
  Settings,
  Shield,
  Sparkles,
} from "lucide-react";
import { useAssistantName } from "@/claude/ClaudePanel";
import { chatOffered, toggleClaude, useClaudeOpen } from "@/claude/desktop-chat";
import { NotificationBell } from "@/components/NotificationBell";
import { openTour, usePageTourId } from "@/components/tour/tour-store";
import { openWelcome } from "@/components/welcome/welcome-store";
import { api } from "@/lib/api";
import { useMe } from "@/lib/me";
import { homeGraph, setLastOrg, setOrgScope, useCurrentOrg, useProductFilter } from "@/lib/orgs";
import { forgetCache } from "@/lib/persistCache";
import { queries } from "@/lib/queries";
import { Link, navigate, usePath } from "@/lib/router";
import { openVault, organizationsOf, vaultOf } from "@/lib/vault";
import { dragRegion, trafficLightRoom, WindowControls } from "./WindowControls";

/**
 * The bar across the top: the organisation you're in (switch it, or manage its products, members and settings, from
 * its menu), then Home (its graph of docs), its Docs, and the Comments, Tasks and Sites lists (which show that organisation unless others are
 * picked), then notifications and an account menu with Settings, Admin and Sign out.
 */
export function AppHeader({ wide }: { wide?: boolean | undefined }) {
  const { me } = useMe();
  const path = usePath();
  const org = useCurrentOrg(path);
  const docsOn = me.features.docs;
  const home = homeGraph(docsOn, org?.id) ?? "/";

  const section = sectionOf(path);

  return (
    // In the desktop app this is also the window's title bar: drag it by its empty space; its buttons sit at the end.
    <header
      {...dragRegion()}
      className={cn("sticky top-0 z-10 flex border-b bg-background/80 backdrop-blur", trafficLightRoom())}
    >
      <div
        {...dragRegion()}
        className={cn("mx-auto flex h-14 min-w-0 flex-1 items-center gap-2 px-5", !wide && "max-w-6xl")}
      >
        <Link to={home} className="mr-1 font-heading text-lg font-bold tracking-tight">
          Pinmeld
        </Link>
        {org && <OrgSwitcher current={org} section={section} />}
        <span className="mx-1 h-5 w-px bg-border" aria-hidden />
        <nav className="flex items-center gap-0.5">
          <NavLink to={home} icon={House} active={section === "home"} tour="nav-home">
            Home
          </NavLink>
          {org && docsOn && (
            <NavLink to={`/orgs/${org.id}/docs`} icon={BookText} active={section === "docs"} tour="nav-docs">
              Docs
            </NavLink>
          )}
          <NavLink to="/comments" icon={MessageSquare} active={section === "comments"} tour="nav-comments">
            Comments
          </NavLink>
          {me.features.kanban && (
            <NavLink to="/tasks" icon={ListChecks} active={section === "tasks"} tour="nav-tasks">
              Tasks
            </NavLink>
          )}
          {me.features.sites && (
            <NavLink to="/hosted-sites" icon={Globe} active={section === "sites"} tour="nav-sites">
              Sites
            </NavLink>
          )}
        </nav>
        <div className="ml-auto flex items-center gap-1">
          {chatOffered(me.features.assistant) && <ClaudeButton />}
          <NotificationBell />
          <AccountMenu />
        </div>
      </div>
      <WindowControls />
    </header>
  );
}

/** Which part of the top bar a page belongs to, to show it as the current one. */
export function sectionOf(path: string): string | null {
  return path === "/" || /^\/orgs\/[^/]+\/graph/.test(path)
    ? "home"
    : path.startsWith("/pages") || path.startsWith("/comments")
      ? "comments"
      : path === "/tasks" || path.startsWith("/tasks/")
        ? "tasks"
        : path.startsWith("/hosted-sites")
          ? "sites"
          : /^\/orgs\/[^/]+\/docs/.test(path)
            ? "docs"
            : path.startsWith("/orgs/") || path.startsWith("/projects/")
              ? "products"
              : null;
}

type Org = ReturnType<typeof useMe>["me"]["organizations"][number];

/**
 * Switches to another organisation (from the menu, or g then its number): docs, products and Home go to the same place
 * there; elsewhere the page stays and follows it.
 */
export function switchOrg(orgId: string, section: string | null, docsOn: boolean): void {
  setLastOrg(orgId);
  if (section === "docs") navigate(`/orgs/${orgId}/docs`);
  else if (section === "products") navigate(`/orgs/${orgId}`);
  else if (section === "home" && window.location.pathname !== "/") navigate(homeGraph(docsOn, orgId) ?? "/");
  else if (section === "comments" || section === "sites") setOrgScope({ kind: "current" });
}

function NavLink({
  to,
  icon: Icon,
  active,
  tour,
  children,
}: {
  to: string;
  icon: LucideIcon;
  active: boolean;
  /** What the welcome tour calls it, to point at it. */
  tour: string;
  children: string;
}) {
  return (
    <Button
      variant="ghost"
      size="sm"
      nativeButton={false}
      className={cn(active ? "bg-muted text-foreground" : "text-muted-foreground")}
      aria-current={active ? "page" : undefined}
      title={children}
      data-tour={tour}
      render={<Link to={to} />}
    >
      <Icon data-icon="inline-start" />
      <span className="hidden sm:inline">{children}</span>
    </Button>
  );
}

/**
 * Shows the organisation you're in (and the products picked, if any); pick another to go to the same place there, tick
 * products to show only what's in them (docs, comments, sites), or open this one's page (products, members, teams,
 * settings). Highlighted while you're on that page.
 */
function OrgSwitcher({ current, section }: { current: Org; section: string | null }) {
  const { me } = useMe();
  const products = useProductFilter(current.id);
  // Only products whose contents they can open; the others' names don't help as a filter.
  const projects = useQuery(queries.orgProjects(current.id));
  const choices = (projects.data ?? []).filter((p) => p.myRole && !p.isArchived);
  const picked = choices.filter((p) => products.ids.includes(p.id));

  const go = (orgId: string) => switchOrg(orgId, section, me.features.docs);
  const vault = vaultOf(me);
  const inVault = current.isVault === true;

  const toggle = (projectId: string) =>
    products.set(
      products.ids.includes(projectId) ? products.ids.filter((id) => id !== projectId) : [...products.ids, projectId],
    );

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size="sm"
            className={cn("max-w-72 font-medium", section === "products" && "bg-muted")}
            data-tour="org-switcher"
            title={
              inVault
                ? "Your vault: only you see it. Switch organisation here."
                : "Switch organisation, pick products, or manage the organisation"
            }
          />
        }
      >
        {inVault ? <LockKeyhole data-icon="inline-start" /> : <Building2 data-icon="inline-start" />}
        <span className="truncate">{current.name}</span>
        {picked.length > 0 && (
          <span className="truncate font-normal text-muted-foreground">
            · {picked.length === 1 ? picked[0]!.name : `${picked.length} products`}
          </span>
        )}
        <ChevronsUpDown className="text-muted-foreground" data-icon="inline-end" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="min-w-64">
        <DropdownMenuItem className="items-start gap-2.5 py-2" onClick={() => navigate(`/orgs/${current.id}`)}>
          <Settings className="mt-0.5 text-muted-foreground" />
          <span className="flex min-w-0 flex-col">
            <span className="font-medium">Manage {current.name}</span>
            <span className="text-xs text-muted-foreground">
              {inVault ? "Its name and products. Only you are ever in it." : "Products, members, teams and settings"}
            </span>
          </span>
        </DropdownMenuItem>
        {choices.length > 0 && (
          <>
            <DropdownMenuSeparator />
            <DropdownMenuLabel>Only show products</DropdownMenuLabel>
            <DropdownMenuItem closeOnClick={false} onClick={() => products.set([])}>
              <Boxes className="text-muted-foreground" />
              <span className="flex-1">All of {current.name}</span>
              <Check className={cn(products.ids.length > 0 && "invisible")} />
            </DropdownMenuItem>
            {choices.map((p) => {
              const on = products.ids.includes(p.id);
              return (
                <DropdownMenuItem key={p.id} closeOnClick={false} onClick={() => toggle(p.id)}>
                  <span
                    aria-hidden
                    className={cn(
                      "flex size-4 items-center justify-center rounded border",
                      on && "border-primary bg-primary text-primary-foreground",
                    )}
                  >
                    {on && <Check className="size-3" />}
                  </span>
                  <span className="min-w-0 flex-1 truncate">{p.name}</span>
                </DropdownMenuItem>
              );
            })}
          </>
        )}
        <DropdownMenuSeparator />
        <DropdownMenuLabel>Switch organisation</DropdownMenuLabel>
        {organizationsOf(me).map((o) => (
          <DropdownMenuItem key={o.id} onClick={() => go(o.id)}>
            <span className="min-w-0 flex-1 truncate">{o.name}</span>
            <span className="text-xs text-muted-foreground">{o.role}</span>
            <Check className={cn(o.id !== current.id && "invisible")} />
          </DropdownMenuItem>
        ))}
        <DropdownMenuSeparator />
        <DropdownMenuItem
          className="items-start gap-2.5 py-2"
          onClick={() => (vault ? go(vault.id) : void openVault())}
        >
          <LockKeyhole className="mt-0.5 text-muted-foreground" />
          <span className="flex min-w-0 flex-1 flex-col">
            <span className="truncate font-medium">{vault?.name ?? "My vault"}</span>
            <span className="text-xs text-muted-foreground">Only you. Links to all your organisations.</span>
          </span>
          <Check className={cn("mt-0.5", !inVault && "invisible")} />
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuItem onClick={() => navigate("/")}>
          <LayoutGrid />
          All organisations
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/** Your face; opens Settings, Admin (for instance administrators) and Sign out. */
function AccountMenu() {
  const { me } = useMe();
  // The page on screen's own tour, if it has one (and guides are on).
  const pageTour = usePageTourId();
  const signOut = async () => {
    await forgetCache();
    await api.post("/auth/logout");
    window.location.href = "/";
  };
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size="icon"
            className="rounded-full"
            title={`${me.fullName} · ${me.email}`}
            aria-label="Account"
            data-tour="account"
          />
        }
      >
        <Avatar size="sm">
          {me.avatarUrl && <AvatarImage src={me.avatarUrl} alt="" referrerPolicy="no-referrer" />}
          <AvatarFallback>{initials(me.displayName)}</AvatarFallback>
        </Avatar>
      </DropdownMenuTrigger>
      <DropdownMenuContent className="min-w-56">
        <div className="px-2.5 py-1.5">
          <div className="truncate text-sm font-medium">{me.fullName}</div>
          <div className="truncate text-xs text-muted-foreground">{me.email}</div>
        </div>
        <DropdownMenuSeparator />
        <DropdownMenuItem onClick={() => navigate("/settings")}>
          <Settings />
          Settings
        </DropdownMenuItem>
        {me.features.welcomeGuide && (
          <DropdownMenuItem onClick={openWelcome}>
            <Compass />
            Welcome guide
          </DropdownMenuItem>
        )}
        {pageTour && (
          <DropdownMenuItem onClick={() => openTour(pageTour)}>
            <Footprints />
            Tour this page
          </DropdownMenuItem>
        )}
        {me.isSystemAdmin && (
          <DropdownMenuItem onClick={() => navigate("/admin")}>
            <Shield />
            Admin
          </DropdownMenuItem>
        )}
        <DropdownMenuSeparator />
        <DropdownMenuItem onClick={() => void signOut()}>
          <LogOut />
          Sign out
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

export function initials(name: string): string {
  return (
    name
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((w) => w[0]!.toUpperCase())
      .join("") || "?"
  );
}

/** The AI panel, on or off (Ctrl+J): the desktop app's own model, or the server's. */
function ClaudeButton() {
  const open = useClaudeOpen();
  const name = useAssistantName();
  return (
    <Button
      variant="ghost"
      size="icon"
      className={cn("size-9", open && "bg-accent text-primary")}
      aria-label={name}
      data-tour="claude"
      aria-pressed={open}
      title={isDesktop() ? `${name} (Ctrl+J)` : name}
      onClick={toggleClaude}
    >
      <Sparkles />
    </Button>
  );
}
