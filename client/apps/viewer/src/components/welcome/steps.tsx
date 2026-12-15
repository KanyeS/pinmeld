import { isDesktop } from "@pinmeld/docs/host";
import type { ReactNode } from "react";
import type { Me } from "@/lib/api";
import { Link } from "@/lib/router";
import { openVault, organizationsOf } from "@/lib/vault";
import { EXTENSION_ID } from "@/sitemaps/OpenMapper";
import { closeWelcome } from "./welcome-store";

/** One stop on the tour: a bubble pointing at a button in the app, or (with no target) a card in the middle. */
export interface TourStep {
  id: string;
  /** The `data-tour` value of the element it points at. A step whose element isn't on screen is left out. */
  target?: string;
  title: string;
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

const linkClass = "font-medium text-primary underline-offset-4 hover:underline";

/** A link to somewhere in the app; following it ends the tour (it's been seen). */
function Go({ to, children }: { to: string; children: ReactNode }) {
  return (
    <Link to={to} onClick={closeWelcome} className={linkClass}>
      {children}
    </Link>
  );
}

function Out({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a href={href} target="_blank" rel="noreferrer" className={linkClass}>
      {children}
    </a>
  );
}

function P({ children, muted }: { children: ReactNode; muted?: boolean }) {
  return (
    <p className={`text-sm leading-relaxed [&:not(:first-child)]:mt-2 ${muted ? "text-muted-foreground" : ""}`}>
      {children}
    </p>
  );
}

function List({ children }: { children: ReactNode }) {
  return (
    <ul className="mt-2 list-disc space-y-1 pl-5 text-sm leading-relaxed marker:text-muted-foreground">{children}</ul>
  );
}

function Kbd({ children }: { children: ReactNode }) {
  return <kbd className="rounded-md border bg-muted px-1.5 py-0.5 font-mono text-xs">{children}</kbd>;
}

/**
 * The welcome tour, for this person on this server: a bubble on each of the top bar's buttons saying what it's for,
 * following the features an administrator left on and their roles.
 */
/** `assistant` is the chat assistant's name, such as Claude or an open model; its step shows only when it's offered. */
export function tourSteps(me: Me, assistant: string): TourStep[] {
  const f = me.features;
  const orgs = organizationsOf(me);
  const managed = orgs.find((o) => o.role === "Admin" || o.role === "Owner");
  const name = me.displayName.split(/\s+/)[0] || me.displayName;
  const desktop = isDesktop();

  const steps: (TourStep | false | undefined)[] = [
    {
      id: "welcome",
      title: `Welcome to Pinmeld, ${name}`,
      body: (
        <>
          <P>
            Pinmeld puts your team's comments on the web pages you're building, right on the part of the page they're
            about{f.docs ? ", next to the docs, boards and plans the work comes from" : ""}.
          </P>
          {orgs.length > 0 ? (
            <List>
              {orgs.map((o) => (
                <li key={o.id}>
                  In <span className="font-medium">{o.name}</span> you're {/^[AEIOU]/.test(o.role) ? "an" : "a"}{" "}
                  {o.role}: you can {ROLES[o.role]}.
                </li>
              ))}
            </List>
          ) : (
            <P>
              You're not in an organisation yet. When someone invites you to one, or you sign in with an email address
              it accepts, it shows up at the top left.
            </P>
          )}
          <P muted>
            Here's a quick look at the buttons along the top. Your administrators chose what this server offers, so
            you'll only see what's on.
          </P>
        </>
      ),
    },
    {
      id: "organisation",
      target: "org-switcher",
      title: "Your organisation",
      body: (
        <>
          <P>Everything belongs to an organisation: your company or team. This is the one you're in. Open it to:</P>
          <List>
            <li>switch to another of yours,</li>
            <li>tick products (the apps and sites you build) to only show what's in them,</li>
            <li>manage its products, members, teams and settings.</li>
            {f.docs && (
              <li>
                open{" "}
                <button
                  type="button"
                  className={linkClass}
                  onClick={() => {
                    closeWelcome();
                    void openVault();
                  }}
                >
                  My vault
                </button>
                , a space only you can ever open, for private notes and drafts.
              </li>
            )}
          </List>
          {managed && (
            <P muted>
              As an Admin of {managed.name}, invite people and add products from{" "}
              <Go to={`/orgs/${managed.id}`}>its settings</Go>.
            </P>
          )}
        </>
      ),
    },
    {
      id: "home",
      target: "nav-home",
      title: "Home",
      body: f.docs ? (
        <P>Your organisation as a graph: every doc and comment, and how they link to each other.</P>
      ) : (
        <P>All your organisations and their products at a glance.</P>
      ),
    },
    f.docs && {
      id: "docs",
      target: "nav-docs",
      title: "Docs",
      body: (
        <>
          <P>
            Your organisation's knowledge base, edited together live. Link docs and comments with{" "}
            <code className="rounded bg-muted px-1">[[double brackets]]</code>.
          </P>
          <DocsExtras f={f} />
        </>
      ),
    },
    {
      id: "comments",
      target: "nav-comments",
      title: "Comments",
      body: (
        <>
          <P>Every comment you can see, by page, with replies, mentions and what's been resolved.</P>
          <P>
            You make them in your browser with Pinmeld's extension: open the page you're working on, click the extension
            and pin a comment to the part it's about.{" "}
            <Out href={`https://chromewebstore.google.com/detail/${EXTENSION_ID}`}>Get the extension</Out>
          </P>
          {(f.bugContext || f.issueTrackers || f.sharing) && (
            <List>
              {f.bugContext && <li>A comment can carry a screenshot, a recording and console errors.</li>}
              {f.issueTrackers && <li>Turn one into a GitHub, GitLab, Jira, Linear or Azure DevOps issue.</li>}
              {f.sharing && <li>Share a read-only link with someone without an account.</li>}
            </List>
          )}
        </>
      ),
    },
    f.kanban && {
      id: "tasks",
      target: "nav-tasks",
      title: "Tasks",
      body: <P>Your tasks from every kanban in one place, with assignees, due dates, tags and sub-tasks.</P>,
    },
    f.sites && {
      id: "sites",
      target: "nav-sites",
      title: "Sites",
      body: (
        <>
          <P>Upload a built prototype as a zip and comment on it like any other page.</P>
          {f.siteMaps && <P>Site maps follow a site's links and mark broken links and accessibility problems.</P>}
        </>
      ),
    },
    {
      id: "assistant",
      target: "claude",
      title: assistant,
      body: (
        <P>
          {assistant} in a panel beside your work, to ask about your docs and comments or write with you.
          {desktop && (
            <>
              {" "}
              Toggle it with <Kbd>Ctrl J</Kbd>.
            </>
          )}
        </P>
      ),
    },
    {
      id: "notifications",
      target: "notifications",
      title: "Notifications",
      body: (
        <P>
          Replies, mentions and requests for access land here. Choose what you're told about, and whether by email too,
          in <Go to="/settings/notifications">notification settings</Go>.
        </P>
      ),
    },
    {
      id: "account",
      target: "account",
      title: "Your account",
      body: <AccountBody me={me} />,
    },
    {
      id: "shortcuts",
      title: "Getting around quickly",
      body: (
        <>
          <List>
            <li>
              <Kbd>Ctrl/⌘ K</Kbd> opens the command palette: jump to any page, doc or action by typing.
            </li>
            <li>
              <Kbd>?</Kbd> lists every keyboard shortcut.
            </li>
            <li>
              <Kbd>g</Kbd> then a letter goes straight to a place, such as Home or Comments.
            </li>
            {desktop && (
              <li>
                <Kbd>Ctrl/⌘ Alt P</Kbd> brings Pinmeld forward from any app.
              </li>
            )}
          </List>
          {!desktop && (
            <P muted>
              There's a desktop app too, keeping docs, boards and kanbans in a window of their own:{" "}
              <Out href="https://github.com/KanyeS/pinmeld/releases">download it</Out>.
            </P>
          )}
        </>
      ),
    },
  ];
  return steps.filter((s): s is TourStep => !!s);
}

function AccountBody({ me }: { me: Me }) {
  const f = me.features;
  return (
    <List>
      <li>
        <Go to="/settings">Settings</Go>: your name, theme and notifications
        {(f.issueTrackers || f.figma === true) && ", connected accounts"}
        {f.mcp && ", the AI assistants you've let in"}.
      </li>
      {f.welcomeGuide && (
        <li>
          <span className="font-medium">Welcome guide</span>: this tour again, any time.
        </li>
      )}
      {me.isSystemAdmin && (
        <li>
          <Go to="/admin">Admin</Go>: this server's settings.
        </li>
      )}
      <li>Sign out.</li>
    </List>
  );
}

function DocsExtras({ f }: { f: Me["features"] }) {
  if (!(f.boards || f.dataSources || f.figma)) return null;
  return (
    <List>
      {f.boards && <li>Boards: a canvas of doc cards, sticky notes and pictures.</li>}
      {f.dataSources && <li>Charts of live data, once an organisation Admin connects a source.</li>}
      {f.figma && <li>Figma frames, kept in step with the design.</li>}
    </List>
  );
}
