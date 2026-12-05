import { lazy, Suspense, useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';
import { CustomerPaymentPanel } from '../components/CustomerPaymentPanel';

const DeliveryTrackingMap = lazy(() => import('../components/DeliveryTrackingMap')
  .then(module => ({ default: module.DeliveryTrackingMap })));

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
  customerName: string | null;
  customerPhone: string | null;
  paymentMethod: string | null;
  deliveryStatus?: string | null;
  riderLatitude?: number | null;
  riderLongitude?: number | null;
  riderLocationUpdatedAt?: string | null;
}

interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

const STEP_LABEL: Record<string, string> = {
  Placed: 'Order received', Confirmed: 'Order received', Preparing: 'Preparing', Ready: 'Ready',
  OutForDelivery: 'En route', Completed: 'Delivered',
};
function isFinished(order: OrderSummary) {
  if (order.status === 'Cancelled') return true;
  if (order.fulfillmentType !== 'Delivery') return order.status === 'Completed';
  return order.deliveryStatus === 'Delivered'
    || (!order.deliveryStatus && order.status === 'Completed');
}

function statusLabel(order: OrderSummary) {
  if (order.status === 'Cancelled') return 'Cancelled';
  if (order.fulfillmentType !== 'Delivery') {
    return order.status === 'Completed' ? 'Collected' : STEP_LABEL[order.status] ?? order.status;
  }
  if (order.deliveryStatus === 'Delivered') return 'Delivered';
  if (order.deliveryStatus === 'Failed') return 'Delivery issue';
  if (order.deliveryStatus === 'InTransit' || (!order.deliveryStatus && order.status === 'OutForDelivery')) return 'En route';
  if (order.deliveryStatus === 'Assigned') return 'Driver assigned';
  if (order.status === 'Completed' && order.deliveryStatus) return 'Delivery update pending';
  return STEP_LABEL[order.status] ?? order.status;
}

