import { useEffect, useRef, useState } from 'react';
import { Navigate, useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '../../hooks/useAuth';
import { api } from '../../lib/api';
import { ClipboardList, Eye, EyeOff, ShieldCheck } from 'lucide-react';
import { ThemeToggle } from '../../components/shared/ThemeToggle';

/// "Sign in with Google/Apple" buttons — step 1 of the OAuth flow.
/// Requests an authorize URL from the API (which persists the PKCE
/// verifier + anti-CSRF state server-side, see OAuthLoginService) and
/// does a plain browser navigation to the provider; the provider then
/// redirects back to /auth/callback/:provider (see OAuthCallbackPage
/// below), which is where step 2 actually happens.
function OAuthButtons({ subdomain }: { subdomain: string }) {
  const [busyProvider, setBusyProvider] = useState<string | null>(null);
  const [error, setError] = useState('');

  const startOAuth = async (provider: 'google' | 'apple') => {
    setError('');
    if (!subdomain) {
      setError('Enter your tenant subdomain above first.');
      return;
    }
    setBusyProvider(provider);
    try {
      localStorage.setItem('tenant_subdomain', subdomain);
      const redirectUri = `${window.location.origin}/auth/callback/${provider}`;
      const res = await api.post<{ url: string }>(`/auth/oauth/${provider}/authorize-url`, { redirectUri, subdomain });
      window.location.href = res.url;
    } catch (err) {
      setError(err instanceof Error ? err.message : `Could not start ${provider} sign-in`);
      setBusyProvider(null);
    }
  };

  return (
    <div className="space-y-3">
      <div className="relative">
        <div className="absolute inset-0 flex items-center"><div className="w-full border-t border-gray-200" /></div>
        <div className="relative flex justify-center text-xs"><span className="bg-white px-2 text-gray-400">or continue with</span></div>
      </div>
      {error && <p role="alert" className="text-xs text-red-600 text-center">{error}</p>}
      <div className="grid grid-cols-2 gap-3">
        <button type="button" disabled={busyProvider !== null} onClick={() => startOAuth('google')}
          className="flex items-center justify-center gap-2 border border-gray-300 rounded-lg py-2.5 text-sm font-medium text-gray-700 hover:bg-gray-50 disabled:opacity-50">
          <svg width="16" height="16" viewBox="0 0 24 24"><path fill="#4285F4" d="M22.56 12.25c0-.78-.07-1.53-.2-2.25H12v4.26h5.92a5.06 5.06 0 0 1-2.2 3.32v2.77h3.57c2.08-1.92 3.28-4.74 3.28-8.1z"/><path fill="#34A853" d="M12 23c2.97 0 5.46-.98 7.28-2.66l-3.57-2.77c-.99.66-2.25 1.06-3.71 1.06-2.86 0-5.29-1.93-6.16-4.53H2.18v2.85A11 11 0 0 0 12 23z"/><path fill="#FBBC05" d="M5.84 14.09A6.6 6.6 0 0 1 5.5 12c0-.73.13-1.43.34-2.09V7.06H2.18A11 11 0 0 0 1 12c0 1.77.43 3.45 1.18 4.94l3.66-2.85z"/><path fill="#EA4335" d="M12 5.38c1.62 0 3.06.56 4.21 1.64l3.15-3.15C17.45 2.09 14.97 1 12 1a11 11 0 0 0-9.82 6.06l3.66 2.85c.87-2.6 3.3-4.53 6.16-4.53z"/></svg>
          {busyProvider === 'google' ? '...' : 'Google'}
        </button>
        <button type="button" disabled={busyProvider !== null} onClick={() => startOAuth('apple')}
          className="flex items-center justify-center gap-2 border border-gray-300 rounded-lg py-2.5 text-sm font-medium text-gray-700 hover:bg-gray-50 disabled:opacity-50">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor"><path d="M16.365 1.43c0 1.14-.415 2.06-1.245 2.76-.83.7-1.83 1.1-3 1.1-.045-1.11.42-2.06 1.24-2.76.82-.7 1.83-1.09 3-1.1zM20.5 17.19c-.34.8-.74 1.54-1.2 2.24-.63.94-1.15 1.6-1.55 1.97-.63.6-1.3.9-2.02.92-.52.02-1.15-.15-1.9-.5-.75-.36-1.44-.53-2.06-.53-.65 0-1.35.17-2.11.53-.76.35-1.37.53-1.83.55-.7.03-1.4-.28-2.09-.94-.44-.4-.98-1.09-1.62-2.06-.68-1.04-1.24-2.24-1.68-3.6-.47-1.47-.7-2.9-.7-4.28 0-1.58.34-2.94 1.03-4.08a5.97 5.97 0 0 1 2.15-2.16 5.7 5.7 0 0 1 2.9-.83c.55 0 1.28.19 2.2.55.92.36 1.5.55 1.76.55.19 0 .84-.21 1.94-.63 1.04-.4 1.92-.56 2.65-.5 1.96.16 3.43.93 4.4 2.32-1.75 1.06-2.62 2.55-2.6 4.46.02 1.5.55 2.74 1.6 3.72.48.45 1 .8 1.59 1.05-.13.36-.26.7-.4 1.03z"/></svg>
          {busyProvider === 'apple' ? '...' : 'Apple'}
        </button>
      </div>
    </div>
  );
}

/// Second step of an MFA-gated login — password (or OAuth) was
/// already correct, this collects the 6-digit authenticator code (or
/// an XXXX-XXXX backup code) and completes the login.
function MfaPrompt({ challengeToken, onCancel }: { challengeToken: string; onCancel: () => void }) {
  const { verifyMfa } = useAuth();
  const [code, setCode] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      await verifyMfa(challengeToken, code);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Invalid code');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="text-center">
      <div className="mx-auto w-12 h-12 bg-brand-100 rounded-xl flex items-center justify-center mb-4">
        <ShieldCheck size={24} className="text-brand-600" />
      </div>
      <h2 className="text-2xl font-bold text-gray-900">Two-factor verification</h2>
      <p className="mt-2 text-sm text-gray-600">Enter the 6-digit code from your authenticator app, or one of your backup codes.</p>
      <form onSubmit={handleSubmit} className="mt-6 space-y-4 text-left">
        {error && <div role="alert" className="bg-red-50 border border-red-200 text-red-700 px-4 py-3 rounded-lg text-sm">{error}</div>}
        <input
          autoFocus
          value={code}
          onChange={e => setCode(e.target.value)}
          className="input-field text-center text-lg tracking-widest"
          placeholder="123456"
          maxLength={9}
        />
        <button type="submit" disabled={loading || code.length < 6} className="btn-primary w-full py-3">
          {loading ? 'Verifying...' : 'Verify'}
        </button>
        <button type="button" onClick={onCancel} className="w-full text-center text-sm text-gray-500 hover:text-gray-700">
          Back to sign in
        </button>
      </form>
    </div>
  );
}

