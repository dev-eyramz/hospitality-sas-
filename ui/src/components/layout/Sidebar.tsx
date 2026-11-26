import { NavLink, useLocation } from 'react-router-dom';
import {
  LayoutDashboard, Building2, Users, CalendarClock,
  Clock, CalendarOff, Package, UtensilsCrossed, ChefHat, ShoppingCart,
  CreditCard, Wallet, CalendarCheck, UsersRound, Armchair, BarChart3,
  Settings, ClipboardList, LogOut, ChevronDown, X, Menu, Timer, ShieldCheck,
  UserCircle, Award, Gift, Truck, Percent, Soup, Bell, BookOpen, UserCheck, Store, BedDouble, ExternalLink, Plug, Receipt, Tag, Layers, BadgePercent, ShoppingBag, Lock as LockIcon, Sun, Moon, Monitor
} from 'lucide-react';
import { useEffect, useState } from 'react';
import { useAuth } from '../../hooks/useAuth';
import { useEntitlements } from '../../hooks/useEntitlements';
import { NotificationBell } from './NotificationBell';
import { useTheme } from '../../hooks/useTheme';
import { api } from '../../lib/api';

interface NavItem {
  to: string;
  label: string;
  icon: React.ReactNode;
  roles?: string[];
  jobRoles?: string[];
  permissionControllers?: string[];
  moduleKey?: string;
  children?: { to: string; label: string; moduleKey?: string }[];
}

