import { useEffect, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { api } from '../../lib/api';

export function VerifyEmailPage() {
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const [state, setState] = useState<'working' | 'ok' | 'failed'>(token ? 'working' : 'failed');
  const [error, setError] = useState<string | null>(token ? null : 'This link is missing its token.');

  useEffect(() => {
    if (!token) return;
    let cancelled = false;
    api.post('/account/verify-email', { token })
      .then(() => { if (!cancelled) setState('ok'); })
      .catch((err) => { if (!cancelled) { setState('failed'); setError(err instanceof Error ? err.message : 'Could not verify.'); } });
    return () => { cancelled = true; };
  }, [token]);

  return (
    <div className="max-w-sm mx-auto mt-16 p-6 text-center">
      {state === 'working' && <p className="text-gray-500">Confirming your email…</p>}
      {state === 'ok' && (<><p className="mb-4">Your email is confirmed.</p><Link to="/login" className="text-brand-600 font-medium">Log in</Link></>)}
      {state === 'failed' && (<><p className="text-red-600 mb-4">{error}</p><Link to="/login" className="text-brand-600">Back to log in</Link></>)}
    </div>
  );
}
