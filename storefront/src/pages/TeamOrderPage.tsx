import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface MenuItem { menuItemId: string | null; name: string; price: number; description: string | null }
interface Schedule { id: string; name: string; mealType: string; menuItems: MenuItem[] | null }
interface MealOrder {
  id: string; memberName: string; mealDate: string; mealType: string; menuItemName: string;
  quantity: number; status: string; cutoffTime: string | null;
}
interface OrderRequest {
  id: string; mealDate: string; mealType: string; menuItemName: string;
  quantity: number; totalPrice: number; status: string;
}

const MEAL_TYPES = ['BREAKFAST', 'LUNCH', 'DINNER', 'SNACK'];

function isoDate(d: Date) {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/**
 * Meal ordering for Team accounts (Institution/Group members). Menu comes
 * from the schedules the venue published; the server decides who the
 * order is for (always the logged-in member) and enforces the cut-off.
 */
export function TeamOrderPage() {
  const tomorrow = new Date(Date.now() + 86_400_000);
  const [date, setDate] = useState(isoDate(tomorrow));
  const [mealType, setMealType] = useState('LUNCH');
  const [schedules, setSchedules] = useState<Schedule[]>([]);
  const [orders, setOrders] = useState<MealOrder[]>([]);
  const [requests, setRequests] = useState<OrderRequest[]>([]);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const loadMenu = useCallback(async () => {
    setLoading(true);
    try {
      setSchedules(await api.get<Schedule[]>(`/team/menu?date=${date}&mealType=${mealType}`));
    } catch (err) {
      setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not load the menu.' });
    } finally { setLoading(false); }
  }, [date, mealType]);

  const loadOrders = useCallback(async () => {
    try {
      setOrders(await api.get<MealOrder[]>('/team/meal-orders'));
    } catch (err) {
      setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not load your orders.' });
    }
  }, []);

  const loadRequests = useCallback(async () => {
    try {
      setRequests(await api.get<OrderRequest[]>('/team/order-requests'));
    } catch (err) {
      setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not load your meal requests.' });
    }
  }, []);

  useEffect(() => { loadMenu(); }, [loadMenu]);
  useEffect(() => { loadOrders(); }, [loadOrders]);
  useEffect(() => { loadRequests(); }, [loadRequests]);

  async function order(item: MenuItem) {
    const key = item.menuItemId ?? item.name;
    setBusyKey(key); setMessage(null);
    try {
      await api.post('/team/meal-orders', { mealDate: date, mealType, menuItemName: item.name, menuItemId: item.menuItemId, quantity: 1 });
      setMessage({ ok: true, text: `Request for ${item.name} on ${date} sent to your group administrator for approval.` });
      await loadRequests();
    } catch (err) {
      setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not place the order.' });
    } finally { setBusyKey(null); }
  }

  async function cancel(id: string) {
    setMessage(null);
    try { await api.request(`/team/meal-orders/${id}`, { method: 'DELETE' }); await loadOrders(); }
    catch (err) { setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not cancel.' }); }
  }

  async function cancelRequest(id: string) {
    setMessage(null);
    try {
      await api.request(`/team/order-requests/${id}`, { method: 'DELETE' });
      await loadRequests();
      setMessage({ ok: true, text: 'Meal request cancelled.' });
    } catch (err) {
      setMessage({ ok: false, text: err instanceof Error ? err.message : 'Could not cancel this request.' });
    }
  }

  const items = schedules.flatMap((s) => s.menuItems ?? []);

  return (
    <div className="max-w-2xl mx-auto px-4 sm:px-6 py-6">
      <div className="flex items-center justify-between mb-6">
        <h1 className="text-xl font-semibold">Order meals</h1>
        <Link to="/team" className="text-sm text-brand-600">My team</Link>
      </div>

      <div className="flex flex-wrap gap-3 mb-4">
        <input type="date" value={date} min={isoDate(new Date())} onChange={(e) => setDate(e.target.value)} className="border rounded-lg px-3 py-2" />
        <select value={mealType} onChange={(e) => setMealType(e.target.value)} className="border rounded-lg px-3 py-2">
          {MEAL_TYPES.map((m) => <option key={m} value={m}>{m[0] + m.slice(1).toLowerCase()}</option>)}
        </select>
      </div>

      {message && <p role={message.ok ? 'status' : 'alert'} className={`shop-message mb-4 text-sm ${message.ok ? '' : 'border-red-200 bg-red-50 text-red-700'}`}>{message.text}</p>}

      <section className="mb-8">
        {loading ? <p className="text-sm text-gray-500">Loading…</p>
          : items.length === 0 ? <p className="text-sm text-gray-500">Nothing is scheduled for this day and meal.</p>
          : (
            <div className="space-y-2">
              {items.map((i) => (
                <div key={i.menuItemId ?? i.name} className="border rounded-xl p-4 flex flex-wrap items-center justify-between gap-3">
                  <div>
                    <p className="font-medium">{i.name}</p>
                    {i.description && <p className="text-xs text-gray-500">{i.description}</p>}
                  </div>
                  <button onClick={() => order(i)} disabled={busyKey === (i.menuItemId ?? i.name)}
                    className="text-sm bg-brand-600 text-white rounded-lg px-3 py-1.5 disabled:opacity-50">
                    {busyKey === (i.menuItemId ?? i.name) ? 'Ordering…' : 'Order'}
                  </button>
                </div>
              ))}
            </div>
          )}
      </section>

      <section>
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">My meal orders</h2>
        {orders.length === 0 ? <p className="text-sm text-gray-500">No orders yet.</p> : (
          <div className="space-y-2">
            {orders.map((o) => (
              <div key={o.id} className="border rounded-xl p-3 flex items-center justify-between text-sm">
                <div>
                  <p className="font-medium">{o.menuItemName} × {o.quantity}</p>
                  <p className="text-xs text-gray-500">{o.mealDate} · {o.mealType.toLowerCase()} · {o.status}</p>
                </div>
                {(o.status === 'PENDING' || o.status === 'CONFIRMED') &&
                  <button onClick={() => cancel(o.id)} className="text-gray-500 border rounded-lg px-3 py-1">Cancel</button>}
              </div>
            ))}
          </div>
        )}
      </section>

      <section className="mt-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">My requests</h2>
        {requests.length === 0 ? <p className="text-sm text-gray-500">No meal requests yet.</p> : (
          <div className="space-y-2">
            {requests.map((request) => (
              <div key={request.id} className="flex items-center justify-between gap-3 rounded-xl border p-3 text-sm">
                <div>
                  <p className="font-medium">{request.menuItemName} × {request.quantity}</p>
                  <p className="text-xs text-gray-500">{request.mealDate} · {request.mealType.toLowerCase()} · {request.status.toLowerCase().replace(/_/g, ' ')}</p>
                </div>
                {request.status === 'AWAITING_APPROVAL' && (
                  <button type="button" onClick={() => void cancelRequest(request.id)}
                    className="rounded-lg border px-3 py-1 text-gray-600">Cancel</button>
                )}
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}
