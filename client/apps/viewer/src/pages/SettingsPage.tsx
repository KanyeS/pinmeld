import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { ThemeSwitch } from "@pinmeld/ui/components/theme-switch";
import { Bell, Bot, Link2, MousePointerClick, Palette, UserRound } from "lucide-react";
import { type FormEvent, useState } from "react";
import { BrowserReviews, ConnectedApps } from "@/components/ConnectedApps";
import { ErrorText, Page, PageTitle, SectionTitle } from "@/components/Layout";
import { type NavGroup, SectionNav } from "@/components/SectionNav";
import { TrackerAccounts } from "@/components/TrackerAccounts";
import { api } from "@/lib/api";
import { useMe } from "@/lib/me";
import { useAction } from "@/lib/query";
import { chooseTheme, useThemeChoice } from "@/lib/theme";

/** Your own settings: who you are to others, and the apps and accounts you connected, one section at a time. */
export function SettingsPage({ section }: { section?: string }) {
  const { me } = useMe();
  const groups: NavGroup[] = [
    {
      label: "Account",
      sections: [
        { id: "profile", label: "Profile", icon: UserRound, render: () => <Profile /> },
        { id: "notifications", label: "Notifications", icon: Bell, render: () => <Notifications /> },
        { id: "appearance", label: "Appearance", icon: Palette, render: () => <Appearance /> },
      ],
    },
    {
      label: "Connections",
      sections: [
        { id: "connected-apps", label: "AI assistants", icon: Bot, render: () => <ConnectedApps /> },
        { id: "browser-reviews", label: "Browser reviews", icon: MousePointerClick, render: () => <BrowserReviews /> },
        ...(me.features.issueTrackers || me.features.figma
          ? [{ id: "tracker-accounts", label: "Connected accounts", icon: Link2, render: () => <TrackerAccounts /> }]
          : []),
      ],
    },
  ];
  return (
    <Page>
      <PageTitle>Settings</PageTitle>
      <SectionNav base="/settings" label="Settings" groups={groups} section={section} />
    </Page>
  );
}

function Profile() {
  const { me } = useMe();
  const [name, setName] = useState(me.preferredName ?? "");
  const [saved, setSaved] = useState(false);
  const { run, error } = useAction();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    setSaved(false);
    const done = await run(() => api.patch("/api/me", { body: { preferredName: name } }));
    setSaved(done.ok);
  };

  return (
    <section>
      <SectionTitle>Your name</SectionTitle>
      <form className="flex max-w-md flex-col gap-3" onSubmit={save}>
        <Field>
          <FieldLabel htmlFor="preferred-name">Name shown to others</FieldLabel>
          <Input
            id="preferred-name"
            value={name}
            maxLength={80}
            placeholder={me.fullName}
            onChange={(e) => setName(e.target.value)}
          />
          <FieldDescription>
            Leave empty to use your name from sign-in, <strong>{me.fullName}</strong>. People can still see that name,
            and your role, when they hover over yours.
          </FieldDescription>
        </Field>
        <div className="flex items-center gap-3">
          <Button type="submit">Save</Button>
          {saved && <span className="text-sm text-muted-foreground">Saved.</span>}
        </div>
        <ErrorText error={error} />
      </form>
    </section>
  );
}

function Notifications() {
  const { me } = useMe();
  const { run, error } = useAction();
  return (
    <section>
      <SectionTitle>Notifications</SectionTitle>
      <label className="flex max-w-md items-start gap-3 text-sm">
        <Checkbox
          className="mt-0.5"
          checked={me.emailNotifications}
          onCheckedChange={(checked) =>
            void run(() => api.patch("/api/me", { body: { emailNotifications: checked === true } }))
          }
        />
        <span>
          Email me when I'm mentioned, when someone replies in a thread I'm in, and when my comment is resolved.
          <span className="block text-muted-foreground">
            Only if your organisation sends notifications by email. You always see them under the bell.
          </span>
        </span>
      </label>
      <ErrorText error={error} />
    </section>
  );
}

function Appearance() {
  const theme = useThemeChoice();
  return (
    <section>
      <SectionTitle>Theme</SectionTitle>
      <div className="flex max-w-md flex-col gap-2">
        <ThemeSwitch value={theme} onChange={chooseTheme} className="w-72" />
        <p className="text-sm text-muted-foreground">
          System follows your computer's light or dark setting. This is kept in this browser.
        </p>
      </div>
    </section>
  );
}
