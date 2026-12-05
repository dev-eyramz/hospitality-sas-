import { Link, NavLink, useLocation } from 'react-router-dom';
import {
  LayoutDashboard, Building2, Users, CalendarClock,
  Clock, CalendarOff, Package, UtensilsCrossed, ChefHat, ShoppingCart,
  CreditCard, Wallet, CalendarCheck, UsersRound, Armchair, BarChart3,
  Settings, ClipboardList, LogOut, ChevronDown, X, Menu, Timer, ShieldCheck,
  UserCircle, Award, Gift, Truck, Percent, Soup, Bell, BookOpen, UserCheck, Store, BedDouble, Plug, Receipt, Tag, Layers, BadgePercent, ShoppingBag, Upload
} from 'lucide-react';
import { useEffect, useState } from 'react';
import { useAuth } from '../../hooks/useAuth';
import { useEntitlements } from '../../hooks/useEntitlements';
import { useMyPermissions } from '../../hooks/useMyPermissions';
import { NotificationBell } from './NotificationBell';
import { ThemeToggle } from '../shared/ThemeToggle';
import { GlobalSearch } from './GlobalSearch';

interface NavItem {
  to: string;
  label: string;
  icon: React.ReactNode;
  permissionControllers?: string[];
  permissionActions?: { controller: string; action: string; httpMethod?: string }[];
  moduleKey?: string;
  children?: { to: string; label: string; moduleKey?: string; permissionControllers?: string[] }[];
}

