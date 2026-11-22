import { useState } from 'react';
import { useNavigate, Link } from 'react-router-dom';
import { useCustomerAuth } from '../../hooks/useCustomerAuth';
import { api } from '../../lib/api';

export function LoginPage() {
  const navigate = useNavigate();
  const { login } = useCustomerAuth();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [mustChangePassword, setMustChangePassword] = useState(false);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      const { mustChangePassword: needsChange } = await login(email, password);
      if (needsChange) {
        setMustChangePassword(true);
      } else {
        navigate('/');
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Login failed.');
    } finally {
      setSubmitting(false);
    }
  }

  if (mustChangePassword) {
    return <ForcedPasswordChange onDone={() => navigate('/')} />;
  }

  return (
    <div className="max-w-sm mx-auto mt-16 p-6">
      <h1 className="text-xl font-semibold mb-6">Log in</h1>
      <form onSubmit={handleSubmit} className="space-y-4">
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Email"
          type="email" value={email} onChange={(e) => setEmail(e.target.value)} required />
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Password"
          type="password" value={password} onChange={(e) => setPassword(e.target.value)} required />
        {error && <p className="text-sm text-red-600">{error}</p>}
        <button type="submit" disabled={submitting}
          className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {submitting ? 'Logging in…' : 'Log in'}
        </button>
      </form>
      <p className="text-sm text-gray-500 mt-4">
        <Link to="/forgot-password" className="text-brand-600">Forgot your password?</Link>
      </p>
      <p className="text-sm text-gray-500 mt-2">
        New here? <Link to="/register" className="text-brand-600 underline">Create an account</Link>
      </p>
    </div>
  );
}

/** Forced on first login after approval — see CustomerAccountService's
 * MustChangePassword flag. The temporary password sent at approval
 * time is never allowed to remain the account's working password. */
function ForcedPasswordChange({ onDone }: { onDone: () => void }) {
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      await api.post('/auth/change-password', { currentPassword, newPassword });
      onDone();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not change password.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="max-w-sm mx-auto mt-16 p-6">
      <h1 className="text-xl font-semibold mb-2">Set a new password</h1>
      <p className="text-sm text-gray-500 mb-6">
        This is your first login — please replace your temporary password.
      </p>
      <form onSubmit={handleSubmit} className="space-y-4">
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Temporary password"
          type="password" value={currentPassword} onChange={(e) => setCurrentPassword(e.target.value)} required />
        <input className="w-full border rounded-lg px-3 py-2" placeholder="New password"
          type="password" value={newPassword} onChange={(e) => setNewPassword(e.target.value)} required minLength={8} />
        {error && <p className="text-sm text-red-600">{error}</p>}
        <button type="submit" disabled={submitting}
          className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {submitting ? 'Saving…' : 'Set password'}
        </button>
      </form>
    </div>
  );
}
