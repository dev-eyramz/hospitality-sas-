import { showError } from '../../components/shared';
import { useState, useEffect } from 'react';
import { Routes, Route, Link } from 'react-router-dom';
import {
  Building2, Users, Calendar, ClipboardList, CreditCard, LinkIcon, Settings2,
  Plus, TrendingUp, UtensilsCrossed, ChefHat, DollarSign,
  FileText, Layers3,
} from 'lucide-react';
import { api } from '../../lib/api';
import type { ContractEntity, EntityDashboard } from '../../lib/mealBookingTypes';
import { EntityMembersPage } from './EntityMembersPage';
import { EntityOrdersPage } from './EntityOrdersPage';
import { SchedulesPage } from './SchedulesPage';
import { AccessLinksPage } from './AccessLinksPage';
import { KitchenSummaryPage } from './KitchenSummaryPage';
import { EntityFormModal } from './EntityFormModal';
import { ContractMealPlansPage } from './ContractMealPlansPage';
import { EntityContractProposalsPanel } from './EntityContractProposalsPanel';
import { EntityInvoicesPage } from './EntityInvoicesPage';
import { MealTypesPage } from './MealTypesPage';

export default function MealBookingPage() {
  return (
    <Routes>
      <Route index element={<Dashboard />} />
      <Route path="plans" element={<ContractMealPlansPage />} />
      <Route path="meal-types" element={<MealTypesPage />} />
      <Route path="entities/:entityId/invoices" element={<EntityInvoicesPage />} />
      <Route path="entities/:entityId/members" element={<EntityMembersPage />} />
      <Route path="entities/:entityId/orders" element={<EntityOrdersPage />} />
      <Route path="entities/:entityId/links" element={<AccessLinksPage />} />
      <Route path="schedules" element={<SchedulesPage />} />
      <Route path="kitchen" element={<KitchenSummaryPage />} />
    </Routes>
  );
}

