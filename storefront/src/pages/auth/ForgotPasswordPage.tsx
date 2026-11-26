import { useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../../lib/api';

/** Always shows the same confirmation — the API doesn't reveal whether the email exists. */
export function ForgotPasswordPage() {
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      await api.post('/account/forgot-password', { email });
      setSent(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong. Please try again.');
    } finally { setBusy(false); }
  }

  return (
    <div className="max-w-sm mx-auto mt-16 p-6">
      <h1 className="text-xl font-semibold mb-6">Forgot your password?</h1>
      {sent ? (
        <p className="text-sm text-gray-600">If an account exists for that email, we've sent a reset link. It's valid for 1 hour.</p>
      ) : (
        <form onSubmit={submit} className="space-y-4">
          <input type="email" required className="w-full border rounded-lg px-3 py-2" placeholder="Email"
            value={email} onChange={(e) => setEmail(e.target.value)} />
          {error && <p role="alert" className="text-sm">{error}</p>}
          <button disabled={busy} className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
            {busy ? 'Sending…' : 'Send reset link'}
          </button>
        </form>
      )}
      <p className="text-sm text-gray-500 mt-4"><Link to="/login" className="text-brand-600">Back to log in</Link></p>
    </div>
  );
}
