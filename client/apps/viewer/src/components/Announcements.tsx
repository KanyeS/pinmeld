import type { AnnouncementResponse } from "@pinmeld/api";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { CircleCheck, Megaphone, TriangleAlert } from "lucide-react";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import { Link } from "@/lib/router";
import { TopBanner } from "./TopBanner";

type Announcement = AnnouncementResponse;

/** Each tone's icon, on banners. */
export const ANNOUNCEMENT_ICONS = { info: Megaphone, warning: TriangleAlert, success: CircleCheck } as const;

/**
 * Live announcements you haven't dismissed, across the top of every page (ones that can't be dismissed are never read).
 * Dismissing one marks it read under the bell too.
 */
export function AnnouncementBanners() {
  const { data } = useQuery(queries.inbox());
  const client = useQueryClient();
  const shown = (data?.announcements ?? []).filter((a) => !a.read);
  if (shown.length === 0) return null;

  const dismiss = async (id: string) => {
    // Hide it at once; the inbox refetch confirms.
    client.setQueryData(queries.inbox().queryKey, (box) =>
      box
        ? {
            ...box,
            unread: Math.max(0, box.unread - 1),
            announcements: box.announcements.map((a) => (a.id === id ? { ...a, read: true } : a)),
          }
        : box,
    );
    await api.post("/api/notifications/read", { body: { ids: [id] } }).catch(() => undefined);
    void client.invalidateQueries({ queryKey: queries.inbox().queryKey });
  };

  return (
    <>
      {shown.map((a) => (
        <TopBanner
          key={a.id}
          tone={a.tone}
          icon={ANNOUNCEMENT_ICONS[a.tone]}
          onDismiss={a.dismissable ? () => void dismiss(a.id) : undefined}
        >
          <AnnouncementText announcement={a} />
        </TopBanner>
      ))}
    </>
  );
}

/** Title, text and "Read more" link of an announcement. */
export function AnnouncementText({ announcement: a }: { announcement: Announcement }) {
  return (
    <p>
      <span className="font-medium">{a.title}</span>
      {a.body && <> {a.body}</>}
      {a.link && (
        <>
          {" "}
          <AnnouncementLink href={a.link} />
        </>
      )}
    </p>
  );
}

function AnnouncementLink({ href }: { href: string }) {
  const className = "font-medium whitespace-nowrap underline underline-offset-2";
  return href.startsWith("/") ? (
    <Link to={href} className={className}>
      Read more
    </Link>
  ) : (
    <a href={href} target="_blank" rel="noreferrer" className={className}>
      Read more
    </a>
  );
}

/** Who an announcement is for: its product, or the whole organisation. */
export function audienceOf(a: Pick<Announcement, "organizationName" | "projectName">): string {
  return a.projectName ? `${a.organizationName} · ${a.projectName}` : a.organizationName;
}
