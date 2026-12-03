import { showError } from '../../components/shared';
import { confirmAction } from '../../components/shared';
import { useState, useEffect } from 'react';
import { useParams, Link } from 'react-router-dom';
import { ArrowLeft, Search, XCircle, CheckCircle } from 'lucide-react';
import { api } from '../../lib/api';
import type { ContractEntity, MealOrder } from '../../lib/mealBookingTypes';

export function EntityOrdersPage() {
  const { entityId } = useParams<{ entityId: string }>();
  const [orders, setOrders] = useState<MealOrder[]>([]);
  const [currencyCode, setCurrencyCode] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [dateFilter, setDateFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [search, setSearch] = useState('');

  useEffect(() => { if (entityId) loadOrders(); }, [entityId, dateFilter, statusFilter]);

  async function loadOrders() {
    setLoading(true);
    try {
      const params: Record<string, string> = {};
      if (dateFilter) params.date = dateFilter;
      if (statusFilter) params.status = statusFilter;
      const [data, entity] = await Promise.all([
        api.get<MealOrder[]>(`/meal-booking/entities/${entityId}/orders`, params),
        api.get<ContractEntity>(`/meal-booking/entities/${entityId}`),
      ]);
      setOrders(data);
      setCurrencyCode(entity.currency);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setLoading(false); }
  }

  async function handleCancel(orderId: string) {
    if (!await confirmAction('Cancel this order?')) return;
    try {
      await api.post(`/meal-booking/entities/${entityId}/orders/${orderId}/cancel`, 'Cancelled by admin');
      loadOrders();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  async function handleStatusUpdate(orderId: string, status: string) {
    try {
      await api.put(`/meal-booking/entities/${entityId}/orders/${orderId}/status`, status);
      loadOrders();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  const filtered = orders.filter(o => {
    const q = search.toLowerCase();
    return !q || o.memberName.toLowerCase().includes(q) || o.menuItemName.toLowerCase().includes(q);
  });

  const statusColors: Record<string, string> = {
    PENDING_PREPARATION: 'bg-yellow-100 text-yellow-800',
    PREPARING: 'bg-blue-100 text-blue-800',
    READY: 'bg-indigo-100 text-indigo-800',
    SERVED: 'bg-green-100 text-green-800',
    CANCELLED: 'bg-red-100 text-red-800',
  };

  const totalValue = filtered.reduce((sum, o) => sum + o.totalPrice, 0);
  const entityCovered = filtered.reduce((sum, o) => sum + o.entityCoveredAmount, 0);
  const memberCopay = filtered.reduce((sum, o) => sum + o.memberCopayAmount, 0);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div className="flex-1">
          <h1 className="text-2xl font-bold">Meal Orders</h1>
          <p className="text-gray-500 text-sm">View and manage orders for this entity</p>
        </div>
      </div>

      {/* Summary Cards */}
      <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
        <div className="bg-white rounded-lg border p-4">
          <div className="text-sm text-gray-500">Total Orders</div>
          <div className="text-xl font-bold">{filtered.length}</div>
        </div>
        <div className="bg-white rounded-lg border p-4">
          <div className="text-sm text-gray-500">Total Value</div>
          <div className="text-xl font-bold">{currencyCode ? `${currencyCode} ` : ''}{totalValue.toFixed(2)}</div>
        </div>
        <div className="bg-white rounded-lg border p-4">
          <div className="text-sm text-gray-500">Entity Covered</div>
          <div className="text-xl font-bold text-green-600">{currencyCode ? `${currencyCode} ` : ''}{entityCovered.toFixed(2)}</div>
        </div>
        <div className="bg-white rounded-lg border p-4">
          <div className="text-sm text-gray-500">Member Co-pay</div>
          <div className="text-xl font-bold text-orange-600">{currencyCode ? `${currencyCode} ` : ''}{memberCopay.toFixed(2)}</div>
        </div>
      </div>

      {/* Filters */}
      <div className="flex flex-wrap gap-3">
        <div className="relative flex-1 min-w-[200px]">
          <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
          <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search by member or item..."
            className="w-full pl-10 pr-4 py-2 border rounded-lg text-sm" />
        </div>
        <input type="date" value={dateFilter} onChange={e => setDateFilter(e.target.value)}
          className="border rounded-lg px-3 py-2 text-sm" />
        <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)}
          className="border rounded-lg px-3 py-2 text-sm">
          <option value="">All Statuses</option>
          <option value="PENDING_PREPARATION">Pending</option>
          <option value="PREPARING">Preparing</option>
          <option value="READY">Ready</option>
          <option value="SERVED">Served</option>
          <option value="CANCELLED">Cancelled</option>
        </select>
        {(dateFilter || statusFilter) && (
          <button onClick={() => { setDateFilter(''); setStatusFilter(''); }} className="text-sm text-gray-500 hover:text-gray-700 flex items-center gap-1">
            <XCircle className="w-4 h-4" /> Clear
          </button>
        )}
      </div>

      {/* Orders Table */}
      <div className="bg-white rounded-lg border overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="bg-gray-50 text-left">
            <tr>
              <th className="p-3">Member</th>
              <th className="p-3">Menu Item</th>
              <th className="p-3">Meal Date</th>
              <th className="p-3">Type</th>
              <th className="p-3">Qty</th>
              <th className="p-3">Status</th>
              <th className="p-3 text-right">Price</th>
              <th className="p-3 text-right">Covered</th>
              <th className="p-3 text-right">Co-pay</th>
              <th className="p-3 text-right">Actions</th>
            </tr>
          </thead>
          <tbody>
            {filtered.map(order => (
              <tr key={order.id} className="border-t hover:bg-gray-50">
                <td className="p-3 font-medium">{order.memberName}</td>
                <td className="p-3">{order.menuItemName}</td>
                <td className="p-3">{order.mealDate}</td>
                <td className="p-3">{order.mealType}</td>
                <td className="p-3">{order.quantity}</td>
                <td className="p-3">
                  <span className={`px-2 py-0.5 rounded-sm text-xs ${statusColors[order.status] || 'bg-gray-100'}`}>
                    {order.status.replace(/_/g, ' ')}
                  </span>
                </td>
                <td className="p-3 text-right">{currencyCode ? `${currencyCode} ` : ''}{order.totalPrice.toFixed(2)}</td>
                <td className="p-3 text-right text-green-600">{currencyCode ? `${currencyCode} ` : ''}{order.entityCoveredAmount.toFixed(2)}</td>
                <td className="p-3 text-right text-orange-600">{currencyCode ? `${currencyCode} ` : ''}{order.memberCopayAmount.toFixed(2)}</td>
                <td className="p-3 text-right">
                  <div className="flex justify-end gap-1">
                    {order.status === 'PENDING_PREPARATION' && (
                      <>
                        <button onClick={() => handleStatusUpdate(order.id, 'SERVED')} className="p-1 text-green-600 hover:bg-green-50 rounded-sm" title="Mark Served">
                          <CheckCircle className="w-4 h-4" />
                        </button>
                        <button onClick={() => handleCancel(order.id)} className="p-1 text-red-600 hover:bg-red-50 rounded-sm" title="Cancel">
                          <XCircle className="w-4 h-4" />
                        </button>
                      </>
                    )}
                    {order.status === 'PREPARING' && (
                      <button onClick={() => handleStatusUpdate(order.id, 'READY')} className="text-xs text-blue-600 hover:underline">Mark Ready</button>
                    )}
                    {order.status === 'READY' && (
                      <button onClick={() => handleStatusUpdate(order.id, 'SERVED')} className="text-xs text-green-600 hover:underline">Mark Served</button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
            {filtered.length === 0 && (
              <tr><td colSpan={10} className="p-6 text-center text-gray-500">{loading ? 'Loading...' : 'No orders found'}</td></tr>
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
}
