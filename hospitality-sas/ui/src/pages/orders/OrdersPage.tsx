import { useState } from 'react';
import { Plus, Search, X, Minus } from 'lucide-react';
import { ordersApi, menuItemsApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const statusBadge: Record<string, string> = {
  Placed: 'bg-gray-100 text-gray-800', Confirmed: 'bg-blue-100 text-blue-800', Preparing: 'bg-yellow-100 text-yellow-800',
  Ready: 'bg-green-100 text-green-800', OutForDelivery: 'bg-indigo-100 text-indigo-800', Completed: 'bg-gray-100 text-gray-700', Cancelled: 'bg-red-100 text-red-700',
};
const typeBadge: Record<string, string> = { DineIn: 'bg-blue-50 text-blue-700', Pickup: 'bg-green-50 text-green-700', Delivery: 'bg-purple-50 text-purple-700' };

const statusTransitions: Record<string, string[]> = {
  Placed: ['Confirmed', 'Cancelled'],
  Confirmed: ['Preparing', 'Cancelled'],
  Preparing: ['Ready', 'Cancelled'],
  Ready: ['Completed', 'OutForDelivery'],
  OutForDelivery: ['Completed', 'Cancelled'],
  Completed: [],
  Cancelled: [],
};

export function OrdersPage() {
  const [venueId, setVenueId] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const { data: orders, loading, error, refresh } = useApi(
    () => venueId ? ordersApi.list(venueId, statusFilter || undefined) : Promise.resolve([]),
    [venueId, statusFilter]
  );
  const { data: menuItems } = useApi(
    () => venueId ? menuItemsApi.list({ venueId }) : Promise.resolve([]),
    [venueId]
  );

  const [search, setSearch] = useState('');
  const [showCreate, setShowCreate] = useState(false);
  const [selectedOrder, setSelectedOrder] = useState<string | null>(null);
  const [orderDetail, setOrderDetail] = useState<Awaited<ReturnType<typeof ordersApi.get>> | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [actionLoading, setActionLoading] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  // Order form state
  const [orderForm, setOrderForm] = useState({ fulfillmentType: 'DineIn', channel: 'InPerson', customerName: '' });
  const [orderLines, setOrderLines] = useState<{ menuItemId: string; quantity: number; notes: string }[]>([{ menuItemId: '', quantity: 1, notes: '' }]);

  const filtered = (orders ?? []).filter(o =>
    o.orderNumber.toString().toLowerCase().includes(search.toLowerCase())
  );

  const activeCount = filtered.filter(o => !['Completed', 'Cancelled'].includes(o.status)).length;
  const totalRevenue = filtered.reduce((s, o) => s + o.total, 0);

  const handlePlaceOrder = async () => {
    if (!venueId) return;
    const validLines = orderLines.filter(l => l.menuItemId && l.quantity > 0);
    if (validLines.length === 0) { setFormError('Add at least one item'); return; }
    setActionLoading(true);
    setFormError(null);
    try {
      await ordersApi.place({
        venueId,
        fulfillmentType: orderForm.fulfillmentType,
        channel: orderForm.channel,
        lines: validLines.map(l => ({ menuItemId: l.menuItemId, quantity: l.quantity, notes: l.notes || undefined })),
        customerName: orderForm.customerName || undefined,
      });
      setShowCreate(false);
      setOrderForm({ fulfillmentType: 'DineIn', channel: 'InPerson', customerName: '' });
      setOrderLines([{ menuItemId: '', quantity: 1, notes: '' }]);
      setSuccessMsg('Order placed successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to place order');
    } finally {
      setActionLoading(false);
    }
  };

  const handleStatusUpdate = async (orderId: string, newStatus: string) => {
    setActionLoading(true);
    try {
      await ordersApi.updateStatus(orderId, newStatus);
      setSuccessMsg(`Order status updated to ${newStatus}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
      if (selectedOrder === orderId) loadOrderDetail(orderId);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update status');
    } finally {
      setActionLoading(false);
    }
  };

  const handleCancelOrder = async (orderId: string) => {
    const reason = prompt('Reason for cancellation:');
    if (!reason) return;
    setActionLoading(true);
    try {
      await ordersApi.cancel(orderId, reason);
      setSuccessMsg('Order cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
      if (selectedOrder === orderId) setSelectedOrder(null);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel order');
    } finally {
      setActionLoading(false);
    }
  };

  const loadOrderDetail = async (id: string) => {
    setSelectedOrder(id);
    setDetailLoading(true);
    try {
      const detail = await ordersApi.get(id);
      setOrderDetail(detail);
    } catch { setOrderDetail(null); }
    finally { setDetailLoading(false); }
  };

  const addLine = () => setOrderLines([...orderLines, { menuItemId: '', quantity: 1, notes: '' }]);
  const removeLine = (idx: number) => setOrderLines(orderLines.filter((_, i) => i !== idx));
  const updateLine = (idx: number, field: string, value: string | number) =>
    setOrderLines(orderLines.map((l, i) => i === idx ? { ...l, [field]: value } : l));

  if (loading) return <LoadingSpinner message="Loading orders..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allMenuItems = menuItems ?? [];

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-2 sm:grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Active Orders</p><p className="text-2xl font-bold mt-1">{activeCount}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Total Revenue</p><p className="text-2xl font-bold mt-1">${totalRevenue.toFixed(2)}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Total Orders</p><p className="text-2xl font-bold mt-1">{filtered.length}</p></div>
      </div>

      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex items-center gap-3 flex-1">
          <div className="relative flex-1 max-w-sm">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search orders..." className="input-field pl-10" />
          </div>
          <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="input-field w-auto">
            <option value="">All Status</option>
            <option>Placed</option><option>Confirmed</option><option>Preparing</option><option>Ready</option><option>OutForDelivery</option><option>Completed</option><option>Cancelled</option>
          </select>
        </div>
        <button onClick={() => setShowCreate(true)} className="btn-primary"><Plus size={18} className="mr-2" /> New Order</button>
      </div>

      {filtered.length === 0 ? (
        <EmptyState title="No orders found" description="Orders will appear here when customers place orders" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Order</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Type</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Total</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Placed</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {filtered.map(o => (
                <tr key={o.id} className="hover:bg-gray-50 cursor-pointer" onClick={() => loadOrderDetail(o.id)}>
                  <td className="px-6 py-4 font-medium text-gray-900">#{o.orderNumber}</td>
                  <td className="px-6 py-4"><span className={`badge ${typeBadge[o.fulfillmentType] ?? 'bg-gray-100 text-gray-700'}`}>{o.fulfillmentType}</span></td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[o.status] ?? 'bg-gray-100 text-gray-700'}`}>{o.status}</span></td>
                  <td className="px-6 py-4 text-right font-medium">${o.total.toFixed(2)}</td>
                  <td className="px-6 py-4 text-right text-sm text-gray-500">{new Date(o.placedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</td>
                  <td className="px-6 py-4">
                    <div className="flex gap-1" onClick={e => e.stopPropagation()}>
                      {(statusTransitions[o.status] ?? []).filter(s => s !== 'Cancelled').map(next => (
                        <button key={next} onClick={() => handleStatusUpdate(o.id, next)} disabled={actionLoading} className="btn-ghost text-xs py-1">{next}</button>
                      ))}
                      {(statusTransitions[o.status] ?? []).includes('Cancelled') && (
                        <button onClick={() => handleCancelOrder(o.id)} disabled={actionLoading} className="btn-ghost text-xs py-1 text-red-600">Cancel</button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* Order Detail Modal */}
      {selectedOrder && orderDetail && (
        <Modal onClose={() => { setSelectedOrder(null); setOrderDetail(null); }} title={`Order #${orderDetail.orderNumber}`}>
          {detailLoading ? <LoadingSpinner message="Loading..." /> : (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-3 text-sm">
                <div><span className="text-gray-500">Status:</span> <span className={`badge ${statusBadge[orderDetail.status] ?? ''}`}>{orderDetail.status}</span></div>
                <div><span className="text-gray-500">Type:</span> <span className={`badge ${typeBadge[orderDetail.fulfillmentType] ?? ''}`}>{orderDetail.fulfillmentType}</span></div>
                <div><span className="text-gray-500">Channel:</span> {orderDetail.channel}</div>
                <div><span className="text-gray-500">Payment:</span> {orderDetail.paymentStatus}</div>
              </div>
              <div>
                <h4 className="text-sm font-semibold mb-2">Items</h4>
                <div className="space-y-1">
                  {orderDetail.lines.map((l, i) => (
                    <div key={i} className="flex justify-between text-sm">
                      <span>{l.quantity}x {l.menuItemNameSnapshot}</span>
                      <span className="font-medium">${l.lineTotal.toFixed(2)}</span>
                    </div>
                  ))}
                </div>
              </div>
              <div className="border-t pt-3 space-y-1 text-sm">
                <div className="flex justify-between"><span className="text-gray-500">Subtotal</span><span>${orderDetail.subtotal.toFixed(2)}</span></div>
                <div className="flex justify-between"><span className="text-gray-500">Tax</span><span>${orderDetail.tax.toFixed(2)}</span></div>
                <div className="flex justify-between"><span className="text-gray-500">Tip</span><span>${orderDetail.tipAmount.toFixed(2)}</span></div>
                <div className="flex justify-between font-semibold text-base"><span>Total</span><span>${orderDetail.total.toFixed(2)}</span></div>
              </div>
            </div>
          )}
        </Modal>
      )}

      {/* New Order Modal */}
      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Order">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-3 gap-3">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Type</label>
                <select value={orderForm.fulfillmentType} onChange={e => setOrderForm({ ...orderForm, fulfillmentType: e.target.value })} className="input-field">
                  <option>DineIn</option><option>Pickup</option><option>Delivery</option>
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Channel</label>
                <select value={orderForm.channel} onChange={e => setOrderForm({ ...orderForm, channel: e.target.value })} className="input-field">
                  <option>InPerson</option><option>Phone</option><option>Online</option><option>ThirdParty</option>
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Customer</label>
                <input value={orderForm.customerName} onChange={e => setOrderForm({ ...orderForm, customerName: e.target.value })} className="input-field" placeholder="Walk-in" />
              </div>
            </div>

            <div>
              <div className="flex justify-between items-center mb-2">
                <label className="text-sm font-medium text-gray-700">Items</label>
                <button onClick={addLine} className="text-xs text-brand-600 hover:text-brand-800 flex items-center gap-1"><Plus size={12} /> Add item</button>
              </div>
              <div className="space-y-2 max-h-48 overflow-y-auto">
                {orderLines.map((line, idx) => (
                  <div key={idx} className="flex items-center gap-2">
                    <select value={line.menuItemId} onChange={e => updateLine(idx, 'menuItemId', e.target.value)} className="input-field flex-1">
                      <option value="">Select item...</option>
                      {allMenuItems.filter(m => m.isAvailable).map(m => <option key={m.id} value={m.id}>{m.name} — ${m.price.toFixed(2)}</option>)}
                    </select>
                    <div className="flex items-center gap-1">
                      <button onClick={() => updateLine(idx, 'quantity', Math.max(1, line.quantity - 1))} className="p-1 text-gray-400 hover:text-gray-600"><Minus size={14} /></button>
                      <input type="number" min="1" value={line.quantity} onChange={e => updateLine(idx, 'quantity', parseInt(e.target.value) || 1)} className="input-field w-14 text-center" />
                      <button onClick={() => updateLine(idx, 'quantity', line.quantity + 1)} className="p-1 text-gray-400 hover:text-gray-600"><Plus size={14} /></button>
                    </div>
                    {orderLines.length > 1 && (
                      <button onClick={() => removeLine(idx)} className="p-1 text-red-400 hover:text-red-600"><X size={14} /></button>
                    )}
                  </div>
                ))}
              </div>
            </div>

            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handlePlaceOrder} disabled={actionLoading} className="btn-primary">{actionLoading ? 'Placing...' : 'Place Order'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
