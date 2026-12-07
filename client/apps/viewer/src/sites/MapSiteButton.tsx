import { Waypoints } from "lucide-react";
import { OpenMapperButton } from "@/sitemaps/OpenMapper";

/** The hosted site warning's accept address (SiteWarning.cs): `/sites/{slug}/__pinmeld-accept`. */
const ACCEPT = "__pinmeld-accept";

/**
 * Maps a hosted site with the extension: an optional button next to Open site. Mapping opens the site's pages, which
 * would each show the site's warning, so going ahead accepts it here, where the same warning is given.
 */
export function MapSiteButton({
  siteUrl,
  title,
  orgId,
  projectId,
}: {
  /** The site's address, ending in its folder: https://pinmeld…/sites/{slug}/ */
  siteUrl: string;
  title: string;
  orgId: string;
  projectId: string | null;
}) {
  const accept = () => {
    const folder = new URL(siteUrl).pathname;
    void fetch(`${folder}${ACCEPT}`, {
      method: "POST",
      credentials: "same-origin",
      redirect: "manual",
      body: new URLSearchParams({ return: folder }),
    }).catch(() => undefined);
  };

  return (
    <OpenMapperButton
      link={{ url: siteUrl, scope: siteUrl, title: `${title} map`, orgId, projectId }}
      label="Map this site"
      icon={<Waypoints data-icon="inline-start" />}
      title="Map this site"
      beforeOpen={accept}
      firefoxHint={
        <>
          In this browser, open the site, then choose <strong>Map this site</strong> in the Pinmeld extension's menu.
        </>
      }
    >
      <p>
        The Pinmeld extension opens the site's pages one at a time in your browser and draws a map of them: how they
        link together, broken links, and the accessibility problems on each page. Only this site's pages are visited,
        not the rest of Pinmeld.
      </p>
      <p>Going ahead accepts the site's warning for you: it isn't part of Pinmeld, and its safety isn't guaranteed.</p>
    </OpenMapperButton>
  );
}
