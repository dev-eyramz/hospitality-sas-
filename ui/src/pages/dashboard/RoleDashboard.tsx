import { useMemo, useState } from 'react';
import {
  ArrowUpRight, BedDouble, BookOpen, ChefHat, CircleDollarSign, ClipboardList, Clock3,
  Coffee, ConciergeBell, PackageSearch, ReceiptText, Sparkles, Users,
} from 'lucide-react';
import { Link } from 'react-router-dom';
import { useApi } from '../../hooks/useApi';
import { useEntitlements } from '../../hooks/useEntitlements';
import { useMyPermissions } from '../../hooks/useMyPermissions';
import { useAuth } from '../../hooks/useAuth';
import {
  diningTablesApi, financeApi, hotelPmsApi, inventoryApi, kitchenApi, ordersApi,
  reservationsApi, timeClockApi, waitlistApi, type OrderSummary,
} from '../../lib/services';
import { ErrorBanner, LoadingSpinner, VenueSelector } from '../../components/shared';

interface WorkspaceLink {
  title: string;
  to: string;
  description: string;
  moduleKey: string;
  controllers: string[];
}

const roleDetails: Record<string, { title: string; subtitle: string; icon: typeof Users; focus: string }> = {
  GeneralStaff: { title: 'Team member', subtitle: 'Your shift, tools, and service priorities for today.', icon: Sparkles, focus: 'Your shift' },
  FrontDesk: { title: 'Front desk', subtitle: 'A clear view of today’s arrivals, departures, and room readiness.', icon: ConciergeBell, focus: 'Guest arrivals' },
  Housekeeping: { title: 'Housekeeping', subtitle: 'Room-turn priorities and cleaning work for your shift.', icon: BedDouble, focus: 'Room readiness' },
  Finance: { title: 'Finance overview', subtitle: 'Keep accounting periods, journals, receivables, and payables moving.', icon: CircleDollarSign, focus: 'Finance control' },
  PayrollHr: { title: 'Payroll & people', subtitle: 'Your workspace for payroll processing and staff administration.', icon: Users, focus: 'People operations' },
  RestaurantOperations: { title: 'Restaurant operations', subtitle: 'Live service activity across orders, kitchen, and the dining floor.', icon: ClipboardList, focus: 'Service pulse' },
  KitchenManager: { title: 'Kitchen manager', subtitle: 'Monitor ticket flow and keep the kitchen moving on time.', icon: ChefHat, focus: 'Kitchen performance' },
  KitchenStaff: { title: 'Kitchen station', subtitle: 'Your live ticket queue and the next work to prepare.', icon: ChefHat, focus: 'Ticket queue' },
  InventoryPurchasing: { title: 'Inventory & purchasing', subtitle: 'Spot stock risks and open the tools to keep supplies flowing.', icon: PackageSearch, focus: 'Stock watch' },
  Server: { title: 'Server', subtitle: 'Your service snapshot for active orders and the dining floor.', icon: ConciergeBell, focus: 'Table service' },
  Host: { title: 'Host stand', subtitle: 'Stay ahead of upcoming reservations and the guest waitlist.', icon: Users, focus: 'Guest flow' },
  Bartender: { title: 'Bartender', subtitle: 'Keep bar orders progressing and ready for guests.', icon: Coffee, focus: 'Bar service' },
  Cashier: { title: 'Cashier', subtitle: 'Track active orders and payment activity throughout your shift.', icon: ReceiptText, focus: 'Payments' },
};

const activeOrderStatuses = new Set(['Placed', 'Confirmed', 'Preparing', 'Ready', 'OutForDelivery']);
const orderStatusClasses: Record<string, string> = {
  Placed: 'bg-gray-100 text-gray-700',
  Confirmed: 'bg-blue-100 text-blue-700',
  Preparing: 'bg-amber-100 text-amber-800',
  Ready: 'bg-green-100 text-green-700',
  OutForDelivery: 'bg-indigo-100 text-indigo-700',
};

