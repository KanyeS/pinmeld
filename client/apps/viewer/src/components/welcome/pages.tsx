import { isDesktop } from "@pinmeld/docs/host";
import {
  Building2,
  Command,
  FileText,
  type LucideIcon,
  MessageSquare,
  PartyPopper,
  SlidersHorizontal,
} from "lucide-react";
import type { ReactNode } from "react";
import type { Me } from "@/lib/api";
import { Link } from "@/lib/router";
import { openVault, organizationsOf } from "@/lib/vault";
import { EXTENSION_ID } from "@/sitemaps/OpenMapper";
import { closeWelcome } from "./welcome-store";

export interface WelcomePage {
  id: string;
  /** In the list of pages. */
  label: string;
  title: string;
  icon: LucideIcon;
  body: ReactNode;
}

type Role = Me["organizations"][number]["role"];

/** What each role lets you do, in a line. */
const ROLES: Record<Role, string> = {
  Viewer: "read comments and docs",
  Commenter: "comment, reply, resolve and write docs",
  Editor: "comment, reply, resolve and write docs",
  Manager: "comment and write, and choose who sees the products you manage",
  Admin: "do everything a Commenter can, and manage members, products, teams, integrations and settings",
  Owner: "do everything, including changing the organisation itself",
};

/** A link to somewhere in the app; following it closes the guide (it's been seen). */
function Go({ to, children }: { to: string; children: ReactNode }) {
  return (
    <Link to={to} onClick={closeWelcome} className="font-medium text-primary underline-offset-4 hover:underline">
      {children}
    </Link>
  );
}

function Out({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a
      href={href}
      target="_blank"
      rel="noreferrer"
      className="font-medium text-primary underline-offset-4 hover:underline"
    >
      {children}
    </a>
  );
}

/** One thing you can do here: a name and what it's for. */
function Item({ name, children }: { name: ReactNode; children: ReactNode }) {
  return (
    <li className="py-2.5">
      <p className="font-medium">{name}</p>
      <p className="mt-0.5 text-muted-foreground">{children}</p>
    </li>
  );
}

function Items({ children }: { children: ReactNode }) {
  return <ul className="divide-y text-sm">{children}</ul>;
}

function Para({ children }: { children: ReactNode }) {
  return <p className="mb-3 text-sm leading-relaxed">{children}</p>;
}

/**
 * The welcome guide's pages, for this person on this server: only the features an administrator left on, and what
 * their roles let them do. Every page points at where the thing lives in the app.
 */