const navItems: NavItem[] = [
  { to: '/', label: 'Dashboard', icon: <LayoutDashboard size={20} />, permissionControllers: ['Reporting'] },
  { to: '/venues', label: 'Venues', icon: <Building2 size={20} />, permissionControllers: ['Venues'] },
  { to: '/staff', label: 'Staff', icon: <Users size={20} />, permissionControllers: ['StaffMembers'], moduleKey: 'staff_hr_access' },
  { to: '/settings/users', label: 'User Access', icon: <UserCheck size={20} />, permissionActions: [{ controller: 'TenantJobRolePermissions', action: 'ListRoles' }, { controller: 'Auth', action: 'ListUsers' }, { controller: 'Auth', action: 'InviteUser', httpMethod: 'POST' }], moduleKey: 'staff_hr_access' },
  {
    to: '/scheduling', label: 'Scheduling', icon: <CalendarClock size={20} />,
    moduleKey: 'time_scheduling_attendance',
    permissionControllers: ['OperationalShifts', 'ShiftAssignments', 'ShiftSwaps'],
    children: [
      { to: '/scheduling/shifts', label: 'Shift Assignments', permissionControllers: ['ShiftAssignments'] },
      { to: '/scheduling/templates', label: 'Shift Templates', permissionControllers: ['OperationalShifts'] },
      { to: '/scheduling/swaps', label: 'Shift Swaps', permissionControllers: ['ShiftSwaps'] },
    ],
  },
  { to: '/time-clock', label: 'Time Clock', icon: <Clock size={20} />, permissionControllers: ['TimeClock'], moduleKey: 'time_scheduling_attendance' },
  { to: '/time-off', label: 'Time Off', icon: <CalendarOff size={20} />, permissionControllers: ['TimeOff'], moduleKey: 'time_scheduling_attendance' },
  { to: '/inventory', label: 'Inventory', icon: <Package size={20} />, permissionControllers: ['Inventory', 'InventoryCounts'], moduleKey: 'inventory_stock' },
  { to: '/inventory/categories', label: 'Inventory Categories', icon: <Layers size={20} />, permissionControllers: ['InventoryCategories'], moduleKey: 'inventory_stock' },
  { to: '/catalog/imports', label: 'Catalog Imports', icon: <Upload size={20} />, permissionControllers: ['Inventory', 'InventoryCategories', 'MenuItems', 'MenuCategories', 'ContractMealPlans'] },
  { to: '/menu', label: 'Menu Items', icon: <UtensilsCrossed size={20} />, permissionControllers: ['MenuItems'], moduleKey: 'menu_catalog' },
  { to: '/menu/categories', label: 'Menu Categories', icon: <Tag size={20} />, permissionControllers: ['MenuCategories'], moduleKey: 'menu_catalog' },
  { to: '/kitchen', label: 'Kitchen', icon: <ChefHat size={20} />, permissionControllers: ['Kitchen'], moduleKey: 'kitchen_kds' },
  { to: '/pos', label: 'POS', icon: <ShoppingBag size={20} />, permissionControllers: ['Orders'], moduleKey: 'pos_orders' },
  { to: '/orders', label: 'Orders', icon: <ShoppingCart size={20} />, permissionControllers: ['Orders'], moduleKey: 'pos_orders' },
  { to: '/promotions', label: 'Promotions', icon: <BadgePercent size={20} />, permissionControllers: ['Promotions'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/payments', label: 'Payments', icon: <CreditCard size={20} />, permissionControllers: ['Payments'], moduleKey: 'pos_orders' },
  { to: '/transactions', label: 'Transactions', icon: <Receipt size={20} />, permissionControllers: ['TenantPaymentAccounts'], moduleKey: 'finance_accounting' },
  { to: '/payroll', label: 'Payroll', icon: <Wallet size={20} />, permissionControllers: ['Payroll'], moduleKey: 'payroll_compliance' },
  { to: '/tables', label: 'Dining Tables', icon: <Armchair size={20} />, permissionControllers: ['DiningTables', 'DiningSections'], moduleKey: 'tables_reservations' },
  { to: '/reservations', label: 'Reservations', icon: <CalendarCheck size={20} />, permissionControllers: ['Reservations'], moduleKey: 'tables_reservations' },
  { to: '/waitlist', label: 'Waitlist', icon: <UsersRound size={20} />, permissionControllers: ['Waitlist'], moduleKey: 'tables_reservations' },
  { to: '/customers', label: 'Customers', icon: <UserCircle size={20} />, permissionControllers: ['Customers'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/customer-communications', label: 'Customer Communications', icon: <Bell size={20} />, permissionControllers: ['Customers'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/loyalty', label: 'Loyalty', icon: <Award size={20} />, permissionControllers: ['Loyalty'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/gift-cards', label: 'Gift Cards', icon: <Gift size={20} />, permissionControllers: ['GiftCards'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/deliveries', label: 'Deliveries', icon: <Truck size={20} />, permissionControllers: ['Deliveries'], moduleKey: 'delivery_fulfillment' },
  { to: '/suppliers', label: 'Suppliers', icon: <Package size={20} />, permissionControllers: ['Suppliers'], moduleKey: 'procurement_suppliers' },
  { to: '/hotel', label: 'Hotel PMS', icon: <BedDouble size={20} />, permissionControllers: ['HotelPms'], moduleKey: 'hotel_pms' },
  { to: '/finance', label: 'Finance', icon: <BookOpen size={20} />, permissionControllers: ['Finance'], moduleKey: 'finance_accounting' },
  { to: '/audit-log', label: 'Audit Log', icon: <ClipboardList size={20} />, permissionControllers: ['AuditLogs'], moduleKey: 'audit_compliance_logs' },
  { to: '/tax-rates', label: 'Tax Rates', icon: <Percent size={20} />, permissionControllers: ['TaxRates'], moduleKey: 'finance_accounting' },
  { to: '/meal-booking', label: 'Meal Booking', icon: <Soup size={20} />, permissionControllers: ['ContractEntities', 'MealPortal', 'ContractMealPlans', 'MealTypeOptions'], moduleKey: 'corporate_meal_portal' },
  { to: '/storefront/registrations', label: 'Storefront Signups', icon: <UserCheck size={20} />, permissionControllers: ['StorefrontRegistrationFiles', 'StorefrontAdmin'], moduleKey: 'storefront_online_ordering' },
  { to: '/storefront', label: 'Storefront Dashboard', icon: <Store size={20} />, permissionControllers: ['StorefrontAdmin'], moduleKey: 'storefront_online_ordering' },
  { to: '/storefront/operations', label: 'Storefront Operations', icon: <ShoppingBag size={20} />, permissionControllers: ['StorefrontAdmin', 'StorefrontOrders'], moduleKey: 'storefront_online_ordering' },
  { to: '/storefront/operations?tab=setup', label: 'Storefront Setup', icon: <Store size={20} />, permissionActions: [{ controller: 'StorefrontSettings', action: 'Put', httpMethod: 'PUT' }], moduleKey: 'storefront_online_ordering' },
  { to: '/reports', label: 'Reports', icon: <BarChart3 size={20} />, permissionControllers: ['Reporting'], moduleKey: 'reporting_analytics' },
  { to: '/settings/integrations', label: 'Integrations', icon: <Plug size={20} />, permissionControllers: ['WebhookSubscriptions', 'StorefrontChannels'] },
  { to: '/settings/billing', label: 'Subscription & Billing', icon: <Receipt size={20} /> },
  { to: '/settings', label: 'Settings', icon: <Settings size={20} />, permissionActions: [{ controller: 'TaxRates', action: 'List' }] },
  { to: '/settings/security', label: 'Security', icon: <ShieldCheck size={20} />, permissionControllers: ['Mfa', 'OAuth'] },
  { to: '/settings/notifications', label: 'Notifications', icon: <Bell size={20} />, permissionControllers: ['Notifications'] },
];

export function Sidebar({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { user, logout } = useAuth();
  const { loading: entitlementsLoading, hasModule } = useEntitlements();
  const { loading: permissionsLoading, error: permissionsError, canAccessController, canAccessAction } = useMyPermissions();
  const location = useLocation();
  const [expandedGroups, setExpandedGroups] = useState<string[]>([]);

  useEffect(() => {
    const activeGroup = navItems.find(item => item.children?.some(child => location.pathname.startsWith(child.to)));
    if (activeGroup) setExpandedGroups(previous => previous.includes(activeGroup.label) ? previous : [...previous, activeGroup.label]);
  }, [location.pathname]);

  const toggleGroup = (label: string) => {
    setExpandedGroups(prev =>
      prev.includes(label) ? prev.filter(g => g !== label) : [...prev, label]
    );
  };

  const isActive = (to: string) => {
    if (to === '/') return location.pathname === '/';
    if (to === '/meal-booking') return location.pathname.startsWith(to);
    if (to.includes('?')) {
      const [path, search] = to.split('?');
      return location.pathname === path && location.search === `?${search}`;
    }
    if (to === '/storefront/operations' && location.search === '?tab=setup') return false;
    return location.pathname === to;
  };

  const isGroupActive = (item: NavItem) => {
    if (item.children) {
      return item.children.some(c => location.pathname.startsWith(c.to));
    }
    return isActive(item.to);
  };

  const filteredItems = navItems.filter(item => {
    if (item.to === '/settings/billing') {
      return user?.role === 'Owner' || user?.role === 'Manager';
    }
    if (item.moduleKey && (entitlementsLoading || !hasModule(item.moduleKey))) return false;
    if (!user || permissionsLoading || permissionsError) return false;
    if (item.permissionActions) {
      return item.permissionActions.some(action => canAccessAction(action.controller, action.action, action.httpMethod));
    }
    return !!item.permissionControllers && canAccessController(item.permissionControllers);
  });

  return (
    <>
      {open && (
        <div className="fixed inset-0 z-40 bg-black/50 lg:hidden" onClick={onClose} />
      )}
      <aside className={`fixed top-0 left-0 z-50 h-full w-64 bg-gray-900 text-white transform transition-transform duration-200 ease-in-out lg:translate-x-0 lg:static lg:z-0 ${open ? 'translate-x-0' : '-translate-x-full'}`}>
        <div className="flex items-center justify-between h-16 px-4 border-b border-gray-800">
          <div className="flex items-center gap-2">
            <div className="w-8 h-8 bg-brand-500 rounded-lg flex items-center justify-center">
              <ClipboardList size={18} className="text-white" />
            </div>
            <span className="text-lg font-bold tracking-tight">HospitalityOS</span>
          </div>
          <button onClick={onClose} className="lg:hidden text-gray-400 hover:text-white">
            <X size={20} />
          </button>
        </div>

        <nav className="flex-1 overflow-y-auto py-4 px-3 space-y-1 h-[calc(100%-8rem)]">
          {filteredItems.map(item => (
            <div key={item.label}>
              {item.children ? (
                <>
                  <button
                    onClick={() => toggleGroup(item.label)}
                    className={`w-full flex items-center justify-between px-3 py-2.5 rounded-lg text-sm font-medium transition-colors ${
                      isGroupActive(item) ? 'bg-gray-800 text-white' : 'text-gray-400 hover:bg-gray-800 hover:text-white'
                    }`}
                  >
                    <div className="flex items-center gap-3">
                      {item.icon}
                      {item.label}
                    </div>
                    <ChevronDown size={16} className={`transition-transform ${expandedGroups.includes(item.label) ? 'rotate-180' : ''}`} />
                  </button>
                  {expandedGroups.includes(item.label) && (
                    <div className="ml-11 mt-1 space-y-1">
                      {item.children
                        .filter(child => !child.moduleKey || (!entitlementsLoading && hasModule(child.moduleKey)))
                        .filter(child => !!child.permissionControllers && canAccessController(child.permissionControllers))
                        .map(child => (
                        <NavLink
                          key={child.to}
                          to={child.to}
                          onClick={onClose}
                          className={`flex items-center justify-between px-3 py-2 rounded-lg text-sm transition-colors ${
                            isActive(child.to) ? 'bg-brand-600/20 text-brand-400' : 'text-gray-400 hover:text-white hover:bg-gray-800'
                          }`}
                        >
                          <span>{child.label}</span>
                        </NavLink>
                      ))}
                    </div>
                  )}
                </>
              ) : (
                <NavLink
                  to={item.to}
                  onClick={onClose}
                  className={`flex items-center gap-3 px-3 py-2.5 rounded-lg text-sm font-medium transition-colors ${
                    isActive(item.to) ? 'bg-brand-600 text-white' : 'text-gray-400 hover:bg-gray-800 hover:text-white'
                  }`}
                >
                  {item.icon}
                  <span className="flex-1">{item.label}</span>
                </NavLink>
              )}
            </div>
          ))}
        </nav>

        <div className="absolute bottom-0 left-0 right-0 p-3 border-t border-gray-800">
          <div className="flex items-center justify-between px-3 py-2">
            <div className="min-w-0">
              <p className="text-sm font-medium text-white truncate">{user?.email}</p>
            </div>
            <button onClick={logout} className="text-gray-400 hover:text-red-400 transition-colors" title="Sign out">
              <LogOut size={18} />
            </button>
          </div>
        </div>
      </aside>
    </>
  );
}

export function Header({ onMenuToggle }: { onMenuToggle: () => void }) {
  const { user, profilePhotoUrl } = useAuth();
  const location = useLocation();

  const getPageTitle = () => {
    const path = location.pathname;
    if (path === '/') return 'Dashboard';
    const item = navItems
      .filter(i => i.to !== '/' && (path === i.to || path.startsWith(`${i.to}/`)))
      .sort((a, b) => b.to.length - a.to.length)[0];
    if (item?.children) {
      const child = item.children.find(c => path.startsWith(c.to));
      return child?.label || item.label;
    }
    return item?.label || 'Page';
  };

  return (
    <header className="sticky top-0 z-30 bg-white border-b border-gray-200 px-4 lg:px-8 h-16 flex items-center justify-between">
      <div className="flex items-center gap-4">
        <button onClick={onMenuToggle} className="lg:hidden text-gray-600 hover:text-gray-900">
          <Menu size={24} />
        </button>
        <h1 className="min-w-0 truncate text-lg font-semibold text-gray-900 sm:text-xl">{getPageTitle()}</h1>
      </div>
      <div className="flex items-center gap-4">
        <GlobalSearch scope="tenant" />
        <div className="hidden sm:flex items-center gap-2 px-3 py-1.5 bg-gray-100 rounded-lg">
          <Timer size={14} className="text-gray-500" />
          <span className="text-sm text-gray-600">{new Date().toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })}</span>
        </div>
        <ThemeToggle />
        <NotificationBell />
        <Link
          to="/settings/profile"
          aria-label="Profile settings"
          title="Profile settings"
          className="flex h-9 w-9 items-center justify-center overflow-hidden rounded-full bg-brand-100 text-sm font-medium text-brand-700 ring-1 ring-gray-200"
        >
          {profilePhotoUrl
            ? <img src={profilePhotoUrl} alt="" className="h-full w-full object-cover" />
            : user?.email?.[0]?.toUpperCase()}
        </Link>
      </div>
    </header>
  );
}