function localDate() {
  const date = new Date();
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

export function RoleDashboard({ workspaceLinks }: { workspaceLinks: WorkspaceLink[] }) {
  const { user } = useAuth();
  const { hasModule } = useEntitlements();
  const { canAccessController } = useMyPermissions();
  const assignedRoles = user?.jobRoles.length ? user.jobRoles : ['GeneralStaff'];
  const [activeRole, setActiveRole] = useState(assignedRoles[0]!);
  const [venueId, setVenueId] = useState('');
  const today = localDate();
  const role = roleDetails[activeRole] ?? roleDetails.GeneralStaff!;
  const RoleIcon = role.icon;

  const canRead = (controller: string, moduleKey: string) =>
    canAccessController(controller) && (!moduleKey || hasModule(moduleKey));
  const canReadOrders = canRead('Orders', 'pos_orders');
  const canReadKitchen = canRead('Kitchen', 'kitchen_kds');
  const canReadHotel = canRead('HotelPms', 'hotel_pms');
  const canReadInventory = canRead('Inventory', 'inventory_stock');
  const canReadFinance = canRead('Finance', 'finance_accounting');
  const canReadClock = canAccessController('TimeClock') && hasModule('time_scheduling_attendance');
  const canReadDiningReservations = canRead('Reservations', 'tables_reservations');
  const canReadWaitlist = canRead('Waitlist', 'tables_reservations');
  const canReadTables = canRead('DiningTables', 'tables_reservations');

  const { data: orders, loading: ordersLoading, error: ordersError } = useApi(
    () => ordersApi.list(venueId),
    [venueId],
    !!venueId && canReadOrders,
  );
  const { data: tickets, loading: ticketsLoading, error: ticketsError } = useApi(
    () => kitchenApi.listTickets({ venueId, activeOnly: true }),
    [venueId],
    !!venueId && canReadKitchen,
  );
  const { data: reservationsPage, loading: reservationsLoading, error: reservationsError } = useApi(
    () => hotelPmsApi.reservations(venueId, { from: today, to: today }),
    [venueId, today],
    !!venueId && canReadHotel && ['FrontDesk', 'GeneralStaff'].includes(activeRole),
  );
  const { data: diningReservations, loading: diningReservationsLoading, error: diningReservationsError } = useApi(
    () => reservationsApi.list(venueId, { date: today }),
    [venueId, today],
    !!venueId && canReadDiningReservations && activeRole === 'Host',
  );
  const { data: waitlistEntries, loading: waitlistLoading, error: waitlistError } = useApi(
    () => waitlistApi.list(venueId),
    [venueId],
    !!venueId && canReadWaitlist && activeRole === 'Host',
  );
  const { data: diningTables, loading: diningTablesLoading, error: diningTablesError } = useApi(
    () => diningTablesApi.list(venueId),
    [venueId],
    !!venueId && canReadTables && activeRole === 'Host',
  );
  const { data: housekeepingPage, loading: housekeepingLoading, error: housekeepingError } = useApi(
    () => hotelPmsApi.housekeeping(venueId),
    [venueId],
    !!venueId && canReadHotel && activeRole === 'Housekeeping',
  );
  const { data: rooms, loading: roomsLoading, error: roomsError } = useApi(
    () => hotelPmsApi.rooms(venueId),
    [venueId],
    !!venueId && canReadHotel && activeRole === 'Housekeeping',
  );
  const { data: lowStockPage, loading: inventoryLoading, error: inventoryError } = useApi(
    () => inventoryApi.list({ venueId, lowStockOnly: true, page: 1, pageSize: 8 }),
    [venueId],
    !!venueId && canReadInventory && activeRole === 'InventoryPurchasing',
  );
  const { data: financeSnapshot, loading: financeLoading, error: financeError } = useApi(
    async () => {
      const [periods, journals, arInvoices, apInvoices] = await Promise.all([
        financeApi.periods(),
        financeApi.journals({ page: 1, pageSize: 8 }),
        financeApi.arInvoices(),
        financeApi.apInvoices(),
      ]);
      return { periods, journals: journals.items, arInvoices, apInvoices };
    },
    [],
    canReadFinance && activeRole === 'Finance',
  );
  const { data: openClockEntries } = useApi(
    () => timeClockApi.listEntries({ staffMemberId: user?.staffMemberId ?? undefined, openOnly: true }),
    [user?.staffMemberId],
    canReadClock && !!user?.staffMemberId,
  );

  const assignedWorkspaceLinks = useMemo(() => workspaceLinks.filter(item =>
    assignedRoles.some(jobRole => jobRole === activeRole)
      ? (item.moduleKey === '' || hasModule(item.moduleKey))
        && canAccessController(item.controllers)
      : false,
  ), [activeRole, assignedRoles, canAccessController, hasModule, workspaceLinks]);

  const liveOrders = (orders ?? []).filter(order => activeOrderStatuses.has(order.status));
  const liveTickets = (tickets ?? []).filter(ticket => ticket.status !== 'Bumped' && ticket.status !== 'Voided');
  const lateTickets = liveTickets.filter(ticket => ticket.ageSeverity === 'Late');
  const reservations = reservationsPage?.items ?? [];
  const arrivals = reservations.filter(item => item.checkIn.slice(0, 10) === today && item.status !== 'Cancelled' && item.status !== 'NoShow');
  const departures = reservations.filter(item => item.checkOut.slice(0, 10) === today && item.status === 'CheckedIn');
  const housekeepingTasks = housekeepingPage?.items ?? [];
  const activeHousekeeping = housekeepingTasks.filter(task => task.status !== 'Completed' && task.status !== 'Cancelled');
  const stockItems = lowStockPage?.items ?? [];
  const outstandingAr = (financeSnapshot?.arInvoices ?? []).filter(invoice => invoice.balance > 0);
  const outstandingAp = (financeSnapshot?.apInvoices ?? []).filter(invoice => invoice.balance > 0);
  const hostReservations = diningReservations ?? [];
  const activeWaitlist = waitlistEntries ?? [];
  const dashboardLoading = ordersLoading || ticketsLoading || reservationsLoading || housekeepingLoading
    || roomsLoading || inventoryLoading || financeLoading || diningReservationsLoading || waitlistLoading || diningTablesLoading;
  const dashboardErrors = [
    ordersError, ticketsError, reservationsError, diningReservationsError, waitlistError,
    diningTablesError, housekeepingError, roomsError, inventoryError, financeError,
  ].filter((error): error is string => !!error);
  const availableWorkspaces = workspaceLinks.filter(item =>
    (item.moduleKey === '' || hasModule(item.moduleKey)) && canAccessController(item.controllers),
  );
  const goTo = (preferred: string) => assignedWorkspaceLinks.find(item => item.to === preferred)?.to
    ?? availableWorkspaces[0]?.to
    ?? '/';

  if (!user) return <LoadingSpinner message="Loading your workspace..." />;

  return (
    <div className="space-y-6">
      <section className="overflow-hidden rounded-2xl bg-gradient-to-br from-brand-800 via-brand-700 to-indigo-800 p-6 text-white shadow-sm sm:p-8">
        <div className="flex flex-col justify-between gap-6 lg:flex-row lg:items-end">
          <div className="max-w-2xl">
            <p className="text-sm font-medium text-white/75">{new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric' })}</p>
            <h1 className="mt-2 text-3xl font-semibold tracking-tight">Good {new Date().getHours() < 12 ? 'morning' : new Date().getHours() < 18 ? 'afternoon' : 'evening'}, {user.email.split('@')[0]}</h1>
            <p className="mt-2 text-sm text-white/80">{role.subtitle}</p>
            <div className="mt-5 flex flex-wrap items-center gap-3">
              <span className="inline-flex items-center gap-2 rounded-full bg-white/15 px-3 py-1.5 text-sm font-medium">
                <RoleIcon size={16} aria-hidden="true" /> {role.title}
              </span>
              <div className="flex items-center gap-2 rounded-lg bg-white px-3 py-1.5 text-sm text-gray-800">
                <span className="font-medium">Venue</span>
                <VenueSelector value={venueId} onChange={setVenueId} />
              </div>
            </div>
          </div>
          <div className="min-w-52 rounded-xl border border-white/20 bg-white/10 p-4 backdrop-blur-sm">
            <p className="text-xs font-medium uppercase tracking-wide text-white/70">Shift status</p>
            <p className="mt-2 text-lg font-semibold">{openClockEntries?.length ? 'Clocked in' : 'Ready for your shift'}</p>
            <p className="mt-1 text-sm text-white/75">{openClockEntries?.length ? 'Your open time entry is active.' : 'Open your time clock to start or review your shift.'}</p>
            {availableWorkspaces.some(item => item.to === '/time-clock') && (
              <Link to="/time-clock" className="mt-3 inline-flex items-center gap-1 text-sm font-semibold text-white hover:text-white/80">
                Open time clock <ArrowUpRight size={15} aria-hidden="true" />
              </Link>
            )}
          </div>
        </div>
        {assignedRoles.length > 1 && (
          <div className="mt-6 flex flex-wrap gap-2 border-t border-white/15 pt-5" aria-label="Choose your role workspace">
            {assignedRoles.map(jobRole => (
              <button
                key={jobRole}
                type="button"
                onClick={() => setActiveRole(jobRole)}
                className={`rounded-full px-3 py-1.5 text-sm font-medium transition-colors ${jobRole === activeRole ? 'bg-white text-brand-800' : 'bg-white/10 text-white hover:bg-white/20'}`}
              >
                {roleDetails[jobRole]?.title ?? jobRole}
              </button>
            ))}
          </div>
        )}
      </section>

      {dashboardErrors.length > 0 && (
        <ErrorBanner
          error={dashboardErrors.join('\n')}
          onRetry={() => window.location.reload()}
        />
      )}

      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        {activeRole === 'Finance' ? (
          <>
            <MetricCard icon={<BookOpen />} label="Open periods" value={financeSnapshot?.periods.filter(period => period.status === 'Open').length} detail="Accounting periods" loading={dashboardLoading} />
            <MetricCard icon={<ClipboardList />} label="Draft journals" value={financeSnapshot?.journals.filter(journal => journal.status === 'Draft').length} detail="Recent journal entries" loading={dashboardLoading} />
            <MetricCard icon={<CircleDollarSign />} label="Open receivables" value={outstandingAr.length} detail="Invoices with balances" loading={dashboardLoading} />
            <MetricCard icon={<ReceiptText />} label="Open payables" value={outstandingAp.length} detail="Supplier invoices with balances" loading={dashboardLoading} />
          </>
        ) : activeRole === 'FrontDesk' ? (
          <>
            <MetricCard icon={<BedDouble />} label="Arrivals today" value={arrivals.length} detail="Guests expected today" loading={dashboardLoading} />
            <MetricCard icon={<ArrowUpRight />} label="Departures today" value={departures.length} detail="Checked-in guests due out" loading={dashboardLoading} />
            <MetricCard icon={<Users />} label="In-house guests" value={reservations.filter(item => item.status === 'CheckedIn').length} detail="Current reservations" loading={dashboardLoading} />
            <MetricCard icon={<CircleDollarSign />} label="Balances due" value={reservations.filter(item => item.balance > 0).length} detail="Reservations with a balance" loading={dashboardLoading} />
          </>
        ) : activeRole === 'Housekeeping' ? (
          <>
            <MetricCard icon={<ClipboardList />} label="Open room tasks" value={activeHousekeeping.length} detail="Tasks not yet completed" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="In progress" value={activeHousekeeping.filter(task => task.status === 'InProgress').length} detail="Cleaning tasks underway" loading={dashboardLoading} />
            <MetricCard icon={<BedDouble />} label="Rooms to turn" value={activeHousekeeping.filter(task => task.status !== 'InProgress').length} detail="Rooms awaiting attention" loading={dashboardLoading} />
            <MetricCard icon={<Sparkles />} label="Rooms ready" value={rooms?.filter(room => room.status === 'Clean' || room.status === 'Ready').length} detail="Clean and ready for guests" loading={dashboardLoading} />
          </>
        ) : activeRole === 'KitchenManager' || activeRole === 'KitchenStaff' ? (
          <>
            <MetricCard icon={<ChefHat />} label="Active tickets" value={liveTickets.length} detail="Tickets in the kitchen queue" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="Running late" value={lateTickets.length} detail="Tickets past their target time" loading={dashboardLoading} />
            <MetricCard icon={<ClipboardList />} label="Ready to bump" value={liveTickets.filter(ticket => ticket.status === 'Ready').length} detail="Completed tickets" loading={dashboardLoading} />
            <MetricCard icon={<Sparkles />} label="In preparation" value={liveTickets.filter(ticket => ticket.status === 'Preparing').length} detail="Currently being prepared" loading={dashboardLoading} />
          </>
        ) : activeRole === 'InventoryPurchasing' ? (
          <>
            <MetricCard icon={<PackageSearch />} label="Low-stock items" value={stockItems.length} detail="Items at or below reorder point" loading={dashboardLoading} />
            <MetricCard icon={<ClipboardList />} label="Stock attention" value={stockItems.filter(item => item.currentQuantity <= 0).length} detail="Items currently out of stock" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="Tracked items" value={lowStockPage?.totalCount} detail="Low-stock results" loading={dashboardLoading} />
            <MetricCard icon={<ArrowUpRight />} label="Next step" value="Reorder" detail="Review inventory and supplier orders" loading={false} />
          </>
        ) : activeRole === 'Host' ? (
          <>
            <MetricCard icon={<Users />} label="Reservations today" value={hostReservations.length} detail="Dining guests expected today" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="Active waitlist" value={activeWaitlist.length} detail="Guests waiting to be seated" loading={dashboardLoading} />
            <MetricCard icon={<ConciergeBell />} label="Available tables" value={diningTables?.filter(table => table.status === 'Available').length} detail="Tables ready for seating" loading={dashboardLoading} />
            <MetricCard icon={<Sparkles />} label="Confirmed guests" value={hostReservations.filter(reservation => reservation.status === 'Confirmed').length} detail="Reservations ready to welcome" loading={dashboardLoading} />
          </>
        ) : activeRole === 'Cashier' ? (
          <>
            <MetricCard icon={<ReceiptText />} label="Open orders" value={liveOrders.length} detail="Orders still in progress" loading={dashboardLoading} />
            <MetricCard icon={<CircleDollarSign />} label="Ready for collection" value={liveOrders.filter(order => order.status === 'Ready').length} detail="Orders ready for guest handoff" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="In service" value={liveOrders.filter(order => order.status !== 'Ready').length} detail="Orders still being prepared" loading={dashboardLoading} />
            <MetricCard icon={<ArrowUpRight />} label="Completed today" value={(orders ?? []).filter(order => order.status === 'Completed' && order.placedAt.slice(0, 10) === today).length} detail="Orders completed today" loading={dashboardLoading} />
          </>
        ) : (
          <>
            <MetricCard icon={<ClipboardList />} label="Active orders" value={liveOrders.length} detail="Orders needing service" loading={dashboardLoading} />
            <MetricCard icon={<ChefHat />} label="Kitchen tickets" value={liveTickets.length} detail="Tickets currently active" loading={dashboardLoading} />
            <MetricCard icon={<Clock3 />} label="Ready to serve" value={liveOrders.filter(order => order.status === 'Ready').length} detail="Orders ready for handoff" loading={dashboardLoading} />
            <MetricCard icon={<Sparkles />} label="Shift focus" value={role.focus} detail="Your workspace is ready" loading={false} />
          </>
        )}
      </div>

      <div className="grid gap-6 xl:grid-cols-3">
        <section className="card overflow-hidden xl:col-span-2">
          <div className="flex items-center justify-between border-b border-gray-100 p-5 sm:p-6">
            <div>
              <h2 className="text-lg font-semibold text-gray-900">{getQueueTitle(activeRole)}</h2>
              <p className="mt-1 text-sm text-gray-500">Live operational work for the selected venue.</p>
            </div>
            <Link to={goTo(getPrimaryPath(activeRole))} className="inline-flex items-center gap-1 text-sm font-medium text-brand-700 hover:text-brand-800">
              Open workspace <ArrowUpRight size={16} aria-hidden="true" />
            </Link>
          </div>
          <QueueContent
            role={activeRole}
            orders={liveOrders}
            tickets={liveTickets}
            reservations={activeRole === 'Host' ? hostReservations : arrivals}
            waitlistEntries={activeWaitlist}
            housekeepingTasks={activeHousekeeping}
            stockItems={stockItems}
            financeSnapshot={financeSnapshot}
            loading={dashboardLoading}
          />
        </section>

        <aside className="space-y-6">
          <section className="card p-5 sm:p-6">
            <h2 className="text-lg font-semibold text-gray-900">Your workspaces</h2>
            <p className="mt-1 text-sm text-gray-500">Only areas enabled for your access are shown.</p>
            {assignedWorkspaceLinks.length ? (
              <div className="mt-4 space-y-3">
                {assignedWorkspaceLinks.slice(0, 4).map(item => (
                  <Link key={`${item.to}-${item.title}`} to={item.to} className="group flex items-start justify-between gap-3 rounded-xl border border-gray-100 p-3 transition-colors hover:border-brand-200 hover:bg-brand-50/50">
                    <span>
                      <span className="block text-sm font-semibold text-gray-900">{item.title}</span>
                      <span className="mt-1 block text-xs leading-5 text-gray-500">{item.description}</span>
                    </span>
                    <ArrowUpRight size={16} className="mt-0.5 shrink-0 text-gray-400 group-hover:text-brand-700" aria-hidden="true" />
                  </Link>
                ))}
              </div>
            ) : (
              <p className="mt-4 rounded-lg bg-gray-50 p-3 text-sm text-gray-600">No workspaces are currently available for this role.</p>
            )}
          </section>
          <section className="rounded-2xl border border-brand-100 bg-brand-50 p-5">
            <h2 className="font-semibold text-brand-950">Shift tip</h2>
            <p className="mt-2 text-sm leading-6 text-brand-900/80">{getShiftTip(activeRole)}</p>
            <Link to={goTo(getPrimaryPath(activeRole))} className="mt-4 inline-flex items-center gap-1 text-sm font-semibold text-brand-800 hover:text-brand-950">
              Continue to {role.focus.toLowerCase()} <ArrowUpRight size={15} aria-hidden="true" />
            </Link>
          </section>
        </aside>
      </div>
    </div>
  );
}

function MetricCard({ icon, label, value, detail, loading }: {
  icon: React.ReactNode; label: string; value: number | string | undefined; detail: string; loading: boolean;
}) {
  return (
    <div className="card p-4 sm:p-5">
      <div className="flex items-start justify-between gap-3">
        <div className="min-w-0">
          <p className="text-sm font-medium text-gray-500">{label}</p>
          <p className="mt-2 text-2xl font-semibold tracking-tight text-gray-900">
            {loading ? <span className="inline-block h-7 w-12 animate-pulse rounded bg-gray-100" /> : (value ?? '—')}
          </p>
          <p className="mt-1 truncate text-xs text-gray-500">{detail}</p>
        </div>
        <span className="rounded-xl bg-brand-50 p-2.5 text-brand-700">{icon}</span>
      </div>
    </div>
  );
}

function QueueContent({ role, orders, tickets, reservations, waitlistEntries, housekeepingTasks, stockItems, financeSnapshot, loading }: {
  role: string;
  orders: OrderSummary[];
  tickets: { id: string; orderNumber: string; status: string; ageSeverity: string; firedAt: string; lines: { menuItemName: string; quantity: number }[] }[];
  reservations: { id: string; guestFirstName?: string | null; guestLastName?: string | null; checkIn?: string; roomNumber?: string | null; status: string; customerName?: string; reservationTime?: string; partySize?: number }[];
  waitlistEntries: { id: string; customerName: string; partySize: number; quotedWaitMinutes: number | null; status: string; joinedAt: string }[];
  housekeepingTasks: { id: string; roomNumber: string; status: string; priority: string; dueAt: string | null }[];
  stockItems: { id: string; name: string; currentQuantity: number; unit: string }[];
  financeSnapshot: { journals: { id: string; description: string | null; journalDate: string; status: string }[]; periods: { id: string; periodStart: string; periodEnd: string; status: string }[]; arInvoices: { id: string; invoiceNumber: string | null; balance: number; currencyCode: string; dueDate: string | null }[]; apInvoices: { id: string; invoiceNumber: string | null; balance: number; currencyCode: string; dueDate: string | null }[] } | null;
  loading: boolean;
}) {
  if (loading) return <div className="p-8"><LoadingSpinner message="Loading your daily work..." /></div>;

  if (role === 'Finance') {
    const records = [
      ...(financeSnapshot?.journals.filter(journal => journal.status === 'Draft').slice(0, 3).map(journal => ({
        id: journal.id, title: journal.description || 'Journal entry', meta: journal.journalDate, badge: 'Draft',
      })) ?? []),
      ...(financeSnapshot?.arInvoices.filter(invoice => invoice.balance > 0).slice(0, 2).map(invoice => ({
        id: invoice.id, title: `AR invoice ${invoice.invoiceNumber || '—'}`, meta: `${invoice.currencyCode} ${invoice.balance.toLocaleString()}`, badge: 'Receivable',
      })) ?? []),
      ...(financeSnapshot?.apInvoices.filter(invoice => invoice.balance > 0).slice(0, 2).map(invoice => ({
        id: invoice.id, title: `AP invoice ${invoice.invoiceNumber || '—'}`, meta: `${invoice.currencyCode} ${invoice.balance.toLocaleString()}`, badge: 'Payable',
      })) ?? []),
      ...(financeSnapshot?.periods.filter(period => period.status === 'Open').slice(0, 1).map(period => ({
        id: period.id, title: 'Open accounting period', meta: `${period.periodStart} – ${period.periodEnd}`, badge: period.status,
      })) ?? []),
    ];
    return records.length ? <QueueRows rows={records} /> : <EmptyQueue message="No open finance items are waiting for attention." />;
  }
  if (role === 'Housekeeping') {
    return housekeepingTasks.length ? (
      <QueueRows rows={housekeepingTasks.slice(0, 8).map(task => ({
        id: task.id, title: `Room ${task.roomNumber}`, meta: task.dueAt ? `Due ${new Date(task.dueAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}` : 'No due time set',
        badge: task.status === 'InProgress' ? 'In progress' : task.priority,
      }))} />
    ) : <EmptyQueue message="No active housekeeping tasks at this venue." />;
  }
  if (role === 'InventoryPurchasing') {
    return stockItems.length ? (
      <QueueRows rows={stockItems.map(item => ({
        id: item.id, title: item.name, meta: `${item.currentQuantity} ${item.unit} remaining`, badge: item.currentQuantity <= 0 ? 'Out of stock' : 'Reorder',
      }))} />
    ) : <EmptyQueue message="No low-stock items need attention." />;
  }
  if (role === 'KitchenManager' || role === 'KitchenStaff') {
    return tickets.length ? (
      <QueueRows rows={tickets.slice(0, 8).map(ticket => ({
        id: ticket.id, title: `Ticket #${ticket.orderNumber}`,         meta: `${ticket.lines.reduce((sum, line) => sum + line.quantity, 0)} items · ${new Date(ticket.firedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`,
        badge: ticket.ageSeverity === 'Late' ? 'Late' : ticket.status,
      }))} />
    ) : <EmptyQueue message="The kitchen queue is clear." />;
  }
  if (role === 'FrontDesk') {
    return reservations.length ? (
      <QueueRows rows={reservations.slice(0, 8).map(reservation => ({
        id: reservation.id, title: `${reservation.guestFirstName ?? ''} ${reservation.guestLastName ?? ''}`.trim() || 'Guest arrival',
        meta: `Room ${reservation.roomNumber || 'to assign'} · ${reservation.checkIn ? new Date(reservation.checkIn).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : new Date(reservation.reservationTime ?? '').toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`, badge: reservation.status,
      }))} />
    ) : <EmptyQueue message="There are no arrivals scheduled for today." />;
  }
  if (role === 'Host') {
    const records = [
      ...reservations.map(reservation => ({
        id: reservation.id,
        title: reservation.customerName || 'Guest reservation',
        meta: `${reservation.partySize ?? 0} guests · ${new Date(reservation.reservationTime ?? '').toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`,
        badge: reservation.status,
      })),
      ...waitlistEntries.map(entry => ({
        id: entry.id,
        title: entry.customerName,
        meta: `${entry.partySize} guests · ${entry.quotedWaitMinutes ?? '—'} min quoted wait`,
        badge: entry.status,
      })),
    ].slice(0, 8);
    return records.length ? <QueueRows rows={records} /> : <EmptyQueue message="No reservations or waitlist guests are waiting right now." />;
  }
  return orders.length ? (
    <QueueRows rows={orders.slice(0, 8).map(order => ({
      id: order.id,
      title: `Order #${order.orderNumber}`,
      meta: `${order.fulfillmentType.replace(/([A-Z])/g, ' $1').trim()} · ${order.total.toLocaleString()}`,
      badge: order.status,
    }))} />
  ) : <EmptyQueue message="No active service orders right now." />;
}

function QueueRows({ rows }: { rows: { id: string; title: string; meta: string; badge: string }[] }) {
  return (
    <div className="divide-y divide-gray-100">
      {rows.map(row => (
        <div key={row.id} className="flex flex-wrap items-center justify-between gap-3 px-5 py-4 sm:px-6">
          <div className="min-w-0">
            <p className="truncate text-sm font-semibold text-gray-900">{row.title}</p>
            <p className="mt-1 truncate text-xs text-gray-500">{row.meta}</p>
          </div>
          <span className={`badge ${orderStatusClasses[row.badge] ?? 'bg-gray-100 text-gray-700'}`}>{row.badge}</span>
        </div>
      ))}
    </div>
  );
}

function EmptyQueue({ message }: { message: string }) {
  return <div className="px-6 py-12 text-center"><p className="text-sm text-gray-500">{message}</p></div>;
}

function getQueueTitle(role: string) {
  if (role === 'Finance') return 'Items needing attention';
  if (role === 'Housekeeping') return 'Room task queue';
  if (role === 'InventoryPurchasing') return 'Stock watchlist';
  if (role === 'KitchenManager' || role === 'KitchenStaff') return 'Kitchen ticket queue';
  if (role === 'FrontDesk') return 'Today’s arrivals';
  return role === 'Host' ? 'Service activity' : 'Active service orders';
}

function getPrimaryPath(role: string) {
  if (role === 'Finance') return '/finance';
  if (role === 'Housekeeping' || role === 'FrontDesk') return '/hotel';
  if (role === 'InventoryPurchasing') return '/inventory';
  if (role === 'KitchenManager' || role === 'KitchenStaff') return '/kitchen';
  if (role === 'Host') return '/reservations';
  if (role === 'Cashier') return '/payments';
  if (role === 'PayrollHr') return '/payroll';
  return '/orders';
}

function getShiftTip(role: string) {
  if (role === 'Finance') return 'Review draft journals and open balances before moving into settlement and period-close work.';
  if (role === 'FrontDesk') return 'Check arrivals, room assignments, and outstanding deposits before peak check-in time.';
  if (role === 'Housekeeping') return 'Prioritize rooms due soon and keep room status current as tasks move forward.';
  if (role === 'KitchenManager' || role === 'KitchenStaff') return 'Work the oldest or late tickets first and bump completed items promptly.';
  if (role === 'InventoryPurchasing') return 'Review out-of-stock and reorder items, then continue with counts and supplier orders.';
  if (role === 'Host') return 'Keep reservation notes and wait estimates current so the floor can pace seating.';
  if (role === 'Cashier') return 'Clear pending payment issues and confirm unpaid orders before closing them out.';
  if (role === 'PayrollHr') return 'Check staff records and payroll readiness before approving a pay run.';
  return 'Keep orders moving through the service flow and communicate handoffs to the next station.';
}
