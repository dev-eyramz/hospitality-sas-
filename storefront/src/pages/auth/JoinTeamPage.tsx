import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api } from '../../lib/api';

/**
 * Landing page for a team invite link (/join?token=...). The person
 * creates their own login; no KYB because the team was already approved.
 * Works only on the tenant's own storefront URL — the API resolves the
 * tenant from the Host header, so a token from another tenant is rejected.
 */
export function JoinTeamPage() {
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const [form, setForm] = useState({ firstName: '', lastName: '', email: '', phone: '', password: '' });
  const [accepted, setAccepted] = useState(false);
  const [emailMarketingOptIn, setEmailMarketingOptIn] = useState(false);
  const [smsMarketingOptIn, setSmsMarketingOptIn] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);

  const set = (k: keyof typeof form) => (e: React.ChangeEvent<HTMLInputElement>) => {
    if (k === 'phone' && e.target.value !== form.phone) setSmsMarketingOptIn(false);
    if (k === 'email' && e.target.value !== form.email) setEmailMarketingOptIn(false);
    setForm((f) => ({ ...f, [k]: e.target.value }));
  };

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      await api.post('/team/join', {
        token, ...form, phone: form.phone || null,
        acceptedTerms: accepted, acceptedPrivacy: accepted,
        emailMarketingOptIn, smsMarketingOptIn,
      });
      setDone(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not join the team.');
    } finally { setBusy(false); }
  }

  if (!token) return <div className="max-w-sm mx-auto mt-16 p-6 text-gray-600">This invite link is missing its token.</div>;
  if (done) return (
    <div className="max-w-sm mx-auto mt-16 p-6 text-center">
      <p className="mb-4">You're in. You can log in now.</p>
      <Link to="/login" className="text-brand-600 font-medium">Go to login</Link>
    </div>
  );

  return (
    <div className="max-w-sm mx-auto mt-12 p-6">
      <h1 className="text-xl font-semibold mb-6">Join your team</h1>
      <form onSubmit={submit} className="space-y-4">
        <div className="grid grid-cols-2 gap-3">
          <input className="border rounded-lg px-3 py-2" placeholder="First name" required value={form.firstName} onChange={set('firstName')} />
          <input className="border rounded-lg px-3 py-2" placeholder="Last name" required value={form.lastName} onChange={set('lastName')} />
        </div>
        <input type="email" className="w-full border rounded-lg px-3 py-2" placeholder="Email" required value={form.email} onChange={set('email')} />
        <input type="tel" className="w-full border rounded-lg px-3 py-2" placeholder="Phone (optional)" value={form.phone} onChange={set('phone')} />
        <input type="password" minLength={8} className="w-full border rounded-lg px-3 py-2" placeholder="Choose a password (8+ characters)" required value={form.password} onChange={set('password')} />
        <label className="flex items-start gap-2 text-sm text-gray-600">
          <input type="checkbox" className="mt-1" checked={accepted} onChange={(e) => setAccepted(e.target.checked)} />
          I accept the terms of service and privacy policy.
        </label>
        <fieldset className="rounded-lg border p-3 space-y-2">
          <legend className="px-1 text-sm font-medium text-gray-600">Optional marketing messages</legend>
          <label className="flex items-start gap-2 text-sm text-gray-600">
            <input type="checkbox" className="mt-1" checked={emailMarketingOptIn} onChange={(e) => setEmailMarketingOptIn(e.target.checked)} />
            I agree to receive marketing emails.
          </label>
          <label className="flex items-start gap-2 text-sm text-gray-600">
            <input type="checkbox" className="mt-1" checked={smsMarketingOptIn} disabled={!form.phone.trim()} onChange={(e) => setSmsMarketingOptIn(e.target.checked)} />
            I agree to receive marketing SMS messages.
          </label>
          <p className="text-xs text-gray-500">These choices are separate from account and meal-order updates, and can be changed later.</p>
        </fieldset>
        {error && <p role="alert" className="text-sm">{error}</p>}
        <button disabled={busy || !accepted} className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {busy ? 'Joining…' : 'Join team'}
        </button>
      </form>
    </div>
  );
}
