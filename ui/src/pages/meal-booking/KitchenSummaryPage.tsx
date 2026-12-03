import { useState } from 'react';
import { Link } from 'react-router-dom';
import { ArrowLeft, ChefHat, Printer } from 'lucide-react';
import { api } from '../../lib/api';
import type { KitchenSummary } from '../../lib/mealBookingTypes';

export function KitchenSummaryPage() {
  const [date, setDate] = useState<string>(new Date().toISOString().split('T')[0] ?? '');
  const [summary, setSummary] = useState<KitchenSummary | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  async function loadSummary() {
    setLoading(true);
    setError('');
    try {
      const data = await api.get<KitchenSummary>('/meal-booking/kitchen/summary', { date: date });
      setSummary(data);
    } catch (err: any) {
      setError(err.message || 'Failed to load summary');
      setSummary(null);
    } finally { setLoading(false); }
  }

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div className="flex-1">
          <h1 className="text-2xl font-bold flex items-center gap-2"><ChefHat className="w-7 h-7" /> Kitchen Production Report</h1>
          <p className="text-gray-500 text-sm">Aggregate order data for kitchen preparation and budgeting</p>
        </div>
      </div>

      {/* Date Picker */}
      <div className="flex gap-3 items-end">
        <div>
          <label className="block text-sm font-medium mb-1">Delivery Date</label>
          <input type="date" value={date} onChange={e => setDate(e.target.value)}
            className="border rounded-lg px-3 py-2 text-sm" />
        </div>
        <button onClick={loadSummary} disabled={loading} className="bg-blue-600 text-white px-4 py-2 rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
          {loading ? 'Loading...' : 'Load Summary'}
        </button>
        {summary && (
          <button onClick={() => window.print()} className="border border-gray-300 px-4 py-2 rounded-lg text-sm hover:bg-gray-50 flex items-center gap-2">
            <Printer className="w-4 h-4" /> Print
          </button>
        )}
      </div>

      {error && <div role="alert" className="bg-yellow-50 text-yellow-700 p-3 rounded-lg text-sm">{error}</div>}

      {summary && (
        <div className="space-y-6">
          {/* Summary Stats */}
          <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
            <div className="bg-white rounded-lg border p-4">
              <div className="text-sm text-gray-500">Total Orders</div>
              <div className="text-2xl font-bold">{summary.totalOrders}</div>
            </div>
            <div className="bg-white rounded-lg border p-4">
              <div className="text-sm text-gray-500">Total Value</div>
              <div className="text-2xl font-bold">
                {Object.entries(summary.totalValueByCurrency)
                  .sort(([currencyA], [currencyB]) => currencyA.localeCompare(currencyB))
                  .map(([currency, value]) => `${currency} ${value.toFixed(2)}`)
                  .join(' · ')}
              </div>
            </div>
            <div className="bg-white rounded-lg border p-4">
              <div className="text-sm text-gray-500">Meal Types</div>
              <div className="text-2xl font-bold">{Object.keys(summary.mealTypeBreakdown).length}</div>
            </div>
            <div className="bg-white rounded-lg border p-4">
              <div className="text-sm text-gray-500">Menu Items</div>
              <div className="text-2xl font-bold">{summary.orderLines.length}</div>
            </div>
          </div>

          {/* Meal Type Breakdown */}
          <div className="bg-white rounded-lg border p-4">
            <h2 className="font-semibold text-lg mb-3">Meal Type Breakdown</h2>
            <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
              {Object.entries(summary.mealTypeBreakdown).map(([type, count]) => (
                <div key={type} className="bg-gray-50 rounded-lg p-3 text-center">
                  <div className="text-2xl font-bold text-blue-600">{count}</div>
                  <div className="text-sm text-gray-600">{type}</div>
                </div>
              ))}
            </div>
          </div>

          {/* Dietary Breakdown */}
          {Object.keys(summary.dietaryBreakdown).length > 0 && (
            <div className="bg-white rounded-lg border p-4">
              <h2 className="font-semibold text-lg mb-3">Dietary Requirements</h2>
              <div className="flex flex-wrap gap-3">
                {Object.entries(summary.dietaryBreakdown).map(([pref, count]) => (
                  <div key={pref} className="bg-orange-50 border border-orange-200 rounded-lg px-4 py-2 flex items-center gap-2">
                    <span className="text-lg font-bold text-orange-600">{count}</span>
                    <span className="text-sm text-orange-800">{pref.replace(/_/g, ' ')}</span>
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Order Lines */}
          <div className="bg-white rounded-lg border">
            <div className="p-4 border-b">
              <h2 className="font-semibold text-lg">Production List</h2>
              <p className="text-sm text-gray-500">Items to prepare for {summary.deliveryDate}</p>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead className="bg-gray-50 text-left">
                  <tr>
                    <th className="p-3">Menu Item</th>
                    <th className="p-3 text-center">Quantity</th>
                    <th className="p-3">Preference Breakdown</th>
                  </tr>
                </thead>
                <tbody>
                  {summary.orderLines.map((line, i) => (
                    <tr key={i} className="border-t hover:bg-gray-50">
                      <td className="p-3 font-medium">{line.menuItemName}</td>
                      <td className="p-3 text-center">
                        <span className="bg-blue-100 text-blue-800 px-3 py-1 rounded-full font-bold">{line.quantity}</span>
                      </td>
                      <td className="p-3">
                        <div className="flex flex-wrap gap-1">
                          {Object.entries(line.preferenceCounts).map(([pref, count]) => (
                            <span key={pref} className="px-2 py-0.5 bg-gray-100 rounded-sm text-xs">
                              {pref.replace(/_/g, ' ')}: {count}
                            </span>
                          ))}
                          {Object.keys(line.preferenceCounts).length === 0 && (
                            <span className="text-gray-400 text-xs">No special preferences</span>
                          )}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      {!summary && !loading && !error && (
        <div className="bg-white rounded-lg border p-12 text-center">
          <ChefHat className="w-12 h-12 text-gray-300 mx-auto mb-4" />
          <h3 className="text-lg font-medium text-gray-900 mb-2">Select a date to view kitchen summary</h3>
          <p className="text-gray-500">This shows aggregated orders for kitchen preparation planning</p>
        </div>
      )}
    </div>
  );
}
