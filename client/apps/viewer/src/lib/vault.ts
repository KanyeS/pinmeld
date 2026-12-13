import { api, type Me } from "./api";
import { queries } from "./queries";
import { queryClient } from "./query";
import { navigate } from "./router";

/**
 * Your personal vault: an organisation that's only ever yours. Its docs can link to, search and show what you can see in
 * your organisations, and can be moved into one of them (never the other way). It's made the first time you open it.
 */

type Org = Me["organizations"][number];

/** Your vault, if you've opened it before. */
export const vaultOf = (me: Pick<Me, "organizations">): Org | undefined => me.organizations.find((o) => o.isVault);

/** Your organisations, without your vault. */
export const organizationsOf = (me: Pick<Me, "organizations">): Org[] => me.organizations.filter((o) => !o.isVault);

export const isVault = (me: Pick<Me, "organizations">, orgId: string | null | undefined): boolean =>
  !!orgId && me.organizations.some((o) => o.id === orgId && o.isVault);

/** Opens your vault's docs, making the vault first if this is the first time. */
export async function openVault(): Promise<void> {
  const vault = await api.post("/api/me/vault");
  await queryClient.invalidateQueries({ queryKey: queries.me().queryKey });
  navigate(`/orgs/${vault.id}/docs`);
}
