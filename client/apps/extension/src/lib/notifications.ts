import type { AnnouncementResponse, InboxResponse, NotificationResponse } from "@pinmeld/api";
import { api } from "./api";
import { getSettings, isPaused } from "./settings";

/**
 * Notifications, background side: the unread count on the toolbar icon, refreshed every minute, and the recent ones for
 * the popup and the in-page panel. (A tab where live cursors are on shows LIVE on the icon instead; the panel's bell still counts.)
 */

export type InboxItem = NotificationResponse;

/** An organisation's or product's announcement, shown above the notifications until it's dismissed (marked read). */
export type Announcement = AnnouncementResponse;

export interface Inbox extends InboxResponse {
  /** The Pinmeld server, for opening a notification in the web app. */
  serverUrl: string;
}

const ALARM = "pinmeld-notifications";

export function startNotifications(): void {
  chrome.alarms.onAlarm.addListener((alarm) => {
    if (alarm.name === ALARM) void refreshBadge().catch(() => undefined);
  });
  void isPaused().then((paused) => (paused ? pauseNotifications() : resumeNotifications()));
}

/** Polls the unread count every minute. */
export async function resumeNotifications(): Promise<void> {
  await chrome.alarms.create(ALARM, { periodInMinutes: 1 });
  await refreshBadge().catch(() => undefined);
}

/** Paused: no alarm, so the background isn't woken every minute, and no count on the icon. */
export async function pauseNotifications(): Promise<void> {
  await chrome.alarms.clear(ALARM);
  await chrome.action.setBadgeText({ text: "" }).catch(() => undefined);
}

export async function inbox(limit = 8): Promise<Inbox> {
  const { serverUrl } = await getSettings();
  const result = await api.get("/api/notifications", { params: { query: { limit } } });
  await showCount(result.unread);
  return { ...result, serverUrl: new URL(serverUrl!).origin };
}

export async function markRead(ids: string[] | null): Promise<void> {
  await api.post("/api/notifications/read", { body: ids ? { ids } : { all: true } });
  await refreshBadge();
}

async function refreshBadge(): Promise<void> {
  const { serverUrl, tokens } = await getSettings();
  if (!serverUrl || !tokens) return showCount(0);
  const { unread } = await api.get("/api/notifications", { params: { query: { limit: 1 } } });
  await showCount(unread);
}

async function showCount(unread: number): Promise<void> {
  // For the in-page panel's bell, which follows this rather than asking the server itself.
  await chrome.storage.local.set({ unreadCount: unread });
  await chrome.action.setBadgeText({ text: unread > 0 ? (unread > 99 ? "99+" : String(unread)) : "" });
  await chrome.action.setBadgeBackgroundColor({ color: "#6d28d9" });
}
