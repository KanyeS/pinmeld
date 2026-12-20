import { Button } from "@pinmeld/ui/components/button";
import { Field, FieldDescription, FieldGroup, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { type FormEvent, useState } from "react";
import { ErrorText, SectionTitle } from "@/components/Layout";
import { LinkCards } from "@/components/LinkCards";
import { api } from "@/lib/api";
import { useMe } from "@/lib/me";
import { useAction } from "@/lib/query";
import { navigate } from "@/lib/router";
import { organizationsOf } from "@/lib/vault";

/** Lists the organisations you're in and makes new ones; by default a new one opens, unless `onCreated` says otherwise. */
export function OrganisationsSection({ onCreated }: { onCreated?: (orgId: string) => void } = {}) {
  const { me } = useMe();
  const [name, setName] = useState("");
  const [domains, setDomains] = useState("");
  const { run, error } = useAction();

  const create = async (e: FormEvent) => {
    e.preventDefault();
    const org = await run(() =>
      api.post("/api/orgs", { body: { name, allowedDomains: domains.split(/[\s,]+/).filter(Boolean) } }),
    );
    if (!org.ok) return;
    setName("");
    setDomains("");
    if (onCreated) onCreated(org.value.id);
    else navigate(`/orgs/${org.value.id}`);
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