export function welcomePages(me: Me): WelcomePage[] {
  const f = me.features;
  const orgs = organizationsOf(me);
  const first = orgs[0];
  const canManage = orgs.some((o) => o.role === "Admin" || o.role === "Owner");
  const pages: (WelcomePage | false)[] = [
    {
      id: "welcome",
      label: "Welcome",
      title: `Welcome to Pinmeld, ${me.displayName.split(/\s+/)[0] || me.displayName}`,
      icon: PartyPopper,
      body: (
        <>
          <Para>
            Pinmeld puts your team's comments on the web pages you're building, right on the part of the page they're
            about{f.docs ? ", next to the docs, boards and plans the work comes from" : ""}. This short guide shows what
            you can use here. Your administrators chose what this server offers, so you'll only see what's on.
          </Para>
          {orgs.length > 0 ? (
            <>
              <p className="mb-2 text-sm font-medium">You're in</p>
              <Items>
                {orgs.map((o) => (
                  <Item key={o.id} name={<Go to={`/orgs/${o.id}`}>{o.name}</Go>}>
                    As {/^[AEIOU]/.test(o.role) ? "an" : "a"} {o.role}, you can {ROLES[o.role]}.
                  </Item>
                ))}
              </Items>
            </>
          ) : (
            <Para>
              You're not in an organisation yet. When someone invites you to one, or you sign in with an email address
              it accepts, it shows up at the top left.
            </Para>
          )}
        </>
      ),
    },
    {
      id: "organisations",
      label: f.docs ? "Organisations and vault" : "Organisations",
      title: f.docs ? "Organisations, products and your vault" : "Organisations and products",
      icon: Building2,
      body: (
        <>
          <Items>
            <Item name="Organisations">
              Your company or team. Its people join it with a role, and everything in Pinmeld belongs to one. Switch
              between yours with the switcher at the top left.
            </Item>
            <Item name="Products">
              The things you build, such as an app or a site. Comments belong to a product
              {f.docs ? ", and so can docs" : ""}. You can see every product's name; seeing inside one needs access,
              which you can ask a product's managers for.
            </Item>
            <Item name="Features and teams">
              A product can be split into features by page address, and some may be kept to certain people or teams. If
              something you expect isn't there, that's usually why.
            </Item>
            {f.docs && (
              <Item
                name={
                  <button
                    type="button"
                    className="font-medium text-primary underline-offset-4 hover:underline"
                    onClick={() => {
                      closeWelcome();
                      void openVault();
                    }}
                  >
                    Your vault
                  </button>
                }
              >
                A space that's only ever yours, for private notes, drafts and half-formed ideas. Nobody else can open
                it, not even an administrator. Its docs can still link to your organisations' work, and when something's
                ready, move it into an organisation. Open it as <span className="font-medium">My vault</span> in the
                switcher at the top left.
              </Item>
            )}
          </Items>
          {canManage && first && (
            <Para>
              <span className="mt-3 block">
                As an organisation Admin, you invite people, add products and teams, and set up integrations in the
                organisation's settings:{" "}
                <Go to={`/orgs/${orgs.find((o) => o.role === "Admin" || o.role === "Owner")?.id}`}>open them</Go>.
              </span>
            </Para>
          )}
        </>
      ),
    },
    {
      id: "comments",
      label: "Commenting",
      title: "Comment right on the page",
      icon: MessageSquare,
      body: (
        <>
          <Para>
            Comments are made in your browser with Pinmeld's extension. Open the page you're working on, click the
            extension, and pin a comment to the part of the page it's about.
          </Para>
          <Items>
            <Item name={<Out href={`https://chromewebstore.google.com/detail/${EXTENSION_ID}`}>Get the extension</Out>}>
              For Chrome, Edge, Brave and other Chromium browsers. Sign it in to this server once and it's ready.
            </Item>
            {f.bugContext && (
              <Item name="Screenshots and page details">
                Each comment can take a screenshot, a recording and the details a developer needs: browser, window size,
                console errors and failed requests.
              </Item>
            )}
            {f.liveCursors && (
              <Item name="See who's here">
                When others are on the same page or doc, you see their cursors and what they've selected.
              </Item>
            )}
            <Item name={<Go to="/comments">All comments</Go>}>
              Every comment you can see, by page, with replies, mentions and what's been resolved.
            </Item>
            {f.issueTrackers && (
              <Item name="Issues">
                Turn a comment into a GitHub, GitLab, Jira, Linear or Azure DevOps issue, and its status stays in step.
              </Item>
            )}
            {f.sharing && (
              <Item name="Share links">
                Send a read-only link to a page's comments or a public doc to someone without an account.
              </Item>
            )}
          </Items>
        </>
      ),
    },
    f.docs && {
      id: "docs",
      label: "Docs and more",
      title: "Docs, and what's built on them",
      icon: FileText,
      body: (
        <Items>
          <Item name={first ? <Go to={`/orgs/${first.id}/docs`}>Docs</Go> : "Docs"}>
            Your organisation's knowledge base, edited together live. Link docs and comments with{" "}
            <code className="rounded bg-muted px-1">[[double brackets]]</code>
            {first && (
              <>
                , and see how it all connects on the <Go to={`/orgs/${first.id}/graph`}>graph</Go>
              </>
            )}
            .
          </Item>
          {f.boards && (
            <Item name="Boards">
              A big canvas of doc cards, sticky notes, pictures and links, with arrows wherever docs link each other.
              Make one from the docs sidebar.
            </Item>
          )}
          {f.kanban && (
            <Item name={<Go to="/tasks">Kanbans and tasks</Go>}>
              Columns of tasks with assignees, due dates, tags and sub-tasks. Your tasks from every kanban are in one
              place.
            </Item>
          )}
          {f.sites && (
            <Item name={<Go to="/hosted-sites">Hosted sites</Go>}>
              Upload a built prototype as a zip and comment on it like any other page.
            </Item>
          )}
          {f.siteMaps && (
            <Item name="Site maps">
              Follow a site's links and map every page reached, with broken links and accessibility problems marked.
            </Item>
          )}
          {f.dataSources && (
            <Item name="Charts">
              Charts of live data, such as Prometheus metrics, in docs and on boards, once an organisation Admin
              connects a source.
            </Item>
          )}
          {f.figma && (
            <Item name="Figma">
              Figma frames in docs and on boards, the design laid over the live page in the extension, and comments kept
              in step with Figma.
            </Item>
          )}
        </Items>
      ),
    },
    {
      id: "settings",
      label: "Your settings",
      title: "Make it yours",
      icon: SlidersHorizontal,
      body: (
        <>
          <Para>Everything about you is under Settings, in your account menu at the top right.</Para>
          <Items>
            <Item name={<Go to="/settings/profile">Profile</Go>}>The name people see you as.</Item>
            <Item name={<Go to="/settings/notifications">Notifications</Go>}>
              What you're told about, such as replies and mentions, and whether by email too.
            </Item>
            <Item name={<Go to="/settings/appearance">Appearance</Go>}>Light, dark or your system's theme.</Item>
            {(f.issueTrackers || f.figma === true) && (
              <Item name={<Go to="/settings/tracker-accounts">Connected accounts</Go>}>
                Connect your own {f.issueTrackers ? "issue tracker" : ""}
                {f.issueTrackers && f.figma ? " and " : ""}
                {f.figma ? "Figma" : ""} accounts, so what you do from Pinmeld shows as you.
              </Item>
            )}
            {f.mcp && (
              <Item name={<Go to="/settings/connected-apps">AI assistants</Go>}>
                Let Claude and other assistants read and write comments and docs as you, and see which ones you've let
                in.
              </Item>
            )}
          </Items>
        </>
      ),
    },
    {
      id: "shortcuts",
      label: isDesktop() ? "Desktop app" : "Shortcuts",
      title: isDesktop() ? "Getting around the desktop app" : "Getting around quickly",
      icon: Command,
      body: (
        <>
          <Items>
            <Item name={<Kbd>Ctrl/⌘ K</Kbd>}>The command palette: jump to any page, doc or action by typing.</Item>
            <Item name={<Kbd>?</Kbd>}>Every keyboard shortcut there is.</Item>
            <Item name={<Kbd>g then a letter</Kbd>}>Go straight to a place, such as your home page or comments.</Item>
            {isDesktop() && <Item name={<Kbd>Ctrl/⌘ Alt P</Kbd>}>Bring Pinmeld forward from any app.</Item>}
          </Items>
          {isDesktop() ? (
            <Para>
              <span className="mt-3 block">
                The desktop app keeps your docs, boards and kanbans in a window of their own. Commenting on web pages
                still happens in your browser, with the extension.
              </span>
            </Para>
          ) : (
            <Para>
              <span className="mt-3 block">
                There's a desktop app too, for Linux, macOS and Windows, that keeps your docs, boards and kanbans in a
                window of their own: <Out href="https://github.com/KanyeS/pinmeld/releases">download it</Out>.
              </span>
            </Para>
          )}
          <Para>
            <span className="mt-1 block text-muted-foreground">
              Open this guide again any time from your account menu: <span className="font-medium">Welcome guide</span>.
            </span>
          </Para>
        </>
      ),
    },
  ];
  return pages.filter((p): p is WelcomePage => p !== false);
}

function Kbd({ children }: { children: ReactNode }) {
  return <kbd className="rounded-md border bg-muted px-1.5 py-0.5 font-mono text-xs">{children}</kbd>;
}
