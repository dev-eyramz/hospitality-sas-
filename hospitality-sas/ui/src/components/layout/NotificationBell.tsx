import { useEffect, useRef, useState } from 'react';
import { Bell, Check, CheckCheck } from 'lucide-react';
import { notificationsApi, type InAppNotificationDto } from '../../lib/services';

/**
 * Polling-based, not SignalR-based, despite the backend already
 * pushing "notification:new" live over TenantEventsHub (see
 * UserNotificationRealtimeSender) — this codebase's frontend has no
 * @microsoft/signalr dependency yet anywhere (checked: no other page
 * opens a HubConnection), and adding one is a bigger, separate change
 * (connection lifecycle, auth token handoff to the WS handshake,
 * reconnect/backoff) than this component should silently take on.
 * 30s polling is a deliberate, honest placeholder: correct behavior
 * today, with the real-time upgrade path already built server-side
 * and ready whenever someone wires up a HubConnection here.
 */
const POLL_INTERVAL_MS = 30_000;

export function NotificationBell() {
  const [open, setOpen] = useState(false);
  const [items, setItems] = useState<InAppNotificationDto[]>([]);
  const [unreadCount, setUnreadCount] = useState(0);
  const [loading, setLoading] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);

  const load = async () => {
    try {
      const page = await notificationsApi.inbox({ take: 10 });
      setItems(page.items);
      setUnreadCount(page.unreadCount);
    } catch {
      // Silent — a failed background poll shouldn't surface an error
      // banner in the header; the next poll (or manual open) retries.
    }
  };

  useEffect(() => {
    load();
    const interval = setInterval(load, POLL_INTERVAL_MS);
    return () => clearInterval(interval);
  }, []);

  useEffect(() => {
    function handleClickOutside(e: MouseEvent) {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    }
    document.addEventListener('mousedown', handleClickOutside);
    return () => document.removeEventListener('mousedown', handleClickOutside);
  }, []);

  const handleOpen = () => {
    setOpen(o => !o);
    if (!open) load(); // refresh on open so a stale 30s-old badge doesn't mislead
  };

  const handleMarkRead = async (id: string) => {
    setItems(prev => prev.map(n => n.id === id ? { ...n, isRead: true, readAt: new Date().toISOString() } : n));
    setUnreadCount(c => Math.max(0, c - 1));
    try {
      await notificationsApi.markRead(id);
    } catch {
      load(); // reconcile with server state if the write failed
    }
  };

  const handleMarkAllRead = async () => {
    setLoading(true);
    try {
      await notificationsApi.markAllRead();
      setItems(prev => prev.map(n => ({ ...n, isRead: true })));
      setUnreadCount(0);
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="relative" ref={containerRef}>
      <button
        onClick={handleOpen}
        className="relative text-gray-500 hover:text-gray-800 p-2 rounded-lg hover:bg-gray-100"
        aria-label="Notifications"
      >
        <Bell size={20} />
        {unreadCount > 0 && (
          <span className="absolute top-0.5 right-0.5 min-w-[16px] h-4 px-1 flex items-center justify-center rounded-full bg-red-500 text-white text-[10px] font-semibold leading-none">
            {unreadCount > 9 ? '9+' : unreadCount}
          </span>
        )}
      </button>

      {open && (
        <div className="absolute right-0 mt-2 w-80 max-h-96 overflow-y-auto bg-white rounded-lg shadow-lg border border-gray-200 z-50">
          <div className="flex items-center justify-between px-4 py-3 border-b border-gray-100">
            <span className="font-semibold text-sm text-gray-900">Notifications</span>
            {unreadCount > 0 && (
              <button
                onClick={handleMarkAllRead}
                disabled={loading}
                className="text-xs text-brand-600 hover:text-brand-700 flex items-center gap-1"
              >
                <CheckCheck size={13} /> Mark all read
              </button>
            )}
          </div>

          {items.length === 0 ? (
            <div className="px-4 py-8 text-center text-sm text-gray-400">You're all caught up.</div>
          ) : (
            <ul className="divide-y divide-gray-100">
              {items.map(n => (
                <li key={n.id} className={`px-4 py-3 flex gap-3 ${n.isRead ? '' : 'bg-brand-50/40'}`}>
                  <div className="flex-1 min-w-0">
                    <p className="text-sm font-medium text-gray-900 truncate">{n.title}</p>
                    <p className="text-xs text-gray-500 mt-0.5 line-clamp-2">{n.body}</p>
                    <p className="text-[11px] text-gray-400 mt-1">{new Date(n.createdAt).toLocaleString()}</p>
                  </div>
                  {!n.isRead && (
                    <button
                      onClick={() => handleMarkRead(n.id)}
                      title="Mark as read"
                      className="shrink-0 text-gray-400 hover:text-brand-600 self-start mt-0.5"
                    >
                      <Check size={16} />
                    </button>
                  )}
                </li>
              ))}
            </ul>
          )}

          <a href="/settings/notifications" className="block text-center text-xs text-brand-600 hover:text-brand-700 py-2 border-t border-gray-100">
            Notification preferences
          </a>
        </div>
      )}
    </div>
  );
}
