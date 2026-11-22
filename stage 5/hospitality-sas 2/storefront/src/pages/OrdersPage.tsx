import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface OrderSummary {
  id: string;
  orderNumber: number;
  venueId: string;
  status: string;
  fulfillmentType: string;
  placedAt: string;
  paymentStatus: string;
}

interface RecurringTemplate {
  id: string;
  venueId: string;
  name: string;
  fulfillmentType: string;
  isActive: boolean;
  lastPlacedAt: string | null;
  createdAt: string;
}

/**
 * "My orders" + "My recurring orders" for a logged-in Individual
 * CustomerAccount. Pulls GET /storefront/orders and
 * GET /storefront/orders/templates (StorefrontOrdersController);
 * "Order again" calls POST /storefront/orders/templates/{id}/place,
 * which re-runs the exact same OrderService.PlaceOrderAsync path a
 * fresh checkout uses (see CustomerOrderService.PlaceFromTemplateAsync).
 */
export function OrdersPage() {
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [templates, setTemplates] = useState<RecurringTemplate[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [placingTemplateId, setPlacingTemplateId] = useState<string | null>(null);
  const [actionMessage, setActionMessage] = useState<string | null>(null);

  async function load() {
    setLoading(true);
    try {
      const [orderResult, templateResult] = await Promise.all([
        api.get<OrderSummary[]>('/orders'),
        api.get<RecurringTemplate[]>('/orders/templates'),
      ]);
      setOrders(orderResult);
      setTemplates(templateResult);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load your orders.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    load();
  }, []);

  async function handlePlaceFromTemplate(templateId: string) {
    setPlacingTemplateId(templateId);
    setActionMessage(null);
    try {
      const order = await api.post<{ orderId: string }>(`/orders/templates/${templateId}/place`);
      setActionMessage(`Order placed (#${order.orderId.slice(0, 8)}).`);
      await load();
    } catch (err) {
      setActionMessage(err instanceof Error ? err.message : 'Could not place that order.');
    } finally {
      setPlacingTemplateId(null);
    }
  }

  async function handleDeactivateTemplate(templateId: string) {
    try {
      await api.request(`/orders/templates/${templateId}`, { method: 'DELETE' });
      await load();
    } catch (err) {
      setActionMessage(err instanceof Error ? err.message : 'Could not remove that template.');
    }
  }

  return (
    <div className="max-w-2xl mx-auto px-4 sm:px-6 py-6">
      <div className="flex items-center justify-between mb-6">
        <h1 className="text-xl font-semibold">My orders</h1>
        <Link to="/" className="text-sm text-brand-600">Back to menu</Link>
      </div>

      {error && <p className="text-sm text-red-600 mb-4">{error}</p>}
      {actionMessage && <p className="text-sm text-gray-600 mb-4">{actionMessage}</p>}

      {templates.length > 0 && (
        <section className="mb-8">
          <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Recurring orders</h2>
          <div className="space-y-3">
            {templates.map((t) => (
              <div key={t.id} className="border rounded-xl p-4 flex items-center justify-between gap-3">
                <div>
                  <p className="font-medium">{t.name}</p>
                  <p className="text-xs text-gray-500">
                    {t.fulfillmentType}
                    {t.lastPlacedAt && ` · last ordered ${new Date(t.lastPlacedAt).toLocaleDateString()}`}
                  </p>
                </div>
                <div className="flex gap-2">
                  <button
                    onClick={() => handlePlaceFromTemplate(t.id)}
                    disabled={placingTemplateId === t.id}
                    className="text-sm bg-brand-600 text-white rounded-lg px-3 py-1.5 disabled:opacity-50"
                  >
                    {placingTemplateId === t.id ? 'Placing…' : 'Order again'}
                  </button>
                  <button
                    onClick={() => handleDeactivateTemplate(t.id)}
                    className="text-sm text-gray-500 border rounded-lg px-3 py-1.5"
                  >
                    Remove
                  </button>
                </div>
              </div>
            ))}
          </div>
        </section>
      )}

      <section>
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Order history</h2>
        {loading ? (
          <p className="text-gray-500 text-sm">Loading…</p>
        ) : orders.length === 0 ? (
          <p className="text-gray-500 text-sm">No orders yet.</p>
        ) : (
          <div className="space-y-2">
            {orders.map((o) => (
              <div key={o.id} className="border rounded-xl p-4 flex items-center justify-between">
                <div>
                  <p className="font-medium">Order #{o.orderNumber}</p>
                  <p className="text-xs text-gray-500">
                    {new Date(o.placedAt).toLocaleString()} · {o.fulfillmentType}
                  </p>
                </div>
                <span className="text-sm text-gray-600">{o.status}</span>
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}
