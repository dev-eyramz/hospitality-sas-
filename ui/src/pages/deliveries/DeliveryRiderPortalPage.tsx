import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { Bell, CheckCircle, Clock, LogOut, MapPin, Truck } from 'lucide-react';
import {
  deliveryRidersApi,
  type DeliveryRiderDashboardDto,
  type DeliveryRiderTenantDto,
} from '../../lib/services';
import { api } from '../../lib/api';
import { EmptyState, ErrorBanner, LoadingSpinner } from '../../components/shared';
import { DeliveryTrackingMap } from '../../components/DeliveryTrackingMap';

type RegistrationForm = {
  firstName: string;
  lastName: string;
  email: string;
  phone: string;
  password: string;
  tenantIds: string[];
};

const initialForm: RegistrationForm = {
  firstName: '',
  lastName: '',
  email: '',
  phone: '',
  password: '',
  tenantIds: [],
};

export function DeliveryRiderPortalPage() {
  const [token, setToken] = useState(() => localStorage.getItem('rider_token'));
  const [mode, setMode] = useState<'login' | 'register'>('login');
  const [form, setForm] = useState(initialForm);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [tenants, setTenants] = useState<DeliveryRiderTenantDto[]>([]);
  const [tenantError, setTenantError] = useState<string | null>(null);
  const [dashboard, setDashboard] = useState<DeliveryRiderDashboardDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [actionId, setActionId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const hasApprovedTenant = dashboard?.tenantLinks.some(link => link.status === 'Approved') ?? false;
  const activeTrackingKey = dashboard?.deliveries
    .filter(delivery => delivery.status === 'InTransit')
    .map(delivery => `${delivery.tenantId}:${delivery.id}`)
    .join('|') ?? '';
  const locationErrorShown = useRef(false);

  const loadDashboard = useCallback(async () => {
    if (!localStorage.getItem('rider_token')) return;
    setLoading(true);
    setError(null);
    try {
      setDashboard(await deliveryRidersApi.dashboard());
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load rider dashboard.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void deliveryRidersApi.tenants()
      .then(setTenants)
      .catch(err => setTenantError(err instanceof Error ? err.message : 'Could not load available tenants.'));
  }, []);

  useEffect(() => {
    if (token) void loadDashboard();
  }, [token, loadDashboard]);

  useEffect(() => {
    if (!token) return;
    const timer = window.setInterval(() => void loadDashboard(), 15000);
    return () => window.clearInterval(timer);
  }, [token, loadDashboard]);

  useEffect(() => {
    if (!token || !activeTrackingKey) return;
    if (!navigator.geolocation) {
      setError('This browser does not support GPS location sharing.');
      return;
    }

    const activeDeliveries = dashboard?.deliveries.filter(delivery => delivery.status === 'InTransit') ?? [];
    const watches: number[] = [];
    const timers: number[] = [];
    let active = true;

    activeDeliveries.forEach(delivery => {
      let latestPosition: { latitude: number; longitude: number } | null = null;
      let lastSentAt = 0;
      const reportLocation = async () => {
        if (!active || !latestPosition || document.hidden || Date.now() - lastSentAt < 15_000) return;
        lastSentAt = Date.now();
        try {
          await deliveryRidersApi.updateLocation(
            delivery.id,
            delivery.tenantId,
            latestPosition.latitude,
            latestPosition.longitude,
          );
        } catch (err) {
          setError(err instanceof Error ? err.message : 'Could not share the rider location.');
        }
      };

      const watchId = navigator.geolocation.watchPosition(
        position => {
          latestPosition = {
            latitude: position.coords.latitude,
            longitude: position.coords.longitude,
          };
          locationErrorShown.current = false;
          setError(current => current?.startsWith('Live location is unavailable:') ? null : current);
          void reportLocation();
        },
        positionError => {
          latestPosition = null;
          if (locationErrorShown.current) return;
          locationErrorShown.current = true;
          setError(`Live location is unavailable: ${positionError.message}. Allow location access to share your position.`);
        },
        { enableHighAccuracy: true, maximumAge: 5_000, timeout: 10_000 },
      );
      watches.push(watchId);
      timers.push(window.setInterval(() => void reportLocation(), 15_000));
    });

    return () => {
      active = false;
      watches.forEach(watchId => navigator.geolocation.clearWatch(watchId));
      timers.forEach(timer => window.clearInterval(timer));
    };
  }, [token, activeTrackingKey]);

  const saveToken = (accessToken: string) => {
    api.setRiderToken(accessToken);
    setToken(accessToken);
  };

  const handleLoginOrRegister = async (event: FormEvent) => {
    event.preventDefault();
    setError(null);
    setSuccess(null);
    setActionId('auth');
    try {
      const result = mode === 'login'
        ? await deliveryRidersApi.login(email, password)
        : await deliveryRidersApi.register(form);
      saveToken(result.token);
      if (mode === 'register') setSuccess('Registration submitted. Tenant approvals will appear in your dashboard.');
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not complete the request.');
    } finally {
      setActionId(null);
    }
  };

  const handleLogout = () => {
    api.setRiderToken(null);
    setToken(null);
    setDashboard(null);
    setMode('login');
    setPassword('');
  };

  const handleClaim = async (deliveryId: string, tenantId: string) => {
    setActionId(deliveryId);
    setError(null);
    try {
      await deliveryRidersApi.claim(deliveryId, tenantId);
      setSuccess('Delivery claimed.');
      await loadDashboard();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not claim this delivery.');
    } finally {
      setActionId(null);
    }
  };

  const handleStatus = async (deliveryId: string, tenantId: string, status: string) => {
    setActionId(deliveryId);
    setError(null);
    try {
      await deliveryRidersApi.updateStatus(deliveryId, tenantId, status);
      setSuccess(`Delivery updated to ${status}.`);
      await loadDashboard();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not update delivery status.');
    } finally {
      setActionId(null);
    }
  };

  const handleReadNotification = async (notificationId: string) => {
    try {
      await deliveryRidersApi.markNotificationRead(notificationId);
      await loadDashboard();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not update notification.');
    }
  };

  return (
    <main className="min-h-dvh bg-gray-50 px-4 py-8 sm:px-6">
      <div className="mx-auto max-w-5xl space-y-6">
        <header className="flex items-center justify-between gap-4">
          <div className="flex items-center gap-3">
            <div className="rounded-xl bg-brand-100 p-3 text-brand-700"><Truck size={24} /></div>
            <div>
              <h1 className="text-2xl font-bold text-gray-900">Delivery Partner Portal</h1>
              <p className="text-sm text-gray-600">Connect with hospitality businesses and manage your delivery trips.</p>
            </div>
          </div>
          {token && <button onClick={handleLogout} className="btn-secondary flex items-center gap-2"><LogOut size={16} /> Sign out</button>}
        </header>

        {error && <ErrorBanner error={error} onRetry={token ? () => void loadDashboard() : undefined} />}
        {success && <div role="status" className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-800">{success}</div>}

        {!token ? (
          <section className="card mx-auto max-w-2xl p-6">
            <div className="mb-5 flex gap-2 border-b border-gray-100 pb-3">
              <button onClick={() => setMode('login')} className={`rounded-lg px-4 py-2 text-sm font-medium ${mode === 'login' ? 'bg-brand-50 text-brand-700' : 'text-gray-500'}`}>Sign in</button>
              <button onClick={() => setMode('register')} className={`rounded-lg px-4 py-2 text-sm font-medium ${mode === 'register' ? 'bg-brand-50 text-brand-700' : 'text-gray-500'}`}>Register</button>
            </div>
            <form onSubmit={handleLoginOrRegister} className="space-y-4">
              {mode === 'register' && (
                <>
                  <div className="grid gap-4 sm:grid-cols-2">
                    <div><label className="mb-1 block text-sm font-medium">First name</label><input required value={form.firstName} onChange={e => setForm({ ...form, firstName: e.target.value })} className="input-field" autoComplete="given-name" /></div>
                    <div><label className="mb-1 block text-sm font-medium">Last name</label><input required value={form.lastName} onChange={e => setForm({ ...form, lastName: e.target.value })} className="input-field" autoComplete="family-name" /></div>
                  </div>
                  <div><label className="mb-1 block text-sm font-medium">Phone number</label><input required type="tel" value={form.phone} onChange={e => setForm({ ...form, phone: e.target.value })} className="input-field" autoComplete="tel" /></div>
                </>
              )}
              <div><label className="mb-1 block text-sm font-medium">Email</label><input required type="email" value={mode === 'login' ? email : form.email} onChange={e => mode === 'login' ? setEmail(e.target.value) : setForm({ ...form, email: e.target.value })} className="input-field" autoComplete="email" /></div>
              <div><label className="mb-1 block text-sm font-medium">Password</label><input required minLength={mode === 'register' ? 10 : undefined} type="password" value={mode === 'login' ? password : form.password} onChange={e => mode === 'login' ? setPassword(e.target.value) : setForm({ ...form, password: e.target.value })} className="input-field" autoComplete={mode === 'login' ? 'current-password' : 'new-password'} />{mode === 'register' && <p className="mt-1 text-xs text-gray-500">Use at least 10 characters.</p>}</div>
              {mode === 'register' && (
                <fieldset className="space-y-2">
                  <legend className="mb-2 text-sm font-medium">Choose tenants to apply to</legend>
                  {tenantError ? <p role="alert" className="text-sm text-red-700">{tenantError}</p>
                    : tenants.length === 0 ? <p className="text-sm text-gray-500">No active tenants are currently available.</p>
                    : <div className="max-h-64 space-y-2 overflow-y-auto rounded-lg border border-gray-200 p-3">
                      {tenants.map(tenant => {
                        const checked = form.tenantIds.includes(tenant.id);
                        return (
                          <label key={tenant.id} className="flex cursor-pointer items-start gap-3 rounded-lg p-2 hover:bg-gray-50">
                            <input type="checkbox" checked={checked} onChange={() => setForm({
                              ...form,
                              tenantIds: checked
                                ? form.tenantIds.filter(id => id !== tenant.id)
                                : [...form.tenantIds, tenant.id],
                            })} className="mt-1" />
                            <span><span className="block font-medium text-gray-900">{tenant.name}</span><span className="text-xs text-gray-500">{tenant.venues.length ? tenant.venues.join(', ') : 'No active venues listed'}</span></span>
                          </label>
                        );
                      })}
                    </div>}
                  <p className="text-xs text-gray-500">Each selected tenant reviews its own application. You can apply to multiple tenants.</p>
                </fieldset>
              )}
              <button type="submit" disabled={actionId === 'auth' || (mode === 'register' && form.tenantIds.length === 0)} className="btn-primary w-full">
                {actionId === 'auth' ? 'Please wait...' : mode === 'login' ? 'Sign in' : 'Submit application'}
              </button>
            </form>
          </section>
        ) : loading && !dashboard ? <LoadingSpinner message="Loading rider dashboard..." /> : dashboard ? (
          <>
            {hasApprovedTenant && <section className="grid grid-cols-2 gap-3 sm:grid-cols-4">
              <Metric title="Trips" value={dashboard.trips} />
              <Metric title="Orders loading" value={dashboard.ordersLoading} />
              <Metric title="Orders fulfilled" value={dashboard.ordersFulfilled} />
              <Metric title="Orders pending" value={dashboard.ordersPending} />
            </section>}

            <section className="card p-5">
              <h2 className="mb-4 text-lg font-semibold">Tenant applications</h2>
              {dashboard.tenantLinks.length === 0 ? <EmptyState title="No tenant applications" description="Sign out and register for one or more active tenants." />
                : <div className="divide-y divide-gray-100">
                  {dashboard.tenantLinks.map(link => (
                    <div key={link.id} className="flex items-center justify-between gap-3 py-3">
                      <div><p className="font-medium">{link.tenantName}</p><p className="text-xs text-gray-500">Requested {new Date(link.requestedAt).toLocaleDateString()}</p></div>
                      <span className={`rounded-full px-3 py-1 text-xs font-medium ${link.status === 'Approved' ? 'bg-green-100 text-green-800' : link.status === 'Rejected' ? 'bg-red-100 text-red-800' : 'bg-amber-100 text-amber-800'}`}>{link.status}</span>
                    </div>
                  ))}
                </div>}
            </section>

            {hasApprovedTenant ? <section className="card p-5">
              <div className="mb-4 flex items-center justify-between"><h2 className="text-lg font-semibold">Deliveries</h2><button onClick={() => void loadDashboard()} className="btn-secondary text-sm">Refresh</button></div>
              <p className="mb-4 text-sm text-gray-600">While a delivery is in transit, this page shares your latest GPS position every 15 seconds. Sharing stops when the delivery ends.</p>
              {dashboard.deliveries.length === 0 ? <EmptyState title="No deliveries yet" description="Available orders appear here after a tenant approves your application." />
                : <div className="space-y-3">
                  {dashboard.deliveries.map(delivery => (
                    <article key={`${delivery.tenantId}-${delivery.id}`} className="rounded-xl border border-gray-200 p-4">
                      <div className="flex flex-wrap items-start justify-between gap-3">
                        <div>
                          <p className="font-semibold">Order #{delivery.orderNumber}</p>
                          <p className="text-sm text-gray-600">{delivery.tenantName}</p>
                          {delivery.deliveryAddress && <p className="mt-1 flex items-center gap-1 text-sm text-gray-500"><MapPin size={14} />{delivery.deliveryAddress}</p>}
                          <p className="mt-1 text-xs text-gray-400">{new Date(delivery.createdAt).toLocaleString()}</p>
                        </div>
                        <span className="rounded-full bg-gray-100 px-3 py-1 text-xs font-medium">{delivery.status}</span>
                      </div>
                      <div className="mt-3 flex flex-wrap gap-2">
                        {delivery.status === 'Pending' && <button disabled={actionId === delivery.id} onClick={() => void handleClaim(delivery.id, delivery.tenantId)} className="btn-primary text-sm">{actionId === delivery.id ? 'Claiming...' : 'Claim delivery'}</button>}
                        {delivery.status === 'Assigned' && <button disabled={actionId === delivery.id} onClick={() => void handleStatus(delivery.id, delivery.tenantId, 'InTransit')} className="btn-secondary text-sm">Picked up / In transit</button>}
                        {delivery.status === 'InTransit' && <>
                          <button disabled={actionId === delivery.id} onClick={() => void handleStatus(delivery.id, delivery.tenantId, 'Delivered')} className="btn-primary flex items-center gap-1 text-sm"><CheckCircle size={14} /> Mark delivered</button>
                          <button disabled={actionId === delivery.id} onClick={() => void handleStatus(delivery.id, delivery.tenantId, 'Failed')} className="btn-secondary text-sm">Report failed</button>
                        </>}
                      </div>
                      {delivery.status === 'InTransit' && (
                        <div className="mt-3">
                          {(delivery.riderLatitude != null && delivery.riderLongitude != null)
                            || (delivery.deliveryLatitude != null && delivery.deliveryLongitude != null) ? (
                            <DeliveryTrackingMap
                              riderPosition={delivery.riderLatitude != null && delivery.riderLongitude != null
                                ? { latitude: delivery.riderLatitude, longitude: delivery.riderLongitude }
                                : null}
                              destination={delivery.deliveryLatitude != null && delivery.deliveryLongitude != null
                                ? { latitude: delivery.deliveryLatitude, longitude: delivery.deliveryLongitude }
                                : null}
                              updatedAt={delivery.riderLocationUpdatedAt}
                              showDirections
                            />
                          ) : (
                            <p role="status" className="text-xs text-gray-500">
                              GPS sharing starts after you allow location access. A destination pin is not set for this delivery.
                            </p>
                          )}
                        </div>
                      )}
                    </article>
                  ))}
                </div>}
            </section> : <section className="card p-5"><h2 className="text-lg font-semibold">Waiting for tenant approval</h2><p className="mt-2 text-sm text-gray-600">Your delivery dashboard and available orders will appear after at least one tenant approves your application.</p></section>}

            <section className="card p-5">
              <h2 className="mb-4 flex items-center gap-2 text-lg font-semibold"><Bell size={18} /> Notifications</h2>
              {dashboard.notifications.length === 0 ? <p className="text-sm text-gray-500">No notifications yet.</p>
                : <div className="divide-y divide-gray-100">
                  {dashboard.notifications.map(notification => (
                    <div key={notification.id} className="flex items-start justify-between gap-3 py-3">
                      <div><p className="font-medium">{notification.title}</p><p className="text-sm text-gray-600">{notification.body}</p><p className="mt-1 text-xs text-gray-400">{new Date(notification.createdAt).toLocaleString()}</p></div>
                      {!notification.isRead && <button onClick={() => void handleReadNotification(notification.id)} className="text-xs font-medium text-brand-700">Mark read</button>}
                    </div>
                  ))}
                </div>}
            </section>
          </>
        ) : null}
      </div>
    </main>
  );
}

function Metric({ title, value }: { title: string; value: number }) {
  const icon = title === 'Trips' ? <Truck size={16} /> : title === 'Orders fulfilled' ? <CheckCircle size={16} /> : <Clock size={16} />;
  return <div className="card p-4"><div className="flex items-center gap-2 text-sm text-gray-500">{icon}{title}</div><p className="mt-2 text-2xl font-bold text-gray-900">{value}</p></div>;
}
