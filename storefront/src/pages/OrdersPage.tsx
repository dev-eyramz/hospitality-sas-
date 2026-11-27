import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';
import { CustomerPaymentPanel } from '../components/CustomerPaymentPanel';

interface OrderSummary {
  id: string;
  orderNumber: number;
  venueId: string;
  status: string;
  fulfillmentType: string;
  placedAt: string;
  readyAt: string | null;
  completedAt: string | null;
  total: number;
  paymentStatus: string;
}

// Happy-path progression shown as a tracker. Cancelled is rendered separately.
const STEPS_PICKUP = ['Placed', 'Confirmed', 'Preparing', 'Ready', 'Completed'];
const STEPS_DELIVERY = ['Placed', 'Confirmed', 'Preparing', 'Ready', 'OutForDelivery', 'Completed'];
const STEP_LABEL: Record<string, string> = {
  Placed: 'Placed', Confirmed: 'Confirmed', Preparing: 'Preparing', Ready: 'Ready',
  OutForDelivery: 'On the way', Completed: 'Done',
};
const FINISHED = ['Completed', 'Cancelled'];

function Tracker({ status, fulfillmentType }: { status: string; fulfillmentType: string }) {
  if (status === 'Cancelled') return <p className="text-xs text-red-600 mt-2">Cancelled</p>;
  const steps = fulfillmentType === 'Delivery' ? STEPS_DELIVERY : STEPS_PICKUP;
  const current = Math.max(0, steps.indexOf(status));
  return (
    <ol className="flex items-center gap-1 mt-3" aria-label={`Order status: ${STEP_LABEL[status] ?? status}`}>
      {steps.map((step, i) => (
        <li key={step} className="flex-1">
          <div className={`h-1.5 rounded-full ${i <= current ? 'bg-brand-600' : 'bg-gray-200'}`} />
          <span className={`block mt-1 text-[10px] leading-tight ${i === current ? 'text-brand-700 font-medium' : 'text-gray-400'}`}>
            {STEP_LABEL[step]}
          </span>
        </li>
      ))}
    </ol>
  );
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
  const [paymentOrderId, setPaymentOrderId] = useState<string | null>(null);

  async function load(silent = false) {
    if (!silent) setLoading(true);
    try {
      const [orderResult, templateResult] = await Promise.all([
        api.get<OrderSummary[]>('/orders'),
        api.get<RecurringTemplate[]>('/orders/templates'),
      ]);
      setOrders(orderResult);
      setTemplates(templateResult);
    } catch (err) {
      if (!silent) setError(err instanceof Error ? err.message : 'Could not load your orders.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    load();
  }, []);

  // Live tracking: refresh every 10s, but only while something is still in
  // progress and the tab is visible — no polling for a finished history.
  const hasActive = orders.some((o) => !FINISHED.includes(o.status));
  useEffect(() => {
    if (!hasActive) return;
    const timer = setInterval(() => { if (!document.hidden) load(true); }, 10_000);
    return () => clearInterval(timer);
  }, [hasActive]);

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

      {error && <p role="alert" className="mb-4 text-sm">{error}</p>}
      {actionMessage && <p className="text-sm text-gray-600 mb-4">{actionMessage}</p>}

      {templates.length > 0 && (
        <section className="mb-8">
          <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Recurring orders</h2>
          <div className="space-y-3">
            {templates.map((t) => (
              <div key={t.id} className="border rounded-xl p-4 flex flex-wrap items-center justify-between gap-3">
                <div>
                  <p className="font-medium">{t.name}</p>
                  <p className="text-xs text-gray-500">
                    {t.fulfillmentType}
                    {t.lastPlacedAt && ` · last ordered ${new Date(t.lastPlacedAt).toLocaleDateString()}`}
                  </p>
                </div>
                <div className="flex flex-wrap gap-2">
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
              <div key={o.id} className="border rounded-xl p-4">
                <div className="flex items-center justify-between">
                  <div>
                    <p className="font-medium">Order #{o.orderNumber}</p>
                    <p className="text-xs text-gray-500">
                      {new Date(o.placedAt).toLocaleString()} · {o.fulfillmentType} · {o.total.toFixed(2)}
                    </p>
                  </div>
                  <span className="text-sm text-gray-600">{STEP_LABEL[o.status] ?? o.status}</span>
                </div>
                <Tracker status={o.status} fulfillmentType={o.fulfillmentType} />
                {o.paymentStatus.toLowerCase() === 'unpaid' && o.status !== 'Cancelled' && (
                  <button
                    type="button"
                    onClick={() => setPaymentOrderId(o.id)}
                    className="mt-3 rounded-lg bg-brand-600 px-3 py-1.5 text-sm font-medium text-white"
                  >
                    Pay now
                  </button>
                )}
                {o.status === 'Ready' && (
                  <p className="text-sm text-green-700 mt-2">
                    {o.fulfillmentType === 'Delivery' ? 'Ready — a driver will pick it up shortly.' : 'Ready for pickup!'}
                  </p>
                )}
              </div>
            ))}
          </div>
        )}
      </section>
      {paymentOrderId && (
        <CustomerPaymentPanel
          orderId={paymentOrderId}
          onClose={() => setPaymentOrderId(null)}
          onPaymentUpdate={payment => {
            setActionMessage(
              ['successful', 'succeeded'].includes(payment.status.toLowerCase())
                ? 'Payment received.'
                : payment.status.toLowerCase() === 'failed'
                  ? 'Payment failed. You can try another method.'
                  : 'Payment initiated; waiting for provider confirmation.',
            );
            void load(true);
          }}
        />
      )}
    </div>
  );
}
