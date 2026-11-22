import { useState } from 'react';
import { DollarSign, ShoppingCart, Package, Users } from 'lucide-react';
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer } from 'recharts';
import { reportsApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';

function getDefaultDates() {
  const to = new Date();
  const from = new Date();
  from.setDate(from.getDate() - 30);
  return { from: from.toISOString().split('T')[0]!, to: to.toISOString().split('T')[0]! };
}

export function ReportsPage() {
  const [venueId, setVenueId] = useState('');
  const [reportType, setReportType] = useState('sales');
  const [dates, setDates] = useState(getDefaultDates);

  const { data: salesSummary, loading: salesLoading, error: salesError, refresh: refreshSales } = useApi(
    () => reportsApi.salesSummary(venueId, dates.from, dates.to),
    [venueId, dates.from, dates.to]
  );

  const { data: salesByItem, loading: itemsLoading } = useApi(
    () => reportsApi.salesByItem(venueId, dates.from, dates.to),
    [venueId, dates.from, dates.to]
  );

  const { data: laborCost, loading: laborLoading } = useApi(
    () => reportsApi.laborCost(venueId, dates.from, dates.to),
    [venueId, dates.from, dates.to]
  );

  const { data: lowStock, loading: stockLoading } = useApi(
    () => reportsApi.lowStock(venueId),
    [venueId]
  );

  const loading = salesLoading || itemsLoading || laborLoading || stockLoading;
  const error = salesError;

  if (loading) return <LoadingSpinner message="Loading reports..." />;
  if (error) return <ErrorBanner error={error} onRetry={refreshSales} />;

  const tabs = [
    { key: 'sales', label: 'Sales Summary', icon: <DollarSign size={16} /> },
    { key: 'items', label: 'Sales by Item', icon: <ShoppingCart size={16} /> },
    { key: 'labor', label: 'Labor Cost', icon: <Users size={16} /> },
    { key: 'stock', label: 'Low Stock', icon: <Package size={16} /> },
  ];

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      <div className="flex flex-col sm:flex-row items-start sm:items-center gap-4">
        <div className="flex gap-2 flex-wrap">
          {tabs.map(tab => (
            <button key={tab.key} onClick={() => setReportType(tab.key)} className={`flex items-center gap-2 px-4 py-2.5 rounded-lg text-sm font-medium transition-colors ${reportType === tab.key ? 'bg-brand-600 text-white' : 'bg-white text-gray-700 border border-gray-300 hover:bg-gray-50'}`}>
              {tab.icon} {tab.label}
            </button>
          ))}
        </div>
        <div className="flex items-center gap-2 ml-auto">
          <input type="date" value={dates.from} onChange={e => setDates(d => ({ ...d, from: e.target.value }))} className="input-field w-auto text-sm" />
          <span className="text-sm text-gray-500">to</span>
          <input type="date" value={dates.to} onChange={e => setDates(d => ({ ...d, to: e.target.value }))} className="input-field w-auto text-sm" />
        </div>
      </div>

      {/* Stats cards */}
      {salesSummary && (
        <div className="grid grid-cols-1 sm:grid-cols-4 gap-4">
          <div className="stat-card"><p className="text-sm text-gray-500">Total Revenue</p><p className="text-2xl font-bold mt-1">${salesSummary.totalRevenue.toLocaleString()}</p></div>
          <div className="stat-card"><p className="text-sm text-gray-500">Total Orders</p><p className="text-2xl font-bold mt-1">{salesSummary.orderCount.toLocaleString()}</p></div>
          <div className="stat-card"><p className="text-sm text-gray-500">Avg Order Value</p><p className="text-2xl font-bold mt-1">${salesSummary.averageOrderValue.toFixed(2)}</p></div>
          <div className="stat-card"><p className="text-sm text-gray-500">Total Tips</p><p className="text-2xl font-bold mt-1">${salesSummary.totalTips.toLocaleString()}</p></div>
        </div>
      )}

      {/* Sales by Item */}
      {reportType === 'items' && salesByItem && (
        <div className="card overflow-hidden">
          <div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Top Selling Items</h3></div>
          {salesByItem.length === 0 ? (
            <div className="p-8 text-center text-sm text-gray-500">No sales data for this period</div>
          ) : (
            <table className="w-full">
              <thead><tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Item</th>
                <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Units Sold</th>
                <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Revenue</th>
              </tr></thead>
              <tbody className="divide-y divide-gray-100">
                {salesByItem.map((item, i) => (
                  <tr key={i} className="hover:bg-gray-50">
                    <td className="px-6 py-4 font-medium">{item.menuItemName}</td>
                    <td className="px-6 py-4 text-right text-sm">{item.quantitySold}</td>
                    <td className="px-6 py-4 text-right font-medium">${item.totalRevenue.toFixed(2)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      )}

      {/* Sales chart (shown for sales tab) */}
      {reportType === 'sales' && salesByItem && salesByItem.length > 0 && (
        <div className="card p-6">
          <h3 className="text-lg font-semibold mb-4">Revenue by Item</h3>
          <ResponsiveContainer width="100%" height={300}>
            <BarChart data={salesByItem.slice(0, 10)}>
              <CartesianGrid strokeDasharray="3 3" stroke="#f1f5f9" />
              <XAxis dataKey="menuItemName" stroke="#94a3b8" fontSize={11} angle={-20} textAnchor="end" height={60} />
              <YAxis stroke="#94a3b8" fontSize={12} tickFormatter={v => `$${v}`} />
              <Tooltip formatter={(v: number) => [`$${v.toFixed(2)}`, 'Revenue']} />
              <Bar dataKey="totalRevenue" fill="#3b82f6" radius={[6, 6, 0, 0]} />
            </BarChart>
          </ResponsiveContainer>
        </div>
      )}

      {/* Labor Cost */}
      {reportType === 'labor' && laborCost && (
        <div className="card p-6">
          <h3 className="text-lg font-semibold mb-4">Labor Cost Analysis</h3>
          <div className="grid grid-cols-3 gap-6">
            <div><p className="text-sm text-gray-500">Total Labor Cost</p><p className="text-2xl font-bold">${laborCost.totalLaborCost.toLocaleString()}</p></div>
            <div><p className="text-sm text-gray-500">Total Revenue</p><p className="text-2xl font-bold">${laborCost.totalRevenue.toLocaleString()}</p></div>
            <div>
              <p className="text-sm text-gray-500">Labor Cost %</p>
              <p className={`text-2xl font-bold ${laborCost.laborCostPercentage > 30 ? 'text-red-600' : 'text-brand-600'}`}>{laborCost.laborCostPercentage.toFixed(1)}%</p>
              <p className={`text-xs ${laborCost.laborCostPercentage > 30 ? 'text-red-500' : 'text-green-600'}`}>
                {laborCost.laborCostPercentage > 30 ? 'Above 30% target' : 'Below 30% target'}
              </p>
            </div>
          </div>
        </div>
      )}

      {/* Low Stock */}
      {reportType === 'stock' && lowStock && (
        <div className="card overflow-hidden">
          <div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Low Stock Items ({lowStock.count})</h3></div>
          {lowStock.items.length === 0 ? (
            <div className="p-8 text-center text-sm text-gray-500">All items are above reorder threshold</div>
          ) : (
            <table className="w-full">
              <thead><tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Item</th>
                <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Current</th>
                <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Threshold</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Unit</th>
              </tr></thead>
              <tbody className="divide-y divide-gray-100">
                {lowStock.items.map((item, i) => (
                  <tr key={i} className="hover:bg-gray-50">
                    <td className="px-6 py-4 font-medium">{item.name}</td>
                    <td className="px-6 py-4 text-right text-red-600 font-medium">{item.currentQuantity}</td>
                    <td className="px-6 py-4 text-right">{item.reorderThreshold}</td>
                    <td className="px-6 py-4 text-sm">{item.unit}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      )}
    </div>
  );
}
