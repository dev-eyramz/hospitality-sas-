import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api } from '../../lib/api';

export function ResetPasswordPage() {
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [done, setDone] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    if (password !== confirm) { setError('Passwords do not match.'); return; }
    setBusy(true); setError(null);
    try {
      await api.post('/account/reset-password', { token, newPassword: password });
      setDone(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not reset your password.');
    } finally { setBusy(false); }
  }

  if (!token) return <div className="max-w-sm mx-auto mt-16 p-6 text-gray-600">This reset link is missing its token.</div>;
  if (done) return (
    <div className="max-w-sm mx-auto mt-16 p-6 text-center">
      <p className="mb-4">Your password has been changed. All other sessions were signed out.</p>
      <Link to="/login" className="text-brand-600 font-medium">Log in</Link>
    </div>
  );

  return (
    <div className="max-w-sm mx-auto mt-16 p-6">
      <h1 className="text-xl font-semibold mb-6">Choose a new password</h1>
      <form onSubmit={submit} className="space-y-4">
        <input type="password" minLength={8} required className="w-full border rounded-lg px-3 py-2" placeholder="New password (8+ characters)"
          value={password} onChange={(e) => setPassword(e.target.value)} />
        <input type="password" minLength={8} required className="w-full border rounded-lg px-3 py-2" placeholder="Confirm new password"
          value={confirm} onChange={(e) => setConfirm(e.target.value)} />
        {error && <p role="alert" className="text-sm">{error}</p>}
        <button disabled={busy} className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {busy ? 'Saving…' : 'Change password'}
        </button>
      </form>
    </div>
  );
}
