import type { AnnouncementResponse, InboxResponse, NotificationResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Bell, Megaphone } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";
import { navigate } from "@/lib/router";
import { AnnouncementText, audienceOf } from "./Announcements";

type InboxItem = NotificationResponse;

const KIND_TEXT: Record<InboxItem["kind"], string> = {
  mention: "mentioned you",
  reply: "replied",
  resolved: "resolved your comment",
  issue_closed: "An issue linked to your comment was closed",
  issue_comment: "New comment on a linked issue",
  access_requested: "asked for access",
  access_granted: "gave you access",
  access_declined: "declined your access request",
  task_assigned: "assigned you a task",
  task_due: "A task of yours is due today",
  task_overdue: "A task of yours is overdue",
};

/** Notifications that come from a tracker, not a person: no name in front. */
const FROM_TRACKER = new Set<InboxItem["kind"]>(["issue_closed", "issue_comment", "task_due", "task_overdue"]);

const EMPTY: InboxResponse = { unread: 0, items: [], announcements: [] };

/**
 * The in-app inbox: a bell with the unread count, live announcements, and the recent notifications. Checks for new ones
 * every minute (the inbox query, shared with the announcement banners).
 */
export function NotificationBell() {
  const inbox = useQuery(queries.inbox()).data ?? EMPTY;
  const client = useQueryClient();
  const load = () => void client.invalidateQueries({ queryKey: queries.inbox().queryKey });
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);

  // Close when clicking elsewhere.
  useEffect(() => {
    if (!open) return;
    const onDown = (e: PointerEvent) => !box.current?.contains(e.target as Node) && setOpen(false);
    document.addEventListener("pointerdown", onDown);
    return () => document.removeEventListener("pointerdown", onDown);
  }, [open]);

  const go = async (item: InboxItem) => {
    setOpen(false);
    if (!item.read) await api.post("/api/notifications/read", { body: { ids: [item.id] } }).catch(() => undefined);
    load();
    navigate(
      item.annotationId
        ? `/comments/${item.annotationId}`
        : item.docId
          ? `/orgs/${item.organizationId}/docs/${item.docId}${item.taskKey ? `?task=${encodeURIComponent(item.taskKey)}` : ""}`
          : item.projectId
            ? `/projects/${item.projectId}${item.kind === "access_requested" ? "#access" : ""}`
            : "/",
    );
  };

  return (
    <div ref={box} className="relative">
      <Button
        variant="ghost"
        size="icon"
        className="relative size-9"
        data-tour="notifications"
        aria-label={`Notifications${inbox.unread ? `, ${inbox.unread} unread` : ""}`}
        onClick={() => setOpen(!open)}
      >
        <Bell />
        {inbox.unread > 0 && (
          <span className="absolute -top-0.5 -right-0.5 min-w-4 rounded-full bg-primary px-1 text-[10px] leading-4 font-semibold text-primary-foreground">
            {inbox.unread > 99 ? "99+" : inbox.unread}
          </span>
        )}
      </Button>
      {open && (
        <div className="absolute right-0 z-20 mt-2 w-80 rounded-2xl border bg-popover p-2 text-popover-foreground shadow-xl">
          <div className="flex items-center justify-between px-2 pb-1">
            <span className="text-sm font-semibold">Notifications</span>
            {inbox.unread > 0 && (
              <Button
                variant="link"
                size="sm"
                className="h-auto px-0"
                onClick={async () => {
                  await api.post("/api/notifications/read", { body: { all: true } });
                  load();
                }}
              >
                Mark all read
              </Button>
            )}
          </div>
          {inbox.announcements.length > 0 && (
            <ul className="mb-1 border-b pb-1">
              {inbox.announcements.map((a) => (
                <li key={a.id}>
                  <AnnouncementItem
                    announcement={a}
                    onRead={async () => {
                      await api.post("/api/notifications/read", { body: { ids: [a.id] } }).catch(() => undefined);
                      load();
                    }}
                  />
                </li>
              ))}
            </ul>
          )}
          {inbox.items.length === 0 && inbox.announcements.length === 0 ? (
            <p className="px-2 py-6 text-center text-sm text-muted-foreground">
              Nothing yet. You'll hear about mentions, replies and resolved comments here.
            </p>
          ) : (
            <ul className="max-h-96 overflow-y-auto">
              {inbox.items.map((item) => (
                <li key={item.id}>
                  <button
                    type="button"
                    onClick={() => void go(item)}
                    className={`w-full rounded-xl px-2 py-2 text-left hover:bg-muted ${item.read ? "opacity-70" : ""}`}
                  >
                    <span className="block text-sm">
                      {!item.read && (
                        <span
                          role="img"
                          aria-label="unread"
                          className="mr-1.5 inline-block size-2 rounded-full bg-primary"
                        />
                      )}
                      {FROM_TRACKER.has(item.kind) ? (
                        KIND_TEXT[item.kind]
                      ) : (
                        <>
                          <strong title={item.actor?.fullName}>{item.actor?.displayName ?? "Someone"}</strong>{" "}
                          {KIND_TEXT[item.kind]}
                        </>
                      )}
                    </span>
                    <span className="mt-0.5 line-clamp-2 block text-sm text-muted-foreground">{item.preview}</span>
                    <span className="mt-0.5 block truncate text-xs text-muted-foreground">
                      {item.where} · {timeAgo(item.createdAt)}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}

/**
 * An announcement under the bell: its whole text (not a link to elsewhere); unread until dismissed here or on its banner,
 * unless it can't be dismissed (then never unread).
 */
function AnnouncementItem({ announcement: a, onRead }: { announcement: AnnouncementResponse; onRead: () => void }) {
  return (
    <div className={`rounded-xl px-2 py-2 text-sm ${a.read ? "opacity-70" : ""}`}>
      <span className="mb-0.5 flex items-center gap-1.5 text-xs text-muted-foreground">
        {a.dismissable && !a.read && (
          <span role="img" aria-label="unread" className="inline-block size-2 rounded-full bg-primary" />
        )}
        <Megaphone className="size-3.5" />
        <span className="truncate">
          {audienceOf(a)} · {timeAgo(a.startsAt)}
        </span>
        {a.dismissable && !a.read && (
          <Button variant="link" size="sm" className="ml-auto h-auto px-0 text-xs" onClick={onRead}>
            Dismiss
          </Button>
        )}
      </span>
      <AnnouncementText announcement={a} />
    </div>
  );
}