function Tracker({ order }: { order: OrderSummary }) {
  const { status, fulfillmentType, deliveryStatus } = order;
  if (status === 'Cancelled') return <p className="text-xs text-red-600 mt-2">Cancelled</p>;
  const isDelivery = fulfillmentType === 'Delivery';
  const steps = isDelivery
    ? ['Order received', 'Preparing', 'Ready', 'En route', 'Delivered']
    : ['Order received', 'Preparing', 'Ready', 'Collected'];
  let current = status === 'Preparing' ? 1 : status === 'Ready' ? 2 : 0;
  if (isDelivery) {
    if (deliveryStatus === 'Delivered' || (!deliveryStatus && status === 'Completed')) current = 4;
    else if (deliveryStatus === 'InTransit' || (!deliveryStatus && status === 'OutForDelivery')) current = 3;
    else if (deliveryStatus === 'Assigned' || deliveryStatus === 'Failed') current = 2;
    else if (status === 'Completed') current = 2;
  } else if (status === 'Completed') {
    current = 3;
  }
  return (
    <ol className="flex items-center gap-1 mt-3" aria-label={`Order status: ${statusLabel(order)}`}>
      {steps.map((step, i) => (
        <li key={step} className="flex-1">
          <div className={`h-1.5 rounded-full ${i <= current ? 'bg-brand-600' : 'bg-gray-200'}`} />
          <span className={`block mt-1 text-[10px] leading-tight ${i === current ? 'text-brand-700 font-medium' : 'text-gray-400'}`}>
            {step}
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
  const [orderPage, setOrderPage] = useState<PagedResponse<OrderSummary> | null>(null);
  const [page, setPage] = useState(1);
  const [templates, setTemplates] = useState<RecurringTemplate[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [placingTemplateId, setPlacingTemplateId] = useState<string | null>(null);
  const [actionMessage, setActionMessage] = useState<string | null>(null);
  const [paymentOrderId, setPaymentOrderId] = useState<string | null>(null);

  const load = useCallback(async (silent = false) => {
    if (!silent) setLoading(true);
    try {
      const [orderResult, templateResult] = await Promise.all([
        api.get<PagedResponse<OrderSummary>>(`/orders?page=${page}&pageSize=25`),
        api.get<RecurringTemplate[]>('/orders/templates'),
      ]);
      setOrders(orderResult.items);
      setOrderPage(orderResult);
      setTemplates(templateResult);
    } catch (err) {
      if (!silent) setError(err instanceof Error ? err.message : 'Could not load your orders.');
    } finally {
      setLoading(false);
    }
  }, [page]);

  useEffect(() => {
    void load();
  }, [load]);

  // Live tracking: refresh every 10s, but only while something is still in
  // progress and the tab is visible — no polling for a finished history.
  const hasActive = orders.some((order) => !isFinished(order));
  useEffect(() => {
    if (!hasActive) return;
    const timer = setInterval(() => { if (!document.hidden) load(true); }, 10_000);
    return () => clearInterval(timer);
  }, [hasActive, load]);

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
        <nav className="flex gap-4 text-sm">
          <Link to="/reservations" className="text-brand-600">Reservations</Link>
          <Link to="/" className="text-brand-600">Back to menu</Link>
        </nav>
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
                    <p className="text-xs text-gray-500">
                      {o.paymentMethod ? `Payment: ${o.paymentMethod.replace('_', ' ')}` : 'Payment method not recorded'}
                      {o.customerPhone ? ` · Contact: ${o.customerPhone}` : ''}
                    </p>
                  </div>
                  <span className="text-sm text-gray-600">{statusLabel(o)}</span>
                </div>
                <Tracker order={o} />
                {o.paymentStatus.toLowerCase() === 'unpaid' && o.status !== 'Cancelled' && o.paymentMethod !== 'cash' && (
                  <button
                    type="button"
                    onClick={() => setPaymentOrderId(o.id)}
                    className="mt-3 rounded-lg bg-brand-600 px-3 py-1.5 text-sm font-medium text-white"
                  >
                    Pay now
                  </button>
                )}
                {o.paymentStatus.toLowerCase() === 'unpaid' && o.status !== 'Cancelled' && o.paymentMethod === 'cash' && (
                  <p className="mt-3 text-sm text-gray-600">
                    Pay cash {o.fulfillmentType === 'Delivery' ? 'when your order arrives' : 'when you pick it up'}.
                  </p>
                )}
                {o.status === 'Ready' && !['Assigned', 'InTransit', 'Delivered'].includes(o.deliveryStatus ?? '') && (
                  <p className="text-sm text-green-700 mt-2">
                    {o.fulfillmentType === 'Delivery' ? 'Ready — a driver will pick it up shortly.' : 'Ready for pickup!'}
                  </p>
                )}
                {o.fulfillmentType === 'Delivery' && o.deliveryStatus === 'Assigned' && (
                  <p className="text-sm text-gray-600 mt-2">A driver has been assigned to your delivery.</p>
                )}
                {o.fulfillmentType === 'Delivery' && (o.deliveryStatus === 'InTransit' || (!o.deliveryStatus && o.status === 'OutForDelivery')) && (
                  <>
                    <p role="status" className="text-sm text-green-700 mt-2">Your order is en route.</p>
                    {o.riderLatitude != null && o.riderLongitude != null && (
                      <Suspense fallback={<p className="mt-2 text-xs text-gray-500">Loading live map…</p>}>
                        <DeliveryTrackingMap
                          latitude={o.riderLatitude}
                          longitude={o.riderLongitude}
                          updatedAt={o.riderLocationUpdatedAt ?? null}
                        />
                      </Suspense>
                    )}
                  </>
                )}
                {o.fulfillmentType === 'Delivery' && o.deliveryStatus === 'Failed' && (
                  <p role="alert" className="mt-2 text-sm">The delivery attempt failed. Please contact the restaurant for an update.</p>
                )}
                {o.fulfillmentType === 'Delivery' && o.deliveryStatus === 'Delivered' && (
                  <p className="text-sm text-green-700 mt-2">Delivered.</p>
                )}
              </div>
            ))}
          </div>
        )}
        {orderPage && orderPage.totalPages > 1 && (
          <div className="mt-4 flex items-center justify-between">
            <p className="text-sm text-gray-500">
              {orderPage.totalCount} orders · Page {orderPage.page} of {orderPage.totalPages}
            </p>
            <div className="flex gap-2">
              <button
                type="button"
                className="rounded-lg border px-3 py-1.5 text-sm disabled:opacity-50"
                disabled={page <= 1 || loading}
                onClick={() => setPage(current => current - 1)}
              >
                Previous
              </button>
              <button
                type="button"
                className="rounded-lg border px-3 py-1.5 text-sm disabled:opacity-50"
                disabled={page >= orderPage.totalPages || loading}
                onClick={() => setPage(current => current + 1)}
              >
                Next
              </button>
            </div>
          </div>
        )}
      </section>
      {paymentOrderId && (
        <CustomerPaymentPanel
          orderId={paymentOrderId}
          initialPaymentType={orders.find(order => order.id === paymentOrderId)?.paymentMethod === 'card' ? 'CARD' : 'MOMO'}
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