const navItems: NavItem[] = [
  { to: '/', label: 'Dashboard', icon: <LayoutDashboard size={20} />, permissionControllers: ['Dashboard'] },
  { to: '/venues', label: 'Venues', icon: <Building2 size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['Venues'] },
  { to: '/staff', label: 'Staff', icon: <Users size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['PayrollHr'], permissionControllers: ['StaffMembers'], moduleKey: 'staff_hr_access' },
  { to: '/settings/users', label: 'User Access', icon: <UserCheck size={20} />, roles: ['Owner'], moduleKey: 'staff_hr_access' },
  {
    to: '/scheduling', label: 'Scheduling', icon: <CalendarClock size={20} />,
    roles: ['Owner', 'Manager'], moduleKey: 'time_scheduling_attendance',
    permissionControllers: ['OperationalShifts', 'ShiftAssignments', 'ShiftSwaps'],
    children: [
      { to: '/scheduling/shifts', label: 'Shift Assignments' },
      { to: '/scheduling/templates', label: 'Shift Templates' },
      { to: '/scheduling/swaps', label: 'Shift Swaps' },
    ],
  },
  { to: '/time-clock', label: 'Time Clock', icon: <Clock size={20} />, permissionControllers: ['TimeClock'], moduleKey: 'time_scheduling_attendance' },
  { to: '/time-off', label: 'Time Off', icon: <CalendarOff size={20} />, permissionControllers: ['TimeOff'], moduleKey: 'time_scheduling_attendance' },
  { to: '/inventory', label: 'Inventory', icon: <Package size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'], permissionControllers: ['Inventory', 'InventoryCounts'], moduleKey: 'inventory_stock' },
  { to: '/inventory/categories', label: 'Inventory Categories', icon: <Layers size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'], permissionControllers: ['InventoryCategories'], moduleKey: 'inventory_stock' },
  { to: '/menu', label: 'Menu Items', icon: <UtensilsCrossed size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'], permissionControllers: ['MenuItems'], moduleKey: 'menu_catalog' },
  { to: '/menu/categories', label: 'Menu Categories', icon: <Tag size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'], permissionControllers: ['MenuCategories'], moduleKey: 'menu_catalog' },
  { to: '/kitchen', label: 'Kitchen', icon: <ChefHat size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['KitchenManager', 'KitchenStaff'], permissionControllers: ['Kitchen'], moduleKey: 'kitchen_kds' },
  { to: '/orders', label: 'Orders', icon: <ShoppingCart size={20} />, jobRoles: ['GeneralStaff', 'RestaurantOperations', 'Server', 'Bartender', 'Cashier'], permissionControllers: ['Orders'], moduleKey: 'pos_orders' },
  { to: '/promotions', label: 'Promotions', icon: <BadgePercent size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['Promotions'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/payments', label: 'Payments', icon: <CreditCard size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Server', 'Cashier'], permissionControllers: ['Payments'], moduleKey: 'pos_orders' },
  { to: '/payroll', label: 'Payroll', icon: <Wallet size={20} />, roles: ['Owner'], jobRoles: ['PayrollHr'], permissionControllers: ['Payroll'], moduleKey: 'payroll_compliance' },
  { to: '/tables', label: 'Dining Tables', icon: <Armchair size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Server', 'Host'], permissionControllers: ['DiningTables', 'DiningSections'], moduleKey: 'tables_reservations' },
  { to: '/reservations', label: 'Reservations', icon: <CalendarCheck size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Host'], permissionControllers: ['Reservations'], moduleKey: 'tables_reservations' },
  { to: '/waitlist', label: 'Waitlist', icon: <UsersRound size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Host'], permissionControllers: ['Waitlist'], moduleKey: 'tables_reservations' },
  { to: '/customers', label: 'Customers', icon: <UserCircle size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'], permissionControllers: ['Customers'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/loyalty', label: 'Loyalty', icon: <Award size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'], permissionControllers: ['Loyalty'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/gift-cards', label: 'Gift Cards', icon: <Gift size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Cashier'], permissionControllers: ['GiftCards'], moduleKey: 'crm_loyalty_giftcards' },
  { to: '/deliveries', label: 'Deliveries', icon: <Truck size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'], permissionControllers: ['Deliveries'], moduleKey: 'delivery_fulfillment' },
  { to: '/suppliers', label: 'Suppliers', icon: <Package size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'], permissionControllers: ['Suppliers'], moduleKey: 'procurement_suppliers' },
  { to: '/hotel', label: 'Hotel PMS', icon: <BedDouble size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['FrontDesk', 'Housekeeping', 'Finance'], permissionControllers: ['HotelPms'], moduleKey: 'hotel_pms' },
  { to: '/finance', label: 'Finance', icon: <BookOpen size={20} />, roles: ['Owner'], jobRoles: ['Finance'], permissionControllers: ['Finance'], moduleKey: 'finance_accounting' },
  { to: '/audit-log', label: 'Audit Log', icon: <ClipboardList size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['AuditLogs'], moduleKey: 'audit_compliance_logs' },
  { to: '/tax-rates', label: 'Tax Rates', icon: <Percent size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['TaxRates'], moduleKey: 'finance_accounting' },
  { to: '/meal-booking', label: 'Meal Booking', icon: <Soup size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['MealBooking', 'MealPortal'], moduleKey: 'corporate_meal_portal' },
  { to: '/storefront/registrations', label: 'Storefront Signups', icon: <UserCheck size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['StorefrontRegistrationFiles', 'StorefrontAdmin'], moduleKey: 'storefront_online_ordering' },
  { to: '/storefront/operations', label: 'Storefront Operations', icon: <ShoppingBag size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['StorefrontAdmin', 'StorefrontOrders'], moduleKey: 'storefront_online_ordering' },
  { to: '/storefront/settings', label: 'Storefront Settings', icon: <Store size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['StorefrontSettings'], moduleKey: 'storefront_online_ordering' },
  { to: '/reports', label: 'Reports', icon: <BarChart3 size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['Reporting'], moduleKey: 'reporting_analytics' },
  { to: '/settings/integrations', label: 'Integrations', icon: <Plug size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['WebhookSubscriptions'], moduleKey: 'integrations_api_webhooks' },
  { to: '/settings/billing', label: 'Subscription & Billing', icon: <Receipt size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['TenantSubscription'] },
  { to: '/settings', label: 'Settings', icon: <Settings size={20} />, roles: ['Owner', 'Manager'], permissionControllers: ['Venues'] },
  { to: '/settings/security', label: 'Security', icon: <ShieldCheck size={20} />, permissionControllers: ['Mfa', 'OAuth'] },
  { to: '/settings/notifications', label: 'Notifications', icon: <Bell size={20} />, permissionControllers: ['Notifications'] },
];

export function Sidebar({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { user, logout } = useAuth();
  const { hasModule, entitlementUiMode } = useEntitlements();
  const location = useLocation();
  const [expandedGroups, setExpandedGroups] = useState<string[]>([]);
  const [permissionControllers, setPermissionControllers] = useState<string[]>([]);

  useEffect(() => {
    if (!user) {
      setPermissionControllers([]);
      return;
    }
    let cancelled = false;
    api.get<{ controller: string }[]>('/user-access/my-permissions')
      .then(items => {
        if (!cancelled) setPermissionControllers([...new Set(items.map(item => item.controller))]);
      })
      .catch(() => {
        if (!cancelled) setPermissionControllers([]);
      });
    return () => { cancelled = true; };
  }, [user?.tenantId, user?.email, user?.role, user?.jobRoles]);

  useEffect(() => {
    const activeGroup = navItems.find(item => item.children?.some(child => location.pathname.startsWith(child.to)));
    if (activeGroup) setExpandedGroups(previous => previous.includes(activeGroup.label) ? previous : [...previous, activeGroup.label]);
  }, [location.pathname]);

  const isLocked = (moduleKey?: string) => !!moduleKey && !hasModule(moduleKey);

  const toggleGroup = (label: string) => {
    setExpandedGroups(prev =>
      prev.includes(label) ? prev.filter(g => g !== label) : [...prev, label]
    );
  };

  const isActive = (to: string) => {
    if (to === '/') return location.pathname === '/';
    if (to === '/meal-booking') return location.pathname.startsWith(to);
    return location.pathname === to;
  };

  const isGroupActive = (item: NavItem) => {
    if (item.children) {
      return item.children.some(c => location.pathname.startsWith(c.to));
    }
    return isActive(item.to);
  };

  const filteredItems = navItems.filter(item => {
    if (item.moduleKey && !hasModule(item.moduleKey) && entitlementUiMode !== 'lock') return false;
    if (!user) return false;
    if (user.role === 'Owner') return true;
    if (item.permissionControllers) {
      return item.permissionControllers.some(controller => permissionControllers.includes(controller));
    }
    if (!item.roles && !item.jobRoles) return true;
    return (!!item.roles && item.roles.includes(user.role))
      || (!!item.jobRoles && item.jobRoles.some(role => user.jobRoles.includes(role)));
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
                      {item.children.filter(child => entitlementUiMode === 'lock' || !isLocked(child.moduleKey)).map(child => (
                        <NavLink
                          key={child.to}
                          to={child.to}
                          onClick={onClose}
                          className={`flex items-center justify-between px-3 py-2 rounded-lg text-sm transition-colors ${
                            isActive(child.to) ? 'bg-brand-600/20 text-brand-400' : isLocked(child.moduleKey) ? 'text-gray-500 hover:text-gray-300 hover:bg-gray-800' : 'text-gray-400 hover:text-white hover:bg-gray-800'
                          }`}
                          title={isLocked(child.moduleKey) ? 'Locked by subscription plan' : undefined}
                        >
                          <span>{child.label}</span>
                          {isLocked(child.moduleKey) && <LockIcon size={12} className="text-amber-400/80" />}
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
                    isActive(item.to) ? 'bg-brand-600 text-white' : isLocked(item.moduleKey) ? 'text-gray-500 hover:bg-gray-800 hover:text-gray-300' : 'text-gray-400 hover:bg-gray-800 hover:text-white'
                  }`}
                  title={isLocked(item.moduleKey) ? 'Locked by subscription plan' : undefined}
                >
                  {item.icon}
                  <span className="flex-1">{item.label}</span>
                  {isLocked(item.moduleKey) && <LockIcon size={14} className="text-amber-400/80" />}
                </NavLink>
              )}
            </div>
          ))}
        </nav>

        <div className="absolute bottom-0 left-0 right-0 p-3 border-t border-gray-800">
          <div className="flex items-center justify-between px-3 py-2">
            <div className="min-w-0">
              <p className="text-sm font-medium text-white truncate">{user?.email}</p>
              <p className="text-xs text-gray-400">{user?.role}</p>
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
  const { user } = useAuth();
  const { preference, setPreference } = useTheme();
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
        <div className="hidden sm:flex items-center gap-2 px-3 py-1.5 bg-gray-100 rounded-lg">
          <Timer size={14} className="text-gray-500" />
          <span className="text-sm text-gray-600">{new Date().toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })}</span>
        </div>
        <a href="/swagger" target="_blank" rel="noreferrer" className="hidden items-center gap-1.5 text-sm text-gray-600 hover:text-brand-600 md:flex" aria-label="Open API documentation">
          <ExternalLink size={16} />
          <span className="hidden sm:inline">API docs</span>
        </a>
        <label className="theme-control" title="Choose appearance">
          <span className="sr-only">Appearance</span>
          {preference === 'system' ? <Monitor size={16} aria-hidden="true" /> : preference === 'dark' ? <Moon size={16} aria-hidden="true" /> : <Sun size={16} aria-hidden="true" />}
          <select aria-label="Appearance preference" value={preference} onChange={event => setPreference(event.target.value as 'light' | 'dark' | 'system')}>
            <option value="system">System</option>
            <option value="light">Light</option>
            <option value="dark">Dark</option>
          </select>
        </label>
        <NotificationBell />
        <div className="flex items-center gap-2">
          <div className="w-8 h-8 bg-brand-100 rounded-full flex items-center justify-center">
            <span className="text-sm font-medium text-brand-700">{user?.email?.[0]?.toUpperCase()}</span>
          </div>
        </div>
      </div>
    </header>
  );
}
