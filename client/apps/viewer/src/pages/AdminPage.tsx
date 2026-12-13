import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Field, FieldDescription, FieldGroup, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pinmeld/ui/components/table";
import { useQuery } from "@tanstack/react-query";
import {
  Building2,
  Gauge,
  HardDrive,
  KeyRound,
  Link2,
  Mail,
  Network,
  Paintbrush,
  PlugZap,
  RefreshCw,
  ToggleRight,
  Users,
} from "lucide-react";
import { type FormEvent, useState } from "react";
import { useMe } from "@/App";
import { AppearanceSection } from "@/components/AppearanceSettings";
import { ConfirmButton } from "@/components/ConfirmButton";
import { EmailSetupSection } from "@/components/EmailSetupSection";
import { FeaturesSection } from "@/components/FeaturesSection";
import { ErrorText, Page, PageTitle, SectionTitle } from "@/components/Layout";
import { LinkCards } from "@/components/LinkCards";
import { NetworkAccessSection } from "@/components/NetworkAccessSection";
import { PerformanceSection } from "@/components/PerformanceSection";
import { type NavGroup, SectionNav } from "@/components/SectionNav";
import { AdminSharesSection } from "@/components/Shares";
import { SignInProvidersSection } from "@/components/SignInProvidersSection";
import { StorageSection } from "@/components/StorageSection";
import { TrackerAppsSection } from "@/components/TrackerAppsSection";
import { UpdatesSection } from "@/components/UpdatesSection";
import { type AdminUser, api, type Me } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";
import { navigate } from "@/lib/router";
import { organizationsOf } from "@/lib/vault";

/** The admin pages, grouped the way an administrator thinks about them: who, how they get in, what the server does. */
function adminGroups(me: Me): NavGroup[] {
  const groups: NavGroup[] = [
    {
      label: "People",
      sections: [
        { id: "users", label: "Users", icon: Users, render: () => <UsersSection /> },
        { id: "organisations", label: "Organisations", icon: Building2, render: () => <OrganisationsSection /> },
      ],
    },
    {
      label: "Sign-in & security",
      sections: [
        { id: "sign-in", label: "Sign-in providers", icon: KeyRound, render: () => <SignInProvidersSection /> },
        { id: "network", label: "Network access", icon: Network, render: () => <NetworkAccessSection /> },
        ...(me.features.sharing
          ? [{ id: "shared-links", label: "Shared links", icon: Link2, render: () => <SharedLinksSection /> }]
          : []),
      ],
    },
    {
      label: "Server",
      sections: [
        { id: "features", label: "Features", icon: ToggleRight, render: () => <FeaturesSection /> },
        { id: "appearance", label: "Appearance", icon: Paintbrush, render: () => <AppearanceSection /> },
        ...(me.features.issueTrackers
          ? [{ id: "tracker-apps", label: "Tracker apps", icon: PlugZap, render: () => <TrackerAppsSection /> }]
          : []),
        { id: "email", label: "Email", icon: Mail, render: () => <EmailSetupSection /> },
        { id: "storage", label: "Storage", icon: HardDrive, render: () => <StorageSection scope={{}} /> },
        { id: "performance", label: "Performance", icon: Gauge, render: () => <PerformanceSection /> },
        { id: "updates", label: "Updates", icon: RefreshCw, render: () => <UpdatesSection /> },
      ],
    },
  ];
  return groups;
}

/** Instance administration: a settings-style page with a section list on the left, one section at a time. */
export function AdminPage({ section }: { section?: string }) {
  const { me } = useMe();

  if (!me.isSystemAdmin)
    return (
      <Page>
        <p className="text-destructive">Instance administrators only.</p>
      </Page>
    );

  return (
    <Page>
      <PageTitle>Administration</PageTitle>
      <SectionNav base="/admin" label="Administration" groups={adminGroups(me)} section={section} />
    </Page>
  );
}

function SharedLinksSection() {
  return (
    <section>
      <SectionTitle>Shared links</SectionTitle>
      <AdminSharesSection />
    </section>
  );
}

