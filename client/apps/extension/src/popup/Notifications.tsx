import { Button } from "@pinmeld/ui/components/button";
import { cn } from "@pinmeld/ui/lib/utils";
import { useCallback, useEffect, useState } from "react";
import { INBOX_TEXT, inboxActor, inboxItemUrl } from "@/lib/inbox-text";
import { send } from "@/lib/messages";
import type { Announcement, Inbox, InboxItem } from "@/lib/notifications";
import { openInNewTab } from "./browser";

/**
 * The popup's inbox, read when the popup opens (and only when `enabled`), and again after changes: undefined while
 * it loads, null if it couldn't be.
 */
export function useInbox(enabled: boolean): { box: Inbox | null | undefined; reload: () => void } {
  const [box, setBox] = useState<Inbox | null>();
  const reload = useCallback(() => {
    if (!enabled) return;
    void send({ type: "notifications" })
      .then(setBox)
      .catch(() => setBox(null));
  }, [enabled]);
  useEffect(reload, [reload]);
  return { box, reload };
}

/**
 * Live announcements, then recent notifications; opening a notification marks it read and opens it in the web app,
 * and opening an announcement dismisses it. The header's bell shows this list.
 */
export function Notifications({ box, reload }: { box: Inbox | null | undefined; reload: () => void }) {
  if (box === undefined) return null;
  if (!box) return <p className="text-xs text-muted-foreground">Notifications can't be loaded right now.</p>;
  // An older server sends no announcements.
  const announcements = box.announcements ?? [];

  const open = async (item: InboxItem) => {
    await send({ type: "notificationsRead", ids: [item.id] });
    await openInNewTab(inboxItemUrl(item, box.serverUrl));
  };
  const dismiss = async (a: Announcement) => {
    if (a.dismissable && !a.read) await send({ type: "notificationsRead", ids: [a.id] });
    reload();
  };
  const markAllRead = async () => {
    await send({ type: "notificationsRead" });
    reload();
  };

  return (
    <section className="flex flex-col gap-1">
      <div className="flex items-center justify-between">
        <h2 className="text-xs font-semibold tracking-wide text-muted-foreground uppercase">
          Notifications {box.unread > 0 && `(${box.unread})`}
        </h2>
        {box.unread > 0 && (
          <Button variant="link" size="sm" className="h-auto px-0" onClick={() => void markAllRead()}>
            Mark all read
          </Button>
        )}
      </div>
      {announcements.length === 0 && box.items.length === 0 && (
        <p className="py-4 text-center text-xs text-muted-foreground">You're all caught up.</p>
      )}
      <ul className="flex max-h-72 flex-col gap-1 overflow-y-auto">
        {announcements.map((a) => (
          <li key={a.id}>
            <AnnouncementButton announcement={a} serverUrl={box.serverUrl} onOpen={() => void dismiss(a)} />
          </li>
        ))}
        {box.items.map((item) => (
          <li key={item.id}>
            <NotificationButton item={item} onOpen={() => void open(item)} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function NotificationButton({ item, onOpen }: { item: InboxItem; onOpen: () => void }) {
  const who = inboxActor(item);
  const verb = INBOX_TEXT[item.kind] ?? item.kind;
  return (
    <button
      type="button"
      onClick={onOpen}
      className={cn("w-full rounded-lg px-2 py-1.5 text-left hover:bg-muted", item.read && "opacity-70")}
    >
      <span className="block text-xs">
        {!item.read && (
          <span
            role="img"
            aria-label="unread"
            className="mr-1 inline-block size-1.5 rounded-full bg-primary align-middle"
          />
        )}
        {who ? (
          <>
            <strong title={item.actor?.fullName}>{who}</strong> {verb}
          </>
        ) : (
          verb
        )}
      </span>
      <span className="line-clamp-2 text-xs text-muted-foreground">{item.preview}</span>
    </button>
  );
}

const TONE_EDGE: Record<Announcement["tone"], string> = {
  info: "border-sky-500",
  warning: "border-amber-500",
  success: "border-emerald-500",
};

function AnnouncementButton({
  announcement: a,
  serverUrl,
  onOpen,
}: {
  announcement: Announcement;
  serverUrl: string;
  onOpen: () => void;
}) {
  const href = a.link ? (a.link.startsWith("/") ? serverUrl + a.link : a.link) : null;
  // One that can't be dismissed is never unread.
  const unread = a.dismissable && !a.read;
  return (
    <div className={cn("rounded-lg border-l-2 bg-muted/50 px-2 py-1.5", TONE_EDGE[a.tone], a.read && "opacity-70")}>
      <button type="button" onClick={onOpen} className="w-full text-left" title={unread ? "Dismiss" : undefined}>
        <span className="block text-xs">
          {unread && (
            <span
              role="img"
              aria-label="unread"
              className="mr-1 inline-block size-1.5 rounded-full bg-primary align-middle"
            />
          )}
          <strong>{a.title}</strong>
        </span>
        {a.body && <span className="line-clamp-3 text-xs text-muted-foreground">{a.body}</span>}
      </button>
      {href && (
        <button
          type="button"
          className="text-xs font-medium text-primary underline underline-offset-2"
          onClick={() => void openInNewTab(href)}
        >
          Read more
        </button>
      )}
    </div>
  );
}
