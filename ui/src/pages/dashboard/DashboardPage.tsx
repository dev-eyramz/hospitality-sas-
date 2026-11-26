import { useState } from 'react';
import { DollarSign, ShoppingCart, ChefHat, TrendingUp, TrendingDown, AlertTriangle } from 'lucide-react';
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer, PieChart, Pie, Cell } from 'recharts';
import { Link, useNavigate } from 'react-router-dom';
import { reportsApi, ordersApi, kitchenApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';
import { useAuth } from '../../hooks/useAuth';
import { useEntitlements } from '../../hooks/useEntitlements';

const jobWorkspaces: Record<string, { title: string; to: string; description: string; moduleKey: string }[]> = {
  GeneralStaff: [
    { title: 'Open orders', to: '/orders', description: 'Take and progress customer orders.', moduleKey: 'pos_orders' },
    { title: 'Time clock', to: '/time-clock', description: 'Clock in, manage breaks, and review your time.', moduleKey: 'time_scheduling_attendance' },
  ],
  FrontDesk: [
    { title: 'Hotel front desk', to: '/hotel', description: 'Manage arrivals, deposits, check-ins, and guest folios.', moduleKey: 'hotel_pms' },
    { title: 'Room readiness', to: '/hotel', description: 'Review room availability and guest arrivals.', moduleKey: 'hotel_pms' },
  ],
  Housekeeping: [
    { title: 'Housekeeping queue', to: '/hotel', description: 'Work room-cleaning tasks and update room status.', moduleKey: 'hotel_pms' },
  ],
  Finance: [
    { title: 'Finance operations', to: '/finance', description: 'Post journals, settle invoices, and reconcile bank activity.', moduleKey: 'finance_accounting' },
    { title: 'Hotel folios', to: '/hotel', description: 'Review folio balances, settlements, and night audits.', moduleKey: 'hotel_pms' },
  ],
  PayrollHr: [
    { title: 'Payroll operations', to: '/payroll', description: 'Process payroll, payslips, filings, and payment journals.', moduleKey: 'payroll_compliance' },
    { title: 'Staff records', to: '/staff', description: 'Maintain employee and compensation records.', moduleKey: 'staff_hr_access' },
  ],
  RestaurantOperations: [
    { title: 'Orders', to: '/orders', description: 'Manage open service orders.', moduleKey: 'pos_orders' },
    { title: 'Dining floor', to: '/tables', description: 'Manage tables, reservations, and waitlist activity.', moduleKey: 'tables_reservations' },
  ],
  KitchenManager: [
    { title: 'Kitchen display', to: '/kitchen', description: 'Manage kitchen tickets and station setup.', moduleKey: 'kitchen_kds' },
  ],
  KitchenStaff: [
    { title: 'Kitchen ticket queue', to: '/kitchen', description: 'Start, complete, and bump kitchen tickets.', moduleKey: 'kitchen_kds' },
  ],
  InventoryPurchasing: [
    { title: 'Inventory', to: '/inventory', description: 'Manage stock levels, counts, and adjustments.', moduleKey: 'inventory_stock' },
    { title: 'Purchasing', to: '/suppliers', description: 'Manage suppliers and purchasing workflows.', moduleKey: 'procurement_suppliers' },
  ],
  Server: [
    { title: 'Service orders', to: '/orders', description: 'Take orders and progress service.', moduleKey: 'pos_orders' },
    { title: 'Dining floor', to: '/tables', description: 'Review table assignments and service sections.', moduleKey: 'tables_reservations' },
  ],
  Host: [
    { title: 'Reservations', to: '/reservations', description: 'Confirm and seat upcoming reservations.', moduleKey: 'tables_reservations' },
    { title: 'Waitlist', to: '/waitlist', description: 'Manage guest wait times and seating.', moduleKey: 'tables_reservations' },
  ],
  Bartender: [
    { title: 'Bar orders', to: '/orders', description: 'Prepare and progress bar orders.', moduleKey: 'pos_orders' },
  ],
  Cashier: [
    { title: 'Payments', to: '/payments', description: 'Take and reconcile customer payments.', moduleKey: 'pos_orders' },
  ],
};

function getDateRange(daysBack: number) {
  const to = new Date();
  const from = new Date();
  from.setDate(from.getDate() - daysBack);
  return { from: from.toISOString().split('T')[0]!, to: to.toISOString().split('T')[0]! };
}

export function DashboardPage() {
  const { user } = useAuth();
  const { loading: entitlementsLoading, hasModule } = useEntitlements();
  const isJobRoleUser = user?.role === 'Staff' && user.jobRoles.length > 0;
  const [venueId, setVenueId] = useState('');
  const navigate = useNavigate();
  const dates = getDateRange(7);
  const showModuleLink = (moduleKey: string) => !entitlementsLoading && hasModule(moduleKey);

  const { data: salesSummary, loading: salesLoading, error: salesError, refresh } = useApi(
    () => reportsApi.salesSummary(venueId, dates.from, dates.to),
    [venueId],
    !!venueId && !isJobRoleUser
  );

  const { data: salesByItem, loading: itemsLoading } = useApi(
    () => reportsApi.salesByItem(venueId, dates.from, dates.to),
    [venueId],
    !!venueId && !isJobRoleUser
  );

  const { data: recentOrders, loading: ordersLoading } = useApi(
    () => ordersApi.list(venueId),
    [venueId],
    !!venueId && !isJobRoleUser
  );

  const { data: lowStock, loading: stockLoading } = useApi(
    () => reportsApi.lowStock(venueId),
    [venueId],
    !!venueId && !isJobRoleUser
  );

  const { data: tickets, loading: ticketsLoading } = useApi(
    () => kitchenApi.listTickets({ venueId: venueId || undefined, activeOnly: true }),
    [venueId],
    !!venueId && !isJobRoleUser
  );

  if (isJobRoleUser) {
    const workspaceLinks = [...new Map(
      user.jobRoles.flatMap(role => jobWorkspaces[role] ?? []).map(item => [item.to + item.title, item]),
    ).values()].filter(item => showModuleLink(item.moduleKey));
    return (
      <div className="space-y-6">
        <div>
          <h2 className="text-xl font-semibold text-gray-900">Your work</h2>
          <p className="mt-1 text-sm text-gray-600">Daily queues and actions for your assigned responsibilities.</p>
        </div>
        {workspaceLinks.length === 0 ? (
          <div className="card p-6 text-sm text-gray-600">No operational workspace is available for the assigned roles.</div>
        ) : (
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
            {workspaceLinks.map(item => (
              <Link key={`${item.to}-${item.title}`} to={item.to} className="card p-5 transition-shadow hover:shadow-md">
                <h3 className="font-semibold text-gray-900">{item.title}</h3>
                <p className="mt-2 text-sm text-gray-600">{item.description}</p>
                <span className="mt-4 inline-block text-sm font-medium text-brand-700">Open workspace</span>
              </Link>
            ))}
          </div>
        )}
      </div>
    );
  }

  const loading = salesLoading || itemsLoading || ordersLoading || stockLoading || ticketsLoading;
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );
  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading dashboard..." /></div>;
  if (salesError) return <div className="space-y-6">{venueSelector}<ErrorBanner error={salesError} onRetry={refresh} /></div>;

  const activeTickets = (tickets ?? []).filter(t => t.status !== 'Bumped' && t.status !== 'Voided');
  const lateTickets = activeTickets.filter(t => t.ageSeverity === 'Late').length;
  const orders = (recentOrders ?? []).slice(0, 5);
  const stockItems = lowStock?.items ?? [];

  // Build pie chart data from fulfillment types
  const fulfillmentCounts: Record<string, number> = {};
  (recentOrders ?? []).forEach(o => {
    fulfillmentCounts[o.fulfillmentType] = (fulfillmentCounts[o.fulfillmentType] ?? 0) + 1;
  });
  const pieColors: Record<string, string> = { DineIn: '#3b82f6', Pickup: '#10b981', Delivery: '#f59e0b' };
  const pieData = Object.entries(fulfillmentCounts).map(([name, value]) => ({
    name: name === 'DineIn' ? 'Dine-in' : name,
    value,
    color: pieColors[name] ?? '#6b7280',
  }));

  // Top 5 items for bar chart
  const topItems = (salesByItem ?? []).slice(0, 5);

  return (
    <div className="space-y-6">
      {venueSelector}

      {/* Stats Grid */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <StatCard
          icon={<DollarSign />}
          label="Revenue (7 days)"
          value={salesSummary ? `$${salesSummary.revenue.toLocaleString()}` : '$0'}
          change={salesSummary ? `${salesSummary.orderCount} orders` : 'No data'}
          up
        />
        <StatCard
          icon={<ShoppingCart />}
          label="Avg Order Value"
          value={salesSummary ? `$${salesSummary.averageOrderValue.toFixed(2)}` : '$0'}
          change={salesSummary ? `$${salesSummary.tipsCollected.toLocaleString()} tips` : ''}
          up
        />
        <StatCard
          icon={<ChefHat />}
          label="Kitchen Tickets"
          value={`${activeTickets.length} active`}
          change={lateTickets > 0 ? `${lateTickets} late` : 'All on time'}
          up={lateTickets === 0}
        />
        <StatCard
          icon={<AlertTriangle />}
          label="Low Stock Alerts"
          value={`${stockItems.length}`}
          change={stockItems.length > 0 ? 'Needs reorder' : 'All stocked'}
          up={stockItems.length === 0}
        />
      </div>

      {/* Charts Row */}
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        <div className="lg:col-span-2 card p-6">
          <h3 className="text-lg font-semibold mb-4">Top Selling Items (7 days)</h3>
          {topItems.length === 0 ? (
            <div className="flex items-center justify-center h-[280px] text-sm text-gray-500">No sales data yet</div>
          ) : (
            <ResponsiveContainer width="100%" height={280}>
              <BarChart data={topItems}>
                <CartesianGrid strokeDasharray="3 3" stroke="#f1f5f9" />
                <XAxis dataKey="menuItemName" stroke="#94a3b8" fontSize={11} angle={-15} textAnchor="end" height={50} />
                <YAxis stroke="#94a3b8" fontSize={12} tickFormatter={v => `$${v}`} />
                <Tooltip formatter={value => [typeof value === 'number' ? `$${value.toFixed(2)}` : String(value ?? ''), 'Revenue']} />
                <Bar dataKey="revenue" fill="#3b82f6" radius={[6, 6, 0, 0]} />
              </BarChart>
            </ResponsiveContainer>
          )}
        </div>

        <div className="card p-6">
          <h3 className="text-lg font-semibold mb-4">Order Types</h3>
          {pieData.length === 0 ? (
            <div className="flex items-center justify-center h-[200px] text-sm text-gray-500">No orders yet</div>
          ) : (
            <>
              <ResponsiveContainer width="100%" height={200}>
                <PieChart>
                  <Pie data={pieData} cx="50%" cy="50%" innerRadius={50} outerRadius={80} dataKey="value" paddingAngle={4}>
                    {pieData.map((entry, i) => (
                      <Cell key={i} fill={entry.color} />
                    ))}
                  </Pie>
                  <Tooltip />
                </PieChart>
              </ResponsiveContainer>
              <div className="flex justify-center gap-4 mt-2">
                {pieData.map(d => (
                  <div key={d.name} className="flex items-center gap-1.5 text-sm">
                    <div className="w-3 h-3 rounded-full" style={{ backgroundColor: d.color }} />
                    <span className="text-gray-600">{d.name} ({d.value})</span>
                  </div>
                ))}
              </div>
            </>
          )}
        </div>
      </div>

      {/* Orders + Alerts */}
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        <div className="lg:col-span-2 card">
          <div className="p-6 border-b border-gray-100 flex items-center justify-between">
            <h3 className="text-lg font-semibold">Recent Orders</h3>
            {showModuleLink('pos_orders') && <button onClick={() => navigate('/orders')} className="text-sm text-brand-600 hover:text-brand-700 font-medium">View all</button>}
          </div>
          {orders.length === 0 ? (
            <div className="p-8 text-center text-sm text-gray-500">No orders yet</div>
          ) : (
            <div className="divide-y divide-gray-100">
              {orders.map(order => (
                <div key={order.id} className="p-4 flex flex-wrap items-center justify-between gap-2 hover:bg-gray-50 transition-colors">
                  <div className="flex-1 min-w-0">
                    <div className="flex flex-wrap items-center gap-2 sm:gap-3">
                      <span className="font-medium text-gray-900">#{order.orderNumber}</span>
                      <span className={`badge ${statusColors[order.status] ?? 'bg-gray-100 text-gray-700'}`}>{order.status}</span>
                      <span className="text-sm text-gray-500">{order.fulfillmentType}</span>
                    </div>
                  </div>
                  <div className="text-right ml-4">
                    <p className="font-medium text-gray-900">${order.total.toFixed(2)}</p>
                    <p className="text-xs text-gray-400">{new Date(order.placedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</p>
                  </div>
                </div>
              ))}
            </div>
          )}
        </div>

        <div className="card p-6">
          <h3 className="text-lg font-semibold mb-4">Alerts</h3>
          <div className="space-y-3">
            {lateTickets > 0 && (
              <div className="p-3 rounded-lg bg-red-50 text-red-800 flex items-start gap-3">
                <AlertTriangle size={16} className="mt-0.5 shrink-0" />
                <p className="text-sm">{lateTickets} kitchen ticket{lateTickets > 1 ? 's' : ''} running late</p>
              </div>
            )}
            {stockItems.slice(0, 3).map((item, i) => (
              <div key={i} className="p-3 rounded-lg bg-amber-50 text-amber-800 flex items-start gap-3">
                <AlertTriangle size={16} className="mt-0.5 shrink-0" />
                <p className="text-sm">Low stock: {item.name} ({item.currentQuantity} {item.unit} left)</p>
              </div>
            ))}
            {lateTickets === 0 && stockItems.length === 0 && (
              <div className="p-3 rounded-lg bg-green-50 text-green-800 flex items-start gap-3">
                <TrendingUp size={16} className="mt-0.5 shrink-0" />
                <p className="text-sm">All clear — no active alerts</p>
              </div>
            )}
          </div>

          <div className="mt-6">
            <h4 className="text-sm font-medium text-gray-700 mb-3">Quick Actions</h4>
            <div className="grid grid-cols-2 gap-2">
              {showModuleLink('pos_orders') && <button onClick={() => navigate('/orders')} className="btn-secondary text-xs py-2">New Order</button>}
              {showModuleLink('staff_hr_access') && <button onClick={() => navigate('/staff')} className="btn-secondary text-xs py-2">Add Staff</button>}
              {showModuleLink('kitchen_kds') && <button onClick={() => navigate('/kitchen')} className="btn-secondary text-xs py-2">View Kitchen</button>}
              {showModuleLink('reporting_analytics') && <button onClick={() => navigate('/reports')} className="btn-secondary text-xs py-2">Run Report</button>}
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}

const statusColors: Record<string, string> = {
  Placed: 'bg-gray-100 text-gray-800', Confirmed: 'bg-blue-100 text-blue-800',
  Preparing: 'bg-yellow-100 text-yellow-800', Ready: 'bg-green-100 text-green-800',
  OutForDelivery: 'bg-indigo-100 text-indigo-800', Completed: 'bg-gray-100 text-gray-700',
  Cancelled: 'bg-red-100 text-red-700',
};

function StatCard({ icon, label, value, change, up }: { icon: React.ReactNode; label: string; value: string; change: string; up: boolean }) {
  return (
    <div className="stat-card">
      <div className="flex items-center justify-between mb-3">
        <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center text-brand-600">
          {icon}
        </div>
        <div className={`flex items-center gap-1 text-xs font-medium ${up ? 'text-green-600' : 'text-red-500'}`}>
          {up ? <TrendingUp size={14} /> : <TrendingDown size={14} />}
          {change}
        </div>
      </div>
      <p className="text-2xl font-bold text-gray-900">{value}</p>
      <p className="text-sm text-gray-500 mt-1">{label}</p>
    </div>
  );
}