function OrganisationsSection() {
  const { me } = useMe();
  const [name, setName] = useState("");
  const [domains, setDomains] = useState("");
  const { run, error } = useAction();

  const create = async (e: FormEvent) => {
    e.preventDefault();
    const org = await run(() =>
      api.post("/api/orgs", { body: { name, allowedDomains: domains.split(/[\s,]+/).filter(Boolean) } }),
    );
    if (org.ok) navigate(`/orgs/${org.value.id}`);
  };

  return (
    <section>
      <SectionTitle>Organisations</SectionTitle>
      {organizationsOf(me).length > 0 && (
        <>
          <p className="mb-3 max-w-2xl text-sm text-muted-foreground">The organisations you belong to.</p>
          <LinkCards
            items={organizationsOf(me).map((o) => ({ key: o.id, to: `/orgs/${o.id}`, title: o.name, badge: o.role }))}
          />
        </>
      )}
      <SectionTitle>New organisation</SectionTitle>
      <form className="max-w-md" onSubmit={create}>
        <FieldGroup className="gap-5">
          <Field>
            <FieldLabel htmlFor="org-name">Name</FieldLabel>
            <Input id="org-name" value={name} onChange={(e) => setName(e.target.value)} required maxLength={200} />
          </Field>
          <Field>
            <FieldLabel htmlFor="org-domains">Email domains that join automatically</FieldLabel>
            <Input
              id="org-domains"
              value={domains}
              onChange={(e) => setDomains(e.target.value)}
              placeholder="acme.com"
            />
            <FieldDescription>
              Optional. Google Workspace, or a domain your SSO provider is verified for.
            </FieldDescription>
          </Field>
          <div>
            <Button type="submit">Create organisation</Button>
          </div>
        </FieldGroup>
      </form>
      <div className="mt-4">
        <ErrorText error={error} />
      </div>
    </section>
  );
}

function UsersSection() {
  const { me } = useMe();
  const users = useQuery(queries.admin.users());
  const [filter, setFilter] = useState("");
  const { run, error } = useAction();

  const setDisabled = (user: AdminUser, disabled: boolean) => {
    const path = { params: { path: { userId: user.id } } };
    return run(() =>
      disabled
        ? api.post("/api/admin/users/{userId}/disable", path)
        : api.post("/api/admin/users/{userId}/enable", path),
    );
  };

  const needle = filter.trim().toLowerCase();
  const shown = (users.data ?? []).filter(
    (u) => !needle || [u.displayName, u.preferredName, u.email].some((s) => s?.toLowerCase().includes(needle)),
  );

  return (
    <section>
      <SectionTitle>
        Users
        {users.data && <span className="ml-2 font-sans font-normal text-muted-foreground">{users.data.length}</span>}
      </SectionTitle>
      <p className="mb-3 max-w-2xl text-sm text-muted-foreground">
        Everyone who has signed in to this server. Disabling someone signs them out everywhere at once.
      </p>
      <Input
        className="mb-3 max-w-xs"
        type="search"
        placeholder="Filter by name or email"
        aria-label="Filter users"
        value={filter}
        onChange={(e) => setFilter(e.target.value)}
      />
      <ErrorText error={error ?? users.error} />
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Name</TableHead>
            <TableHead>Email</TableHead>
            <TableHead>Last sign-in</TableHead>
            <TableHead />
          </TableRow>
        </TableHeader>
        <TableBody>
          {shown.map((u) => (
            <TableRow key={u.id} className={u.isDisabled ? "opacity-50" : undefined}>
              <TableCell>
                <span className="flex items-center gap-2">
                  {u.preferredName ? (
                    <>
                      {u.preferredName} <span className="text-muted-foreground">({u.displayName})</span>
                    </>
                  ) : (
                    u.displayName
                  )}
                  {u.isSystemAdmin && <Badge variant="secondary">Admin</Badge>}
                  {u.isDisabled && <Badge variant="outline">Disabled</Badge>}
                </span>
              </TableCell>
              <TableCell className="text-muted-foreground">{u.email}</TableCell>
              <TableCell className="text-muted-foreground">{timeAgo(u.lastSignInAt)}</TableCell>
              <TableCell className="text-right">
                {u.id !== me.id &&
                  (u.isDisabled ? (
                    <Button variant="outline" size="sm" onClick={() => void setDisabled(u, false)}>
                      Enable
                    </Button>
                  ) : (
                    <ConfirmButton
                      title={`Disable ${u.email}?`}
                      description="They are signed out everywhere immediately."
                      confirmLabel="Disable"
                      onConfirm={() => void setDisabled(u, true)}
                    >
                      Disable
                    </ConfirmButton>
                  ))}
              </TableCell>
            </TableRow>
          ))}
          {users.data && shown.length === 0 && (
            <TableRow>
              <TableCell colSpan={4} className="text-muted-foreground">
                No one matches “{filter}”.
              </TableCell>
            </TableRow>
          )}
        </TableBody>
      </Table>
    </section>
  );
}
