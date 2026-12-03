import { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { AlertCircle, ShieldCheck } from 'lucide-react';
import { EntityAdminWorkspace } from './EntityAdminWorkspace';

const API_BASE = '/api/v1';

interface PortalInfo {
  entityName: string;
  adminName: string | null;
  hasEmail: boolean;
  hasPhone: boolean;
}

interface RecentOrder {
  id: string;
  memberName: string;
  menuItemName: string;
  mealType: string;
  mealDate: string;
  status: string;
  totalPrice: number;
  createdAt: string;
}

interface Dashboard {
  entityName: string;
  adminName: string | null;
  currency: string;
  summary: {
    totalCreditBalance: number;
    totalMembers: number;
    activeMembers: number;
    ordersToday: number;
    ordersThisWeek: number;
    spendToday: number;
    spendThisWeek: number;
    recentOrders: RecentOrder[];
  };
}

async function responseJson<T>(response: Response, fallback: string): Promise<T> {
  const body = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(body.message || fallback);
  return body as T;
}

export default function EntityAdminPortalPage() {
  const [searchParams] = useSearchParams();
  const token = searchParams.get('token') || '';
  const tenantLookupKey = searchParams.get('tenant') || window.localStorage.getItem('tenant_subdomain');
  const tenantHeaders = useMemo<Record<string, string>>(
    () => {
      const headers: Record<string, string> = {};
      if (tenantLookupKey) headers['X-Tenant-ID'] = tenantLookupKey;
      return headers;
    },
    [tenantLookupKey],
  );
  const [info, setInfo] = useState<PortalInfo | null>(null);
  const [dashboard, setDashboard] = useState<Dashboard | null>(null);
  const [sessionToken, setSessionToken] = useState('');
  const [step, setStep] = useState<'request' | 'verify' | 'dashboard'>('request');
  const [channel, setChannel] = useState<'email' | 'sms'>('email');
  const [challengeId, setChallengeId] = useState('');
  const [destination, setDestination] = useState('');
  const [code, setCode] = useState('');
  const [loading, setLoading] = useState(true);
  const [working, setWorking] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    let cancelled = false;
    async function validateLink() {
      if (!token) {
        setError('No entity admin link was provided.');
        setLoading(false);
        return;
      }

      try {
        const response = await fetch(
          `${API_BASE}/meal-portal/admin/validate?token=${encodeURIComponent(token)}`,
          { headers: tenantHeaders },
        );
        const result = await responseJson<PortalInfo>(response, 'This dashboard link is invalid or expired.');
        if (cancelled) return;
        setInfo(result);
        setChannel(result.hasEmail ? 'email' : 'sms');
      } catch (reason) {
        if (!cancelled) setError(reason instanceof Error ? reason.message : 'Could not validate this dashboard link.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    }

    void validateLink();
    return () => { cancelled = true; };
  }, [tenantHeaders, token]);

  async function requestCode() {
    setWorking(true);
    setError('');
    try {
      const response = await fetch(`${API_BASE}/meal-portal/admin/request-code`, {
        method: 'POST',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({ token, channel }),
      });
      const result = await responseJson<{ challengeId: string; destination: string }>(
        response,
        'Could not send the verification code.',
      );
      setChallengeId(result.challengeId);
      setDestination(result.destination);
      setCode('');
      setStep('verify');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not send the verification code.');
    } finally {
      setWorking(false);
    }
  }

  async function verifyCode() {
    if (!challengeId || code.length !== 6) return;
    setWorking(true);
    setError('');
    try {
      const response = await fetch(`${API_BASE}/meal-portal/admin/verify-code`, {
        method: 'POST',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({ challengeId, code }),
      });
      const result = await responseJson<{ authenticationToken: string }>(
        response,
        'The verification code could not be confirmed.',
      );
      await loadDashboard(result.authenticationToken);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The verification code could not be confirmed.');
    } finally {
      setWorking(false);
    }
  }

  async function loadDashboard(authenticationToken: string) {
    setSessionToken(authenticationToken);
    const response = await fetch(
      `${API_BASE}/meal-portal/admin/dashboard?token=${encodeURIComponent(token)}`,
      { headers: { ...tenantHeaders, 'X-Entity-Admin-Token': authenticationToken } },
    );
    if (response.status === 401) {
      setStep('request');
      throw new Error('Your verification session expired. Request a new code to continue.');
    }
    const result = await responseJson<Dashboard>(response, 'Could not load the entity dashboard.');
    setDashboard(result);
    setStep('dashboard');
  }

  function startAgain() {
    setError('');
    setSessionToken('');
    setChallengeId('');
    setDestination('');
    setCode('');
    setStep('request');
  }

  const noRegisteredContact = info && !info.hasEmail && !info.hasPhone;

  return (
    <main className="min-h-screen bg-gray-50">
      <header className="bg-blue-700 px-4 py-6 text-white sm:py-8">
        <div className="mx-auto flex max-w-5xl items-center gap-3">
          <ShieldCheck className="h-7 w-7 shrink-0" aria-hidden="true" />
          <div>
            <h1 className="text-xl font-bold sm:text-2xl">Entity admin dashboard</h1>
            <p className="mt-1 text-sm text-blue-100">
              {info?.entityName ?? 'Secure access for your group or institution'}
            </p>
          </div>
        </div>
      </header>

      <div className="mx-auto max-w-5xl space-y-6 px-4 py-6 sm:py-8">
        {loading && <p role="status" className="text-sm text-gray-600">Checking dashboard link…</p>}
        {error && (
          <div role="alert" className="flex items-start gap-2 rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-800">
            <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
            <p>{error}</p>
          </div>
        )}

        {!loading && info && step !== 'dashboard' && (
          <section aria-labelledby="verification-title" className="max-w-xl space-y-5 rounded-lg border bg-white p-5 sm:p-6">
            <div>
              <h2 id="verification-title" className="text-lg font-semibold text-gray-900">
                Verify your identity
              </h2>
              <p className="mt-1 text-sm text-gray-600">
                A code will be sent only to the contact registered for {info.adminName || 'this entity admin'}.
              </p>
            </div>

            {noRegisteredContact ? (
              <p className="rounded-md bg-amber-50 p-3 text-sm text-amber-900">
                This entity has no registered admin email or phone. Ask the tenant to update the admin contact before signing in.
              </p>
            ) : (
              <>
                <fieldset className="space-y-2">
                  <legend className="text-sm font-medium text-gray-800">Send verification code to</legend>
                  {info.hasEmail && (
                    <label className="flex cursor-pointer items-center gap-3 rounded-md border p-3 text-sm">
                      <input
                        type="radio"
                        name="channel"
                        value="email"
                        checked={channel === 'email'}
                        onChange={() => setChannel('email')}
                      />
                      Registered email
                    </label>
                  )}
                  {info.hasPhone && (
                    <label className="flex cursor-pointer items-center gap-3 rounded-md border p-3 text-sm">
                      <input
                        type="radio"
                        name="channel"
                        value="sms"
                        checked={channel === 'sms'}
                        onChange={() => setChannel('sms')}
                      />
                      Registered phone by text message
                    </label>
                  )}
                </fieldset>

                {step === 'verify' && (
                  <label className="block text-sm font-medium text-gray-800">
                    Six-digit code sent to {destination}
                    <input
                      autoComplete="one-time-code"
                      inputMode="numeric"
                      maxLength={6}
                      pattern="[0-9]{6}"
                      value={code}
                      onChange={event => setCode(event.target.value.replace(/\D/g, '').slice(0, 6))}
                      className="mt-1 block w-full rounded-md border px-3 py-2 text-base tracking-widest"
                    />
                  </label>
                )}

                <div className="flex flex-wrap gap-3">
                  {step === 'request' ? (
                    <button
                      type="button"
                      onClick={() => void requestCode()}
                      disabled={working}
                      className="rounded-lg bg-blue-700 px-4 py-2 text-sm font-medium text-white hover:bg-blue-800 disabled:opacity-50"
                    >
                      {working ? 'Sending code…' : 'Send verification code'}
                    </button>
                  ) : (
                    <>
                      <button
                        type="button"
                        onClick={() => void verifyCode()}
                        disabled={working || code.length !== 6}
                        className="rounded-lg bg-blue-700 px-4 py-2 text-sm font-medium text-white hover:bg-blue-800 disabled:opacity-50"
                      >
                        {working ? 'Verifying…' : 'Verify and open dashboard'}
                      </button>
                      <button
                        type="button"
                        onClick={() => void requestCode()}
                        disabled={working}
                        className="rounded-lg border px-4 py-2 text-sm font-medium text-gray-700 hover:bg-gray-50 disabled:opacity-50"
                      >
                        Send a new code
                      </button>
                    </>
                  )}
                </div>
              </>
            )}
          </section>
        )}

        {!loading && dashboard && step === 'dashboard' && (
          <>
            <div className="flex flex-wrap items-end justify-between gap-3">
              <div>
                <h2 className="text-xl font-semibold text-gray-900">{dashboard.entityName}</h2>
                <p className="mt-1 text-sm text-gray-600">
                  {dashboard.adminName ? `Admin: ${dashboard.adminName} · ` : ''}Workspace for this institution only
                </p>
              </div>
              <button
                type="button"
                onClick={startAgain}
                className="rounded-md border bg-white px-3 py-2 text-sm font-medium text-gray-700 hover:bg-gray-50"
              >
                Sign out
              </button>
            </div>

            <section aria-label="Account and meal summary" className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
              {[
                ['Available credit', `${dashboard.currency} ${dashboard.summary.totalCreditBalance.toFixed(2)}`],
                ['Active members', `${dashboard.summary.activeMembers} / ${dashboard.summary.totalMembers}`],
                ['Orders this week', dashboard.summary.ordersThisWeek.toLocaleString()],
                ['Spend this week', `${dashboard.currency} ${dashboard.summary.spendThisWeek.toFixed(2)}`],
              ].map(([label, value]) => (
                <div key={label} className="rounded-lg border bg-white p-4">
                  <p className="text-sm text-gray-600">{label}</p>
                  <p className="mt-1 text-xl font-semibold tabular-nums text-gray-900">{value}</p>
                </div>
              ))}
            </section>

            <section aria-labelledby="recent-orders-title" className="overflow-hidden rounded-lg border bg-white">
              <div className="border-b px-4 py-3">
                <h3 id="recent-orders-title" className="font-semibold text-gray-900">Recent meal orders</h3>
                <p className="mt-1 text-sm text-gray-600">
                  Today: {dashboard.summary.ordersToday} orders · {dashboard.currency} {dashboard.summary.spendToday.toFixed(2)}
                </p>
              </div>
              <div className="overflow-x-auto">
                <table className="w-full text-left text-sm">
                  <thead className="bg-gray-50 text-gray-700">
                    <tr>
                      <th className="px-4 py-3 font-medium">Date</th>
                      <th className="px-4 py-3 font-medium">Member</th>
                      <th className="px-4 py-3 font-medium">Meal</th>
                      <th className="px-4 py-3 font-medium">Status</th>
                      <th className="px-4 py-3 text-right font-medium">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    {dashboard.summary.recentOrders.map(order => (
                      <tr key={order.id} className="border-t">
                        <td className="whitespace-nowrap px-4 py-3">{order.mealDate}</td>
                        <td className="px-4 py-3">{order.memberName || '—'}</td>
                        <td className="px-4 py-3">
                          <span>{order.menuItemName}</span>
                          <span className="ml-1 text-xs text-gray-500">{order.mealType}</span>
                        </td>
                        <td className="px-4 py-3">{order.status}</td>
                        <td className="whitespace-nowrap px-4 py-3 text-right tabular-nums">
                          {dashboard.currency} {order.totalPrice.toFixed(2)}
                        </td>
                      </tr>
                    ))}
                    {dashboard.summary.recentOrders.length === 0 && (
                      <tr><td colSpan={5} className="px-4 py-8 text-center text-gray-600">No meal orders yet.</td></tr>
                    )}
                  </tbody>
                </table>
              </div>
            </section>
            <EntityAdminWorkspace
              token={token}
              sessionToken={sessionToken}
              tenantHeaders={tenantHeaders}
              currency={dashboard.currency}
              onTopUpComplete={() => void loadDashboard(sessionToken)}
            />
          </>
        )}
      </div>
    </main>
  );
}
