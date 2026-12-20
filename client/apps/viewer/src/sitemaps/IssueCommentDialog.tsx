import type { SiteMapPageResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { Label } from "@pinmeld/ui/components/label";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useId, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import type { PanelContext } from "./panelContext";
import type { PageIssue } from "./siteMapModel";

export interface CommentTarget {
  page: SiteMapPageResponse;
  issue: PageIssue;
  /** Which of the issue's elements. */
  element: number;
  /** The page's width when it was mapped. */
  width: number;
}

/** The comment's text to start from: the problem, how to fix it, and where it was found. */
export function commentText(issue: PageIssue, mapTitle: string): string {
  return [
    `**${issue.title}**`,
    issue.detail,
    issue.link ? `How to fix it: ${issue.link}` : null,
    `Found by the site map [[${mapTitle}]].`,
  ]
    .filter(Boolean)
    .join("\n\n");
}

/**
 * The comment's anchor, as the extension makes them (packages/overlay): pinned to the element, found again by its
 * selector, or to the page as a whole when the problem isn't about one element.
 */
export function commentAnchor(target: CommentTarget): unknown {
  const element = target.issue.elements[target.element];
  const [x = 0, y = 0, width = target.width, height = 0] = element?.box ?? [];
  return element?.selector
    ? {
        element: {
          path: [element.selector],
          xpath: null,
          tag: element.tag,
          // The skeleton's label isn't the element's own text, and the overlay re-checks text: leave it out.
          text: "",
          box: { x, y, width, height },
        },
      }
    : {
        element: {
          path: ["body"],
          xpath: null,
          tag: "body",
          text: "",
          box: { x: 0, y: 0, width: target.width, height: 0 },
        },
      };
}

/** Leaves a comment on the live page, on the element with the problem, for the team to pick up in the extension. */
export function IssueCommentDialog({
  target,
  context,
  onClose,
}: {
  target: CommentTarget;
  context: PanelContext;
  onClose: () => void;
}) {
  const id = useId();
  const projects = useQuery({ ...queries.orgProjects(context.orgId), enabled: context.projectId === null });
  const choices = (projects.data ?? []).filter((p) => !p.isArchived && p.myRole !== null && p.myRole !== "Viewer");
  const [projectId, setProjectId] = useState(context.projectId);
  const chosen = projectId ?? choices[0]?.id ?? null;
  const [body, setBody] = useState(() => commentText(target.issue, context.mapTitle));
  const [done, setDone] = useState(false);

  const create = useMutation({
    mutationFn: (project: string) =>
      api.post("/api/projects/{projectId}/live/annotations", {
        params: { path: { projectId: project } },
        body: {
          url: target.page.finalUrl ?? target.page.url,
          kind: "Element",
          body,
          anchor: commentAnchor(target) as never,
          geometry: { kind: "Element" } as never,
          viewportWidth: target.width,
          featureId: project === context.projectId ? context.featureId : null,
        },
      }),
    onSuccess: () => setDone(true),
  });

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Comment on this problem</DialogTitle>
          <DialogDescription className="break-all">
            On {target.page.url}
            {target.issue.elements[target.element]?.selector &&
              `, pinned to ${target.issue.elements[target.element]?.selector}`}
          </DialogDescription>
        </DialogHeader>
        {done ? (
          <>
            <p className="text-sm">Comment added. It shows on the page for anyone with the Pinmeld extension.</p>
            <div className="flex justify-end">
              <Button onClick={onClose}>Done</Button>
            </div>
          </>
        ) : (
          <form
            className="flex flex-col gap-3"
            onSubmit={(e) => {
              e.preventDefault();
              if (chosen) create.mutate(chosen);
            }}
          >
            {context.projectId === null && (
              <div className="flex flex-col gap-1">
                <Label htmlFor={`${id}-product`}>Product</Label>
                <NativeSelect id={`${id}-product`} value={chosen ?? ""} onChange={(e) => setProjectId(e.target.value)}>
                  {choices.map((p) => (
                    <NativeSelectOption key={p.id} value={p.id}>
                      {p.name}
                    </NativeSelectOption>
                  ))}
                </NativeSelect>
                {projects.isFetched && choices.length === 0 && (
                  <p className="text-xs text-muted-foreground">
                    You can't comment in any product of this organisation.
                  </p>
                )}
              </div>
            )}
            <div className="flex flex-col gap-1">
              <Label htmlFor={`${id}-body`}>Comment</Label>
              <Textarea id={`${id}-body`} rows={7} value={body} onChange={(e) => setBody(e.target.value)} />
            </div>
            <ErrorText error={create.error} />
            <div className="flex justify-end gap-2">
              <Button type="button" variant="ghost" onClick={onClose}>
                Cancel
              </Button>
              <Button type="submit" disabled={!chosen || !body.trim() || create.isPending}>
                {create.isPending && <Spinner data-icon="inline-start" />}
                Add comment
              </Button>
            </div>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}