export function LoginPage() {
  const { isAuthenticated, login } = useAuth();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [subdomain, setSubdomain] = useState(() => localStorage.getItem('tenant_subdomain') || '');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);
  const [mfaChallengeToken, setMfaChallengeToken] = useState<string | null>(null);

  if (isAuthenticated) return <Navigate to="/" replace />;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      localStorage.setItem('tenant_subdomain', subdomain);
      const challenge = await login(email, password, subdomain);
      if (challenge) setMfaChallengeToken(challenge.mfaChallengeToken);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Login failed');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="relative min-h-screen flex">
      <div className="absolute right-4 top-4 z-20">
        <ThemeToggle />
      </div>
      <div className="flex-1 flex items-center justify-center px-4 sm:px-6 lg:px-8">
        <div className="w-full max-w-md space-y-8">
          {mfaChallengeToken ? (
            <MfaPrompt challengeToken={mfaChallengeToken} onCancel={() => setMfaChallengeToken(null)} />
          ) : (
          <>
          <div className="text-center">
            <div className="mx-auto w-12 h-12 bg-brand-600 rounded-xl flex items-center justify-center mb-4">
              <ClipboardList size={24} className="text-white" />
            </div>
            <h2 className="text-3xl font-bold text-gray-900">Welcome back</h2>
            <p className="mt-2 text-sm text-gray-600">Sign in to HospitalityOS</p>
          </div>

          <form onSubmit={handleSubmit} className="mt-8 space-y-6">
            {error && (
              <div className="bg-red-50 border border-red-200 text-red-700 px-4 py-3 rounded-lg text-sm">
                {error}
              </div>
            )}

            <div className="space-y-4">
              <div>
                <label htmlFor="subdomain" className="block text-sm font-medium text-gray-700 mb-1.5">Tenant</label>
                <input
                  id="subdomain"
                  type="text"
                  required
                  value={subdomain}
                  onChange={e => setSubdomain(e.target.value)}
                  className="input-field"
                  placeholder="e.g. derricks"
                />
              </div>
              <div>
                <label htmlFor="email" className="block text-sm font-medium text-gray-700 mb-1.5">Email address</label>
                <input
                  id="email"
                  type="email"
                  required
                  value={email}
                  onChange={e => setEmail(e.target.value)}
                  className="input-field"
                  placeholder="you@example.com"
                />
              </div>
              <div>
                <label htmlFor="password" className="block text-sm font-medium text-gray-700 mb-1.5">Password</label>
                <div className="relative">
                  <input
                    id="password"
                    type={showPassword ? 'text' : 'password'}
                    required
                    value={password}
                    onChange={e => setPassword(e.target.value)}
                    className="input-field pr-10"
                    placeholder="Enter your password"
                  />
                  <button
                    type="button"
                    onClick={() => setShowPassword(!showPassword)}
                    className="absolute inset-y-0 right-0 pr-3 flex items-center text-gray-400 hover:text-gray-600"
                  >
                    {showPassword ? <EyeOff size={18} /> : <Eye size={18} />}
                  </button>
                </div>
              </div>
              <div className="text-right">
                <a
                  href={`/forgot-password?subdomain=${encodeURIComponent(subdomain)}`}
                  className="text-sm font-medium text-brand-600 hover:text-brand-500"
                >
                  Forgot password?
                </a>
              </div>
            </div>

            <button type="submit" disabled={loading} className="btn-primary w-full py-3">
              {loading ? 'Signing in...' : 'Sign in'}
            </button>

            <OAuthButtons subdomain={subdomain} />

            <p className="text-center text-sm text-gray-600">
              Don't have an account?{' '}
              <a href="/register" className="font-medium text-brand-600 hover:text-brand-500">Create one</a>
            </p>
            <p className="text-center text-sm text-gray-600">
              Delivering for a business?{' '}
              <a href="/rider" className="font-medium text-brand-600 hover:text-brand-500">Rider sign in or registration</a>
            </p>
          </form>
          </>
          )}
        </div>
      </div>

      <div className="hidden lg:flex lg:flex-1 bg-brand-800 items-center justify-center p-12">
        <div className="max-w-md text-white">
          <h3 className="text-3xl font-bold mb-4">Manage your hospitality business with confidence</h3>
          <p className="text-brand-100 text-lg mb-8">From staff scheduling to kitchen management, HospitalityOS brings everything together in one powerful platform.</p>
          <div className="grid grid-cols-2 gap-4">
            {['Staff Scheduling', 'Order Management', 'Kitchen Display', 'Payroll & Reports'].map(f => (
              <div key={f} className="rounded-lg border border-blue-300/30 bg-brand-950 p-3 text-sm font-semibold text-white">{f}</div>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}

/// Lands here after the user approves access on Google/Apple's own
/// page. Reads `code`/`state` back out of the query string (Apple
/// posts form-encoded — see AppleOAuthProvider's response_mode note;
/// a small server-side static page or a form-parsing route swap is
/// needed for production Apple support, this covers Google's GET
/// redirect and any Apple client configured for query-based responses
/// instead) and completes the login.
export function OAuthCallbackPage({ provider }: { provider: 'google' | 'apple' }) {
  const { oauthLogin, isAuthenticated } = useAuth();
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const [error, setError] = useState('');
  const [mfaChallengeToken, setMfaChallengeToken] = useState<string | null>(null);
  const started = useRef(false);
  const code = searchParams.get('code');
  const state = searchParams.get('state');
  const subdomain = localStorage.getItem('tenant_subdomain') || '';

  useEffect(() => {
    if (started.current)
      return;
    started.current = true;

    if (!code || !state) {
      setError('Missing authorization response from provider.');
      return;
    }

    void oauthLogin(provider, code, state, subdomain)
      .then(challenge => {
        if (challenge) setMfaChallengeToken(challenge.mfaChallengeToken);
        else navigate('/', { replace: true });
      })
      .catch(err => setError(err instanceof Error ? err.message : 'Sign-in failed'));
  }, [code, navigate, oauthLogin, provider, state, subdomain]);

  if (isAuthenticated) return <Navigate to="/" replace />;

  return (
    <div className="min-h-screen flex items-center justify-center bg-gray-50 px-4">
      <div className="w-full max-w-md space-y-8">
        {mfaChallengeToken ? (
          <MfaPrompt challengeToken={mfaChallengeToken} onCancel={() => navigate('/login', { replace: true })} />
        ) : error ? (
          <div className="text-center space-y-4">
            <div className="bg-red-50 border border-red-200 text-red-700 px-4 py-3 rounded-lg text-sm">{error}</div>
            <a href="/login" className="text-brand-600 font-medium">Back to sign in</a>
          </div>
        ) : (
          <p className="text-center text-gray-500">Signing you in...</p>
        )}
      </div>
    </div>
  );
}

export function RegisterPage() {
  const { isAuthenticated } = useAuth();

  if (isAuthenticated) return <Navigate to="/" replace />;

  return (
    <div className="min-h-screen flex items-center justify-center bg-gray-50 px-4">
      <div className="w-full max-w-md space-y-8">
        <div className="text-center">
          <div className="mx-auto w-12 h-12 bg-brand-600 rounded-xl flex items-center justify-center mb-4">
            <ClipboardList size={24} className="text-white" />
          </div>
          <h2 className="text-3xl font-bold text-gray-900">Registration by invitation</h2>
          <p className="mt-2 text-sm text-gray-600">
            Ask your tenant owner to invite you. They will email you a secure link to set your password.
          </p>
        </div>
        <p className="text-center text-sm text-gray-600">
          Already have an account?{' '}
          <a href="/login" className="font-medium text-brand-600 hover:text-brand-500">Sign in</a>
        </p>
      </div>
    </div>
  );
}

export function ForgotPasswordPage() {
  const [searchParams] = useSearchParams();
  const [email, setEmail] = useState('');
  const [subdomain, setSubdomain] = useState(
    () => searchParams.get('subdomain') ?? localStorage.getItem('tenant_subdomain') ?? ''
  );
  const [error, setError] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError('');
    setLoading(true);
    try {
      localStorage.setItem('tenant_subdomain', subdomain);
      await api.post('/auth/forgot-password', { email, subdomain });
      setSubmitted(true);
    } catch (requestError) {
      setError(requestError instanceof Error ? requestError.message : 'Could not request a password reset.');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="min-h-screen flex items-center justify-center bg-gray-50 px-4">
      <div className="w-full max-w-md space-y-6">
        <div className="text-center">
          <div className="mx-auto w-12 h-12 bg-brand-600 rounded-xl flex items-center justify-center mb-4">
            <ClipboardList size={24} className="text-white" />
          </div>
          <h1 className="text-2xl font-bold text-gray-900">Forgot your password?</h1>
          <p className="mt-2 text-sm text-gray-600">Enter your tenant and account email to request a reset link.</p>
        </div>

        {submitted ? (
          <div className="space-y-4 text-center">
            <p role="status" className="text-sm text-gray-700">
              If an account exists for that email, password reset instructions will be sent.
            </p>
            <a href="/login" className="font-medium text-brand-600 hover:text-brand-500">Back to sign in</a>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="space-y-4">
            {error && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</p>}
            <div>
              <label htmlFor="forgot-subdomain" className="mb-1.5 block text-sm font-medium text-gray-700">Tenant</label>
              <input
                id="forgot-subdomain"
                required
                value={subdomain}
                onChange={event => setSubdomain(event.target.value)}
                className="input-field"
                placeholder="e.g. acme"
              />
            </div>
            <div>
              <label htmlFor="forgot-email" className="mb-1.5 block text-sm font-medium text-gray-700">Email address</label>
              <input
                id="forgot-email"
                type="email"
                required
                value={email}
                onChange={event => setEmail(event.target.value)}
                className="input-field"
                placeholder="you@example.com"
              />
            </div>
            <button type="submit" disabled={loading} className="btn-primary w-full py-3">
              {loading ? 'Sending...' : 'Send reset link'}
            </button>
            <p className="text-center text-sm text-gray-600">
              Remembered it? <a href="/login" className="font-medium text-brand-600 hover:text-brand-500">Sign in</a>
            </p>
          </form>
        )}
      </div>
    </div>
  );
}

export function ResetPasswordPage() {
  const [searchParams] = useSearchParams();
  const token = searchParams.get('token') ?? '';
  const subdomain = searchParams.get('subdomain') ?? localStorage.getItem('tenant_subdomain') ?? '';
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [complete, setComplete] = useState(false);
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError('');
    setLoading(true);
    try {
      await api.post('/auth/reset-password', { token, newPassword: password, subdomain });
      setComplete(true);
    } catch (resetError) {
      setError(resetError instanceof Error ? resetError.message : 'The password link is invalid or expired.');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="min-h-screen flex items-center justify-center bg-gray-50 px-4">
      <div className="w-full max-w-md space-y-6">
        <div className="text-center">
          <div className="mx-auto w-12 h-12 bg-brand-600 rounded-xl flex items-center justify-center mb-4">
            <ClipboardList size={24} className="text-white" />
          </div>
          <h1 className="text-2xl font-bold text-gray-900">Set your password</h1>
          <p className="mt-2 text-sm text-gray-600">Choose a password with at least 12 characters.</p>
        </div>

        {complete ? (
          <div className="space-y-4 text-center">
            <p role="status" className="text-sm text-green-700">Your password is set. You can now sign in.</p>
            <a href="/login" className="font-medium text-brand-600 hover:text-brand-500">Go to sign in</a>
          </div>
        ) : !token || !subdomain ? (
          <div className="space-y-4 text-center">
            <p role="alert" className="text-sm text-red-700">
              This password link is incomplete. Ask your tenant owner to send another invitation.
            </p>
            <a href="/login" className="font-medium text-brand-600 hover:text-brand-500">Back to sign in</a>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="space-y-4">
            {error && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</p>}
            <label className="block text-sm font-medium text-gray-700">
              New password
              <input
                type="password"
                required
                minLength={12}
                maxLength={128}
                autoComplete="new-password"
                value={password}
                onChange={event => setPassword(event.target.value)}
                className="input-field mt-1"
              />
            </label>
            <button type="submit" disabled={loading || password.length < 12} className="btn-primary w-full">
              {loading ? 'Saving password...' : 'Set password'}
            </button>
          </form>
        )}
      </div>
    </div>
  );
}
