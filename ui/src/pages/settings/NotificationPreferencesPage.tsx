import { useMemo, useState } from 'react';
import { Bell, Mail, Smartphone, MonitorSmartphone } from 'lucide-react';
import { notificationsApi, type NotificationPreferenceDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner } from '../../components/shared';

const CHANNEL_NAMES = ['Email', 'Push', 'InApp'] as const;
type NotificationChannelName = typeof CHANNEL_NAMES[number];

const CHANNEL_META: Record<NotificationChannelName, { label: string; icon: React.ReactNode }> = {
  Email: { label: 'Email', icon: <Mail size={14} /> },
  Push: { label: 'Push', icon: <Smartphone size={14} /> },
  InApp: { label: 'In-app', icon: <MonitorSmartphone size={14} /> },
};

function getChannelMeta(channel: NotificationPreferenceDto['channel']) {
  const name = typeof channel === 'number'
    ? CHANNEL_NAMES[channel]
    : CHANNEL_NAMES.find(value => value.toLowerCase() === channel.toLowerCase());
  return name
    ? { ...CHANNEL_META[name], supported: true }
    : { label: `Other channel (${String(channel)})`, icon: <Bell size={14} />, supported: false };
}

/**
 * One row per notification category, one toggle per channel — the
 * grid GetAllAsync (NotificationPreferenceService) returns already
 * carries every (category, channel) pair with its effective on/off
 * state (defaulting to on when the user has never touched it), so
 * this page just needs to render + PUT on toggle, no client-side
 * default-filling logic.
 */
export function NotificationPreferencesPage() {
  const { data: prefs, loading, error, refresh } = useApi(() => notificationsApi.getPreferences());
  const [savingKey, setSavingKey] = useState<string | null>(null);

  const grouped = useMemo(() => {
    const byCategory = new Map<string, NotificationPreferenceDto[]>();
    for (const p of prefs ?? []) {
      const list = byCategory.get(p.category) ?? [];
      list.push(p);
      byCategory.set(p.category, list);
    }
    return Array.from(byCategory.entries());
  }, [prefs]);

  const handleToggle = async (pref: NotificationPreferenceDto) => {
    const key = `${pref.category}:${pref.channel}`;
    setSavingKey(key);
    try {
      await notificationsApi.setPreference(pref.category, pref.channel, !pref.isEnabled);
      await refresh();
    } finally {
      setSavingKey(null);
    }
  };

  if (loading) return <LoadingSpinner message="Loading notification preferences..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="card p-6">
        <div className="flex items-center gap-3 mb-6">
          <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center"><Bell size={20} className="text-brand-600" /></div>
          <div>
            <h3 className="text-lg font-semibold">Notification Preferences</h3>
            <p className="text-sm text-gray-500">Choose which notifications you receive, and on which channels.</p>
          </div>
        </div>

        {grouped.length === 0 ? (
          <p className="text-sm text-gray-400">No notification categories configured yet.</p>
        ) : (
          <div className="space-y-6">
            {grouped.map(([category, channelPrefs]) => (
              <div key={category} className="border border-gray-100 rounded-lg p-4">
                <p className="font-medium text-gray-900 mb-3">{category}</p>
                <div className="flex flex-wrap gap-6">
                  {channelPrefs.map(p => {
                    const key = `${p.category}:${p.channel}`;
                    const meta = getChannelMeta(p.channel);
                    return (
                      <label key={key} className="flex items-center gap-2 cursor-pointer select-none">
                        <button
                          type="button"
                          role="switch"
                          aria-checked={p.isEnabled}
                          disabled={savingKey === key || !meta.supported}
                          onClick={() => handleToggle(p)}
                          className={`relative inline-flex h-5 w-9 items-center rounded-full transition-colors ${p.isEnabled ? 'bg-brand-600' : 'bg-gray-300'} ${savingKey === key ? 'opacity-60' : ''}`}
                        >
                          <span className={`inline-block h-3.5 w-3.5 transform rounded-full bg-white transition-transform ${p.isEnabled ? 'translate-x-4.5' : 'translate-x-1'}`} />
                        </button>
                        <span className="flex items-center gap-1 text-sm text-gray-700">
                          {meta.icon} {meta.label}
                        </span>
                      </label>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
