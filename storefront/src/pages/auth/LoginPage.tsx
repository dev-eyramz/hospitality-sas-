import { useEffect, useState } from 'react';
import { useLocation, useNavigate, Link } from 'react-router-dom';
import { useCustomerAuth } from '../../hooks/useCustomerAuth';
import { api } from '../../lib/api';

export function LoginPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const { login, loginWithEmailCode } = useCustomerAuth();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [codeMode, setCodeMode] = useState(false);
  const [codeRequested, setCodeRequested] = useState(false);
  const [resendCooldown, setResendCooldown] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [mustChangePassword, setMustChangePassword] = useState(false);
  const [resendingVerification, setResendingVerification] = useState(false);
  const [verificationMessage, setVerificationMessage] = useState<string | null>(null);

  useEffect(() => {
    if (!codeRequested || resendCooldown === 0) return;
    const timer = window.setTimeout(() => setResendCooldown((seconds) => seconds - 1), 1000);
    return () => window.clearTimeout(timer);
  }, [codeRequested, resendCooldown]);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      if (codeMode && !codeRequested) {
        const result = await api.post<{ message: string }>('/auth/team-login-code', { email });
        setVerificationMessage(result.message);
        setCodeRequested(true);
        setResendCooldown(60);
      } else if (codeMode) {
        await loginWithEmailCode(email, code);
        navigate('/team/order', { state: location.state });
      } else {
        const { mustChangePassword: needsChange } = await login(email, password);
        if (needsChange) {
          setMustChangePassword(true);
        } else {
          navigate('/', { state: location.state });
        }
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Login failed.');
    } finally {
      setSubmitting(false);
    }
  }

  async function resendVerification() {
    setVerificationMessage(null);
    if (!email.trim()) {
      setVerificationMessage('Enter your email address first.');
      return;
    }

    setResendingVerification(true);
    try {
      const result = await api.post<{ message: string }>('/account/resend-verification', { email });
      setVerificationMessage(result.message);
    } catch (err) {
      setVerificationMessage(err instanceof Error ? err.message : 'Could not request verification.');
    } finally {
      setResendingVerification(false);
    }
  }

  if (mustChangePassword) {
    return <ForcedPasswordChange onDone={() => navigate('/', { state: location.state })} />;
  }

  return (
    <div className="max-w-sm mx-auto mt-16 p-6">
      <h1 className="text-xl font-semibold mb-6">Log in</h1>
      <form onSubmit={handleSubmit} className="space-y-4">
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Email"
          type="email" value={email} onChange={(e) => setEmail(e.target.value)} required />
        {!codeMode && <input className="w-full border rounded-lg px-3 py-2" placeholder="Password"
          type="password" value={password} onChange={(e) => setPassword(e.target.value)} required />}
        {codeMode && codeRequested && <input className="w-full border rounded-lg px-3 py-2" placeholder="6-digit email code"
          inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6}
          value={code} onChange={(e) => setCode(e.target.value)} required />}
        {error && <p role="alert" className="text-sm">{error}</p>}
        <button type="submit" disabled={submitting}
          className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {submitting ? (codeMode && !codeRequested ? 'Sending…' : 'Signing in…')
            : codeMode && !codeRequested ? 'Send sign-in code' : codeMode ? 'Verify code and sign in' : 'Log in'}
        </button>
      </form>
      {codeMode ? (
        <p className="text-sm text-gray-500 mt-4">
          <button type="button" className="text-brand-600 underline" onClick={() => { setCodeMode(false); setCodeRequested(false); setCode(''); }}>
            Use password instead
          </button>
          {codeRequested && (resendCooldown > 0
            ? <span className="ml-3">Resend in {resendCooldown}s</span>
            : <button type="button" className="ml-3 text-brand-600 underline"
              disabled={submitting} onClick={() => { setCodeRequested(false); setCode(''); }}>
              Send a new code
            </button>)}
        </p>
      ) : (
        <p className="text-sm text-gray-500 mt-4">
          <Link to="/forgot-password" className="text-brand-600">Forgot your password?</Link>
        </p>
      )}
      {!codeMode && <p className="mt-2 text-sm text-gray-500">
        Team member? <button type="button" className="text-brand-600 underline"
          onClick={() => { setCodeMode(true); setVerificationMessage(null); }}>
          Sign in with email code
        </button>
      </p>}
      <div className="mt-2">
        <button type="button" disabled={resendingVerification} onClick={resendVerification}
          className="text-sm text-brand-600 underline disabled:opacity-50">
          {resendingVerification ? 'Sending…' : 'Resend email verification'}
        </button>
        {verificationMessage && <p className="mt-1 text-sm text-gray-600">{verificationMessage}</p>}
      </div>
      <p className="text-sm text-gray-500 mt-2">
        New here? <Link to="/register" state={location.state} className="text-brand-600 underline">Request an account</Link>
      </p>
      <p className="mt-2 text-sm text-gray-500">
        <Link to="/" state={location.state} className="text-brand-600 underline">Return to the shop</Link>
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
        {error && <p role="alert" className="text-sm">{error}</p>}
        <button type="submit" disabled={submitting}
          className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {submitting ? 'Saving…' : 'Set password'}
        </button>
      </form>
    </div>
  );
}
