import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface Preferences {
  emailMarketingOptIn: boolean;
  emailMarketingConsentAt: string | null;
  smsMarketingOptIn: boolean;
  smsMarketingConsentAt: string | null;
  canUseSms: boolean;
}

export function CommunicationPreferencesPage() {
  const [preferences, setPreferences] = useState<Preferences | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    api.get<Preferences>('/auth/me/communication-preferences')
      .then(setPreferences)
      .catch(err => setError(err instanceof Error ? err.message : 'Could not load preferences.'))
      .finally(() => setLoading(false));
  }, []);

  async function save() {
    if (!preferences) return;
    setSaving(true);
    setError(null);
    setSaved(false);
    try {
      await api.request('/auth/me/communication-preferences', {
        method: 'PUT',
        body: JSON.stringify({
          emailMarketingOptIn: preferences.emailMarketingOptIn,
          smsMarketingOptIn: preferences.smsMarketingOptIn,
        }),
      });
      setSaved(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save preferences.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <main className="max-w-xl mx-auto px-4 py-8">
      <Link to="/" className="text-sm text-brand-600">Back to menu</Link>
      <h1 className="mt-4 text-xl font-semibold">Communication preferences</h1>
      <p className="mt-2 text-sm text-gray-600">
        Marketing consent is optional and separate from account, order, and meal-order updates.
        You can opt out at any time.
      </p>

      {loading && <p role="status" className="mt-6 text-sm text-gray-500">Loading preferences…</p>}
      {error && <p role="alert" className="mt-4 rounded bg-red-50 p-3 text-sm text-red-700">{error}</p>}
      {saved && <p role="status" className="mt-4 rounded bg-green-50 p-3 text-sm text-green-700">Preferences saved.</p>}

      {!loading && preferences && (
        <section className="mt-6 space-y-4 rounded-xl border bg-white p-5">
          <label className="flex items-start gap-3 text-sm">
            <input
              type="checkbox"
              checked={preferences.emailMarketingOptIn}
              onChange={event => setPreferences({ ...preferences, emailMarketingOptIn: event.target.checked })}
            />
            <span>
              <span className="font-medium">Marketing emails</span>
              {preferences.emailMarketingConsentAt && <span className="mt-1 block text-xs text-gray-500">Preference updated {new Date(preferences.emailMarketingConsentAt).toLocaleDateString()}</span>}
            </span>
          </label>
          <label className="flex items-start gap-3 text-sm">
            <input
              type="checkbox"
              checked={preferences.smsMarketingOptIn}
              disabled={!preferences.canUseSms}
              onChange={event => setPreferences({ ...preferences, smsMarketingOptIn: event.target.checked })}
            />
            <span>
              <span className="font-medium">Marketing SMS messages</span>
              {!preferences.canUseSms && <span className="mt-1 block text-xs text-gray-500">Add a phone number to enable this channel.</span>}
              {preferences.smsMarketingConsentAt && <span className="mt-1 block text-xs text-gray-500">Preference updated {new Date(preferences.smsMarketingConsentAt).toLocaleDateString()}</span>}
            </span>
          </label>
          <button type="button" className="rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50" onClick={() => void save()} disabled={saving}>
            {saving ? 'Saving…' : 'Save preferences'}
          </button>
        </section>
      )}
    </main>
  );
}
