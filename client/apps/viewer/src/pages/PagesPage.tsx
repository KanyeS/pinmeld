import { Button } from "@pinmeld/ui/components/button";
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyTitle } from "@pinmeld/ui/components/empty";
import { useQuery } from "@tanstack/react-query";
import { ErrorText, Loading, Page, PageTitle } from "@/components/Layout";
import { OrgScopePicker } from "@/components/OrgScopePicker";
import { PagesTable } from "@/components/PagesTable";
import { usePageTour } from "@/components/tour/usePageTour";
import { useOrgFilter } from "@/lib/orgs";
import { queries } from "@/lib/queries";
import { usePath } from "@/lib/router";

/** Comments: every web page with comments, in the organisations picked (the one you're in, by default). */
export function PagesPage() {
  const all = useQuery(queries.livePages());
  usePageTour("comments", !!all.data);
  const filter = useOrgFilter(usePath());
  const pages = all.data?.filter((p) => filter.shows(p.organizationId, p.projectId));

  return (
    <Page>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <PageTitle>Comments</PageTitle>
        <OrgScopePicker filter={filter} />
      </div>
      <p className="mb-4 text-muted-foreground">
        Web pages with comments, in every product you can see. Open one to see its comments on the page.
      </p>
      <ErrorText error={all.error} />
      {!all.data && !all.error && <Loading />}
      {pages?.length === 0 && (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>No comments{all.data?.length ? ` in ${filter.label}` : " yet"}</EmptyTitle>
            <EmptyDescription>
              On any website, click the Pinmeld toolbar button and choose "Comment on this page".
            </EmptyDescription>
          </EmptyHeader>
          {!!all.data?.length && (
            <EmptyContent>
              <Button variant="outline" size="sm" onClick={() => filter.setScope({ kind: "all" })}>
                Show all organisations
              </Button>
            </EmptyContent>
          )}
        </Empty>
      )}
      {pages && pages.length > 0 && (
        <div data-tour="pages-list">
          <PagesTable pages={pages} showProject />
        </div>
      )}
    </Page>
  );
}
