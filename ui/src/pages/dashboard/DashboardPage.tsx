import { useState } from 'react';
import { DollarSign, ShoppingCart, ChefHat, TrendingUp, TrendingDown, AlertTriangle, Store } from 'lucide-react';
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer, PieChart, Pie, Cell } from 'recharts';
import { useNavigate } from 'react-router-dom';
import { reportsApi, ordersApi, kitchenApi, storefrontAdminApi, venuesApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';
import { useAuth } from '../../hooks/useAuth';
import { useEntitlements } from '../../hooks/useEntitlements';
import { useMyPermissions } from '../../hooks/useMyPermissions';
import { RoleDashboard } from './RoleDashboard';

interface WorkspaceLink {
  title: string;
  to: string;
  description: string;
  moduleKey: string;
  controllers: string[];
}

const jobWorkspaces: Record<string, WorkspaceLink[]> = {
  GeneralStaff: [
    { title: 'Point of Sale', to: '/pos', description: 'Start a walk-in order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Open orders', to: '/orders', description: 'Take and progress customer orders.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Time clock', to: '/time-clock', description: 'Clock in, manage breaks, and review your time.', moduleKey: 'time_scheduling_attendance', controllers: ['TimeClock'] },
  ],
  FrontDesk: [
    { title: 'Hotel front desk', to: '/hotel', description: 'Manage arrivals, deposits, check-ins, and guest folios.', moduleKey: 'hotel_pms', controllers: ['HotelPms'] },
    { title: 'Room readiness', to: '/hotel', description: 'Review room availability and guest arrivals.', moduleKey: 'hotel_pms', controllers: ['HotelPms'] },
  ],
  Housekeeping: [
    { title: 'Housekeeping queue', to: '/hotel', description: 'Work room-cleaning tasks and update room status.', moduleKey: 'hotel_pms', controllers: ['HotelPms'] },
  ],
  Finance: [
    { title: 'Finance operations', to: '/finance', description: 'Post journals, settle invoices, and reconcile bank activity.', moduleKey: 'finance_accounting', controllers: ['Finance'] },
    { title: 'Hotel folios', to: '/hotel', description: 'Review folio balances, settlements, and night audits.', moduleKey: 'hotel_pms', controllers: ['HotelPms'] },
  ],
  PayrollHr: [
    { title: 'Payroll operations', to: '/payroll', description: 'Process payroll, payslips, filings, and payment journals.', moduleKey: 'payroll_compliance', controllers: ['Payroll'] },
    { title: 'Staff records', to: '/staff', description: 'Maintain employee and compensation records.', moduleKey: 'staff_hr_access', controllers: ['StaffMembers'] },
  ],
  RestaurantOperations: [
    { title: 'Point of Sale', to: '/pos', description: 'Start a walk-in order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Orders', to: '/orders', description: 'Manage open service orders.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Dining floor', to: '/tables', description: 'Manage tables, reservations, and waitlist activity.', moduleKey: 'tables_reservations', controllers: ['DiningTables', 'DiningSections'] },
  ],
  KitchenManager: [
    { title: 'Kitchen display', to: '/kitchen', description: 'Manage kitchen tickets and station setup.', moduleKey: 'kitchen_kds', controllers: ['Kitchen'] },
  ],
  KitchenStaff: [
    { title: 'Kitchen ticket queue', to: '/kitchen', description: 'Start, complete, and bump kitchen tickets.', moduleKey: 'kitchen_kds', controllers: ['Kitchen'] },
  ],
  InventoryPurchasing: [
    { title: 'Inventory', to: '/inventory', description: 'Manage stock levels, counts, and adjustments.', moduleKey: 'inventory_stock', controllers: ['Inventory', 'InventoryCounts'] },
    { title: 'Purchasing', to: '/suppliers', description: 'Manage suppliers and purchasing workflows.', moduleKey: 'procurement_suppliers', controllers: ['Suppliers'] },
  ],
  Server: [
    { title: 'Point of Sale', to: '/pos', description: 'Start a walk-in order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Service orders', to: '/orders', description: 'Take orders and progress service.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Dining floor', to: '/tables', description: 'Review table assignments and service sections.', moduleKey: 'tables_reservations', controllers: ['DiningTables', 'DiningSections'] },
  ],
  Host: [
    { title: 'Reservations', to: '/reservations', description: 'Confirm and seat upcoming reservations.', moduleKey: 'tables_reservations', controllers: ['Reservations'] },
    { title: 'Waitlist', to: '/waitlist', description: 'Manage guest wait times and seating.', moduleKey: 'tables_reservations', controllers: ['Waitlist'] },
  ],
  Bartender: [
    { title: 'Point of Sale', to: '/pos', description: 'Start a walk-in order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Bar orders', to: '/orders', description: 'Prepare and progress bar orders.', moduleKey: 'pos_orders', controllers: ['Orders'] },
  ],
  Cashier: [
    { title: 'Point of Sale', to: '/pos', description: 'Start a walk-in order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
    { title: 'Payments', to: '/payments', description: 'Take and reconcile customer payments.', moduleKey: 'pos_orders', controllers: ['Payments'] },
  ],
};

const availableWorkspaces: WorkspaceLink[] = [
  { title: 'Point of Sale', to: '/pos', description: 'Start an in-person order and collect customer details.', moduleKey: 'pos_orders', controllers: ['Orders'] },
  { title: 'Venues', to: '/venues', description: 'View venues available to your account.', moduleKey: '', controllers: ['Venues'] },
  { title: 'Orders', to: '/orders', description: 'View and process service orders.', moduleKey: 'pos_orders', controllers: ['Orders'] },
  { title: 'Kitchen display', to: '/kitchen', description: 'View and progress kitchen tickets.', moduleKey: 'kitchen_kds', controllers: ['Kitchen'] },
  { title: 'Dining tables', to: '/tables', description: 'View table availability and floor sections.', moduleKey: 'tables_reservations', controllers: ['DiningTables', 'DiningSections'] },
  { title: 'Reservations', to: '/reservations', description: 'View and manage guest reservations.', moduleKey: 'tables_reservations', controllers: ['Reservations'] },
  { title: 'Waitlist', to: '/waitlist', description: 'View and manage the guest waitlist.', moduleKey: 'tables_reservations', controllers: ['Waitlist'] },
  { title: 'Payments', to: '/payments', description: 'View and process customer payments.', moduleKey: 'pos_orders', controllers: ['Payments'] },
  { title: 'Hotel operations', to: '/hotel', description: 'Open the hotel guest and rooms workspace.', moduleKey: 'hotel_pms', controllers: ['HotelPms'] },
  { title: 'Inventory', to: '/inventory', description: 'Review stock, counts and adjustments.', moduleKey: 'inventory_stock', controllers: ['Inventory', 'InventoryCounts'] },
  { title: 'Inventory categories', to: '/inventory/categories', description: 'Review the inventory categories available to your account.', moduleKey: 'inventory_stock', controllers: ['InventoryCategories'] },
  { title: 'Menu and recipes', to: '/menu', description: 'Review menu items and recipe ingredients.', moduleKey: 'menu_catalog', controllers: ['MenuItems'] },
  { title: 'Menu categories', to: '/menu/categories', description: 'Review menu categories available to your account.', moduleKey: 'menu_catalog', controllers: ['MenuCategories'] },
  { title: 'Scheduling', to: '/scheduling/shifts', description: 'Review shift assignments and schedules.', moduleKey: 'time_scheduling_attendance', controllers: ['ShiftAssignments'] },
  { title: 'Time clock', to: '/time-clock', description: 'Clock in and review work time.', moduleKey: 'time_scheduling_attendance', controllers: ['TimeClock'] },
  { title: 'Time off', to: '/time-off', description: 'Review and manage time-off requests.', moduleKey: 'time_scheduling_attendance', controllers: ['TimeOff'] },
  { title: 'Finance', to: '/finance', description: 'Review accounting and finance operations.', moduleKey: 'finance_accounting', controllers: ['Finance'] },
  { title: 'Payroll', to: '/payroll', description: 'Review payroll operations and payslips.', moduleKey: 'payroll_compliance', controllers: ['Payroll'] },
  { title: 'Staff records', to: '/staff', description: 'Open staff and HR records.', moduleKey: 'staff_hr_access', controllers: ['StaffMembers'] },
  { title: 'Purchasing', to: '/suppliers', description: 'Review suppliers and purchase orders.', moduleKey: 'procurement_suppliers', controllers: ['Suppliers'] },
  { title: 'Deliveries', to: '/deliveries', description: 'Review delivery assignments and fulfillment.', moduleKey: 'delivery_fulfillment', controllers: ['Deliveries'] },
  { title: 'Customers', to: '/customers', description: 'Review customer profiles and activity.', moduleKey: 'crm_loyalty_giftcards', controllers: ['Customers'] },
  { title: 'Loyalty', to: '/loyalty', description: 'Review loyalty membership and transactions.', moduleKey: 'crm_loyalty_giftcards', controllers: ['Loyalty'] },
  { title: 'Gift cards', to: '/gift-cards', description: 'Review gift card balances and activity.', moduleKey: 'crm_loyalty_giftcards', controllers: ['GiftCards'] },
  { title: 'Promotions', to: '/promotions', description: 'Review and manage active promotions.', moduleKey: 'crm_loyalty_giftcards', controllers: ['Promotions'] },
  { title: 'Reports', to: '/reports', description: 'Open reports available to your account.', moduleKey: 'reporting_analytics', controllers: ['Reporting'] },
  { title: 'Audit history', to: '/audit-log', description: 'Review authorized operational audit records.', moduleKey: 'audit_compliance_logs', controllers: ['AuditLogs'] },
  { title: 'Meal booking', to: '/meal-booking', description: 'Review meal plans, schedules and order activity.', moduleKey: 'corporate_meal_portal', controllers: ['MealBooking', 'MealPortal'] },
  { title: 'Tax rates', to: '/tax-rates', description: 'Review configured tax rates.', moduleKey: 'finance_accounting', controllers: ['TaxRates'] },
  { title: 'Storefront registrations', to: '/storefront/registrations', description: 'Review storefront registrations and submitted files.', moduleKey: 'storefront_online_ordering', controllers: ['StorefrontRegistrationFiles', 'StorefrontAdmin'] },
  { title: 'Storefront dashboard', to: '/storefront', description: 'Review customer signups, subscriber growth, and storefront account status.', moduleKey: 'storefront_online_ordering', controllers: ['StorefrontAdmin'] },
  { title: 'Storefront operations', to: '/storefront/operations', description: 'Review online orders and storefront activity.', moduleKey: 'storefront_online_ordering', controllers: ['StorefrontAdmin', 'StorefrontOrders'] },
  { title: 'Storefront settings', to: '/storefront/settings', description: 'Review storefront configuration.', moduleKey: 'storefront_online_ordering', controllers: ['StorefrontSettings'] },
  { title: 'Integrations', to: '/settings/integrations', description: 'Open connected integrations and webhook tools.', moduleKey: 'integrations_api_webhooks', controllers: ['WebhookSubscriptions'] },
  { title: 'Billing', to: '/settings/billing', description: 'Review subscription and billing details.', moduleKey: '', controllers: ['TenantSubscription'] },
  { title: 'Notifications', to: '/settings/notifications', description: 'Review notification preferences.', moduleKey: '', controllers: ['Notifications'] },
];

function getDateRange(daysBack: number) {
  const to = new Date();
  const from = new Date();
  from.setDate(from.getDate() - daysBack);
  return { from: from.toISOString().split('T')[0]!, to: to.toISOString().split('T')[0]! };
}

export function DashboardPage() {
  const { user } = useAuth();
  const { loading: entitlementsLoading, hasModule } = useEntitlements();
  const { loading: permissionsLoading, error: permissionsError, canAccessController } = useMyPermissions();
  const isJobRoleUser = user?.role !== 'Owner';
  const [venueId, setVenueId] = useState('');
  const navigate = useNavigate();
  const dates = getDateRange(7);
  const showModuleLink = (moduleKey: string) => !entitlementsLoading && hasModule(moduleKey);
  const canSeeStorefront = !entitlementsLoading && !permissionsLoading
    && hasModule('storefront_online_ordering') && canAccessController('StorefrontAdmin');

  const { data: storefrontAccounts, loading: storefrontLoading, error: storefrontError } = useApi(
    () => storefrontAdminApi.accounts(),
    [],
    !isJobRoleUser && canSeeStorefront,
  );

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

  const { data: selectedVenue, loading: venueLoading, error: venueError, refresh: refreshVenue } = useApi(
    () => venueId ? venuesApi.get(venueId) : Promise.resolve(null),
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
    if (permissionsLoading || entitlementsLoading) return <LoadingSpinner message="Preparing your workspace..." />;
    if (permissionsError) return <ErrorBanner error={permissionsError} onRetry={() => window.location.reload()} />;
    const assignedWorkspaces = user?.jobRoles.flatMap(role => jobWorkspaces[role] ?? []) ?? [];
    const workspaceLinks = [...new Map(
      [...assignedWorkspaces, ...availableWorkspaces]
        .filter(item => showModuleLink(item.moduleKey) && canAccessController(item.controllers))
        .map(item => [item.to + item.title, item]),
    ).values()];
    return <RoleDashboard workspaceLinks={workspaceLinks} />;
  }

  const loading = salesLoading || itemsLoading || ordersLoading || stockLoading || ticketsLoading || venueLoading;
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );
  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading dashboard..." /></div>;
  if (venueError) return <div className="space-y-6">{venueSelector}<ErrorBanner error={venueError} onRetry={refreshVenue} /></div>;
  if (!selectedVenue?.currencyCode) return <div className="space-y-6">{venueSelector}<ErrorBanner error="Configure a supported currency for the selected venue before viewing financial totals." /></div>;
  if (salesError) return <div className="space-y-6">{venueSelector}<ErrorBanner error={salesError} onRetry={refresh} /></div>;

  const currencyCode = selectedVenue.currencyCode;
  const formatMoney = (amount: number) =>
    new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode }).format(amount);
  const activeTickets = (tickets ?? []).filter(t => t.status !== 'Bumped' && t.status !== 'Voided');
  const lateTickets = activeTickets.filter(t => t.ageSeverity === 'Late').length;
  const orders = (recentOrders ?? []).slice(0, 5);
  const stockItems = lowStock?.items ?? [];

  // Build pie chart data from fulfillment types
  const fulfillmentCounts: Record<string, number> = {};
  (recentOrders ?? []).forEach(o => {
    fulfillmentCounts[o.fulfillmentType] = (fulfillmentCounts[o.fulfillmentType] ?? 0) + 1;
  });
  const pieColors: Record<string, string> = {
    DineIn: 'var(--chart-blue)',
    Pickup: 'var(--chart-green)',
    Delivery: 'var(--chart-amber)',
  };
  const pieData = Object.entries(fulfillmentCounts).map(([name, value]) => ({
    name: name === 'DineIn' ? 'Dine-in' : name,
    value,
    color: pieColors[name] ?? 'var(--chart-muted)',
  }));

  // Top 5 items for bar chart
  const topItems = (salesByItem ?? []).slice(0, 5);

  return (
    <div className="space-y-6">
      {venueSelector}

      {canSeeStorefront && (
        <section className="card flex flex-col justify-between gap-5 border-brand-100 bg-gradient-to-r from-brand-50 to-white p-5 sm:flex-row sm:items-center sm:p-6">
          <div className="flex items-start gap-4">
            <span className="rounded-xl bg-white p-3 text-brand-700 shadow-sm"><Store size={22} aria-hidden="true" /></span>
            <div>
              <h2 className="text-lg font-semibold text-gray-900">Storefront subscribers</h2>
              <p className="mt-1 text-sm text-gray-600">
                {storefrontLoading ? 'Loading your customer account activity…' : storefrontError
                  ? 'Subscriber activity could not be loaded.'
                  : `${storefrontAccounts?.length ?? 0} customer accounts · ${(storefrontAccounts ?? []).filter(account => account.status === 'PendingApproval').length} awaiting review`}
              </p>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-3">
            {storefrontError && <span className="text-sm text-red-700">{storefrontError}</span>}
            <button type="button" onClick={() => navigate('/storefront')} className="btn-secondary inline-flex items-center gap-2">
              Open storefront dashboard
            </button>
          </div>
        </section>
      )}

      {/* Stats Grid */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <StatCard
          icon={<DollarSign />}
          label="Revenue (7 days)"
          value={formatMoney(salesSummary?.revenue ?? 0)}
          change={salesSummary ? `${salesSummary.orderCount} orders` : 'No data'}
          up
        />
        <StatCard
          icon={<ShoppingCart />}
          label="Avg Order Value"
          value={formatMoney(salesSummary?.averageOrderValue ?? 0)}
          change={salesSummary ? `${formatMoney(salesSummary.tipsCollected)} tips` : ''}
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
                <CartesianGrid strokeDasharray="3 3" stroke="var(--chart-grid)" />
                <XAxis dataKey="menuItemName" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} fontSize={11} angle={-15} textAnchor="end" height={50} />
                <YAxis stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} fontSize={12} tickFormatter={v => formatMoney(Number(v))} />
                <Tooltip
                  contentStyle={{ backgroundColor: 'var(--surface)', borderColor: 'var(--border)', color: 'var(--text-primary)', borderRadius: '0.75rem' }}
                  labelStyle={{ color: 'var(--text-primary)' }}
                  itemStyle={{ color: 'var(--text-secondary)' }}
                  formatter={value => [typeof value === 'number' ? formatMoney(value) : String(value ?? ''), 'Revenue']}
                />
                <Bar dataKey="revenue" fill="var(--chart-blue)" radius={[6, 6, 0, 0]} />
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
                  <Tooltip
                    contentStyle={{ backgroundColor: 'var(--surface)', borderColor: 'var(--border)', color: 'var(--text-primary)', borderRadius: '0.75rem' }}
                    labelStyle={{ color: 'var(--text-primary)' }}
                    itemStyle={{ color: 'var(--text-secondary)' }}
                  />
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
                    <p className="font-medium text-gray-900">{formatMoney(order.total)}</p>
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
              {showModuleLink('pos_orders') && <button onClick={() => navigate('/pos')} className="btn-secondary text-xs py-2">Open POS</button>}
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