function Dashboard() {
  const [entities, setEntities] = useState<ContractEntity[]>([]);
  const [selectedEntity, setSelectedEntity] = useState<ContractEntity | null>(null);
  const [dashboard, setDashboard] = useState<EntityDashboard | null>(null);
  const [loading, setLoading] = useState(true);
  const [showCreateForm, setShowCreateForm] = useState(false);

  useEffect(() => { loadEntities(); }, []);
  useEffect(() => { if (selectedEntity) loadDashboard(selectedEntity.id); }, [selectedEntity]);

  async function loadEntities() {
    try {
      const data = await api.get<ContractEntity[]>('/meal-booking/entities');
      setEntities(data);
      if (data.length > 0 && !selectedEntity) setSelectedEntity(data[0] ?? null);
    } catch (err) { showError(`Could not load entities: ${err instanceof Error ? err.message : 'Please try again.'}`); }
    finally { setLoading(false); }
  }

  async function loadDashboard(entityId: string) {
    try {
      const data = await api.get<EntityDashboard>(`/meal-booking/entities/${entityId}/dashboard`);
      setDashboard(data);
    } catch (err) { showError(`Could not load meal booking dashboard: ${err instanceof Error ? err.message : 'Please try again.'}`); }
  }

  async function refreshSelectedEntity(entityId: string) {
    try {
      const [entity, updatedDashboard] = await Promise.all([
        api.get<ContractEntity>(`/meal-booking/entities/${entityId}`),
        api.get<EntityDashboard>(`/meal-booking/entities/${entityId}/dashboard`),
      ]);
      setEntities(current => current.map(item => item.id === entity.id ? entity : item));
      setSelectedEntity(entity);
      setDashboard(updatedDashboard);
    } catch (err) {
      showError(`Could not refresh the contract: ${err instanceof Error ? err.message : 'Please try again.'}`);
    }
  }

  function handleEntityCreated(entity: ContractEntity) {
    setEntities(prev => [...prev, entity]);
    setSelectedEntity(entity);
    setShowCreateForm(false);
  }

  if (loading) return <div className="p-6">Loading...</div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold flex items-center gap-2">
            <UtensilsCrossed className="w-7 h-7" /> Meal Booking
          </h1>
          <p className="text-gray-500">Manage corporate &amp; family meal contracts, members, and orders</p>
        </div>
        <div className="flex gap-2">
          <Link to="plans" className="border border-gray-300 text-gray-700 px-4 py-2 rounded-lg flex items-center gap-2 hover:bg-gray-50">
            <Layers3 className="w-4 h-4" /> Contract Plans
          </Link>
          <Link to="meal-types" className="border border-gray-300 text-gray-700 px-4 py-2 rounded-lg flex items-center gap-2 hover:bg-gray-50">
            <Settings2 className="w-4 h-4" /> Meal Types
          </Link>
          <Link to="kitchen" className="border border-gray-300 text-gray-700 px-4 py-2 rounded-lg flex items-center gap-2 hover:bg-gray-50">
            <ChefHat className="w-4 h-4" /> Kitchen Report
          </Link>
          <button onClick={() => setShowCreateForm(true)} className="bg-blue-600 text-white px-4 py-2 rounded-lg flex items-center gap-2 hover:bg-blue-700">
            <Plus className="w-4 h-4" /> New Entity
          </button>
        </div>
      </div>

      {/* Entity Tabs */}
      {entities.length > 0 && (
        <div className="workspace-tabs" role="group" aria-label="Meal booking entity">
          {entities.map(e => (
            <button key={e.id} aria-pressed={selectedEntity?.id === e.id} onClick={() => setSelectedEntity(e)} className="workspace-tab">
              <Building2 className="w-4 h-4" /> {e.name}
              <span className={`text-xs px-2 py-0.5 rounded ${
                selectedEntity?.id === e.id
                  ? (e.entityType === 'CORPORATE' ? 'bg-blue-500 text-white' : e.entityType === 'FAMILY' ? 'bg-green-500 text-white' : 'bg-purple-500 text-white')
                  : (e.entityType === 'CORPORATE' ? 'bg-blue-100 text-blue-800' : e.entityType === 'FAMILY' ? 'bg-green-100 text-green-800' : 'bg-purple-100 text-purple-800')
              }`}>{e.entityType}</span>
            </button>
          ))}
        </div>
      )}

      {entities.length === 0 && (
        <div className="bg-white rounded-lg border p-12 text-center">
          <UtensilsCrossed className="w-12 h-12 text-gray-300 mx-auto mb-4" />
          <h3 className="text-lg font-medium text-gray-900 mb-2">No contract entities yet</h3>
          <p className="text-gray-500 mb-4">Create a corporate or family entity to start managing meal bookings.</p>
          <button onClick={() => setShowCreateForm(true)} className="bg-blue-600 text-white px-4 py-2 rounded-lg hover:bg-blue-700">
            Create First Entity
          </button>
        </div>
      )}

      {selectedEntity && dashboard && (
        <>
          {/* Dashboard Stats */}
          <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
            <StatCard icon={<CreditCard />} label="Credit Balance" value={`${selectedEntity.currency} ${dashboard.totalCreditBalance.toFixed(2)}`} color="blue" />
            <StatCard icon={<Users />} label="Active Members" value={`${dashboard.activeMembers} / ${dashboard.totalMembers}`} color="green" />
            <StatCard icon={<ClipboardList />} label="Orders Today" value={dashboard.ordersToday.toString()} color="purple" />
            <StatCard icon={<TrendingUp />} label="Spend This Week" value={`${selectedEntity.currency} ${dashboard.spendThisWeek.toFixed(2)}`} color="orange" />
          </div>

          {/* Entity Info */}
          <div className="bg-white rounded-lg border p-4">
            <h2 className="font-semibold text-lg mb-3">Entity Configuration</h2>
            <div className="grid grid-cols-2 md:grid-cols-4 gap-4 text-sm">
              <div><span className="text-gray-500">Billing:</span> <span className="font-medium">{selectedEntity.billingMode}</span></div>
              {selectedEntity.contractMealPlanName && <div><span className="text-gray-500">Plan:</span> <span className="font-medium">{selectedEntity.contractMealPlanName}</span></div>}
              <div><span className="text-gray-500">Credit Limit:</span> <span className="font-medium">{selectedEntity.currency} {selectedEntity.creditLimit.toFixed(2)}</span></div>
              <div><span className="text-gray-500">Allowance:</span> <span className="font-medium">{selectedEntity.currency} {selectedEntity.allowanceAmount} / {selectedEntity.allowancePeriod || 'N/A'}</span></div>
              <div><span className="text-gray-500">Cut-off:</span> <span className="font-medium">{selectedEntity.cutoffHoursBefore}h before</span></div>
              <div><span className="text-gray-500">Active Days:</span> <span className="font-medium">{selectedEntity.activeDays}</span></div>
              <div><span className="text-gray-500">Co-pay:</span> <span className="font-medium">{selectedEntity.allowExcessCopay ? 'Enabled' : 'Disabled'}</span></div>
              {selectedEntity.adminName && <div><span className="text-gray-500">Admin:</span> <span className="font-medium">{selectedEntity.adminName}</span></div>}
              {selectedEntity.adminEmail && <div><span className="text-gray-500">Email:</span> <span className="font-medium">{selectedEntity.adminEmail}</span></div>}
            </div>
          </div>
          <EntityContractProposalsPanel
            entityId={selectedEntity.id}
            onDecision={() => void refreshSelectedEntity(selectedEntity.id)}
          />

          {/* Quick Actions */}
          <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
            <Link to={`entities/${selectedEntity.id}/members`} className="bg-white rounded-lg border p-4 hover:border-blue-300 transition flex items-center gap-3">
              <Users className="w-8 h-8 text-blue-600" />
              <div><div className="font-semibold">Members</div><div className="text-sm text-gray-500">{dashboard.totalMembers} total</div></div>
            </Link>
            <Link to={`entities/${selectedEntity.id}/orders`} className="bg-white rounded-lg border p-4 hover:border-blue-300 transition flex items-center gap-3">
              <ClipboardList className="w-8 h-8 text-green-600" />
              <div><div className="font-semibold">Orders</div><div className="text-sm text-gray-500">{dashboard.ordersToday} today</div></div>
            </Link>
            <Link to="schedules" className="bg-white rounded-lg border p-4 hover:border-blue-300 transition flex items-center gap-3">
              <Calendar className="w-8 h-8 text-purple-600" />
              <div><div className="font-semibold">Schedules</div><div className="text-sm text-gray-500">Menu planning</div></div>
            </Link>
            <Link to={`entities/${selectedEntity.id}/links`} className="bg-white rounded-lg border p-4 hover:border-blue-300 transition flex items-center gap-3">
              <LinkIcon className="w-8 h-8 text-orange-600" />
              <div><div className="font-semibold">Access Links</div><div className="text-sm text-gray-500">Ordering portal</div></div>
            </Link>
          </div>

          {/* Financial Quick Actions */}
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <Link to={`entities/${selectedEntity.id}/links`} className="bg-white rounded-lg border p-4 hover:border-green-300 transition flex items-center gap-3">
              <DollarSign className="w-8 h-8 text-green-600" />
              <div><div className="font-semibold">Credit & Ledger</div><div className="text-sm text-gray-500">Deposit, view transactions</div></div>
            </Link>
            <Link to="kitchen" className="bg-white rounded-lg border p-4 hover:border-purple-300 transition flex items-center gap-3">
              <ChefHat className="w-8 h-8 text-purple-600" />
              <div><div className="font-semibold">Kitchen Summary</div><div className="text-sm text-gray-500">Production report</div></div>
            </Link>
          </div>
          {selectedEntity.billingMode === 'POSTPAID' && (
            <Link to={`entities/${selectedEntity.id}/invoices`} className="flex items-center gap-3 rounded-lg border bg-white p-4 transition hover:border-blue-300">
              <FileText className="h-8 w-8 text-blue-600" />
              <div><div className="font-semibold">Invoices</div><div className="text-sm text-gray-500">Generate and manually record Postpaid invoices</div></div>
            </Link>
          )}

          {/* Recent Orders */}
          <div className="bg-white rounded-lg border">
            <div className="p-4 border-b flex items-center justify-between">
              <h2 className="font-semibold">Recent Orders</h2>
              <Link to={`entities/${selectedEntity.id}/orders`} className="text-sm text-blue-600 hover:underline">View all</Link>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead className="bg-gray-50 text-left">
                  <tr>
                    <th className="p-3">Member</th>
                    <th className="p-3">Meal</th>
                    <th className="p-3">Type</th>
                    <th className="p-3">Date</th>
                    <th className="p-3">Status</th>
                    <th className="p-3 text-right">Amount</th>
                  </tr>
                </thead>
                <tbody>
                  {dashboard.recentOrders.map(order => (
                    <tr key={order.id} className="border-t hover:bg-gray-50">
                      <td className="p-3">{order.memberName}</td>
                      <td className="p-3">{order.menuItemName}</td>
                      <td className="p-3">{order.mealType}</td>
                      <td className="p-3">{order.mealDate}</td>
                      <td className="p-3">
                        <span className={`px-2 py-0.5 rounded text-xs ${
                          order.status === 'SERVED' ? 'bg-green-100 text-green-800' :
                          order.status === 'CANCELLED' ? 'bg-red-100 text-red-800' :
                          'bg-yellow-100 text-yellow-800'
                        }`}>{order.status}</span>
                      </td>
                      <td className="p-3 text-right">{selectedEntity.currency} {order.totalPrice.toFixed(2)}</td>
                    </tr>
                  ))}
                  {dashboard.recentOrders.length === 0 && (
                    <tr><td colSpan={6} className="p-6 text-center text-gray-500">No recent orders</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      <EntityFormModal open={showCreateForm} onClose={() => setShowCreateForm(false)} onCreated={handleEntityCreated} />
    </div>
  );
}

function StatCard({ icon, label, value, color }: { icon: React.ReactNode; label: string; value: string; color: string }) {
  const colors: Record<string, string> = {
    blue: 'text-blue-600 bg-blue-50',
    green: 'text-green-600 bg-green-50',
    purple: 'text-purple-600 bg-purple-50',
    orange: 'text-orange-600 bg-orange-50',
  };
  return (
    <div className="bg-white rounded-lg border p-4">
      <div className={`flex items-center gap-2 mb-2 w-8 h-8 rounded-lg ${colors[color] || colors.blue}`}>
        <span className="w-5 h-5">{icon}</span>
      </div>
      <div className="text-sm text-gray-500">{label}</div>
      <div className="text-xl font-bold">{value}</div>
    </div>
  );
}
