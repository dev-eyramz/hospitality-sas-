import { NavLink, useLocation } from 'react-router-dom';
import {
  LayoutDashboard, Building2, Users, CalendarClock,
  Clock, CalendarOff, Package, UtensilsCrossed, ChefHat, ShoppingCart,
  CreditCard, Wallet, CalendarCheck, UsersRound, Armchair, BarChart3,
  Settings, ClipboardList, LogOut, ChevronDown, X, Menu, Timer, ShieldCheck,
  UserCircle, Award, Gift, Truck, Percent, Soup, Bell, BookOpen, UserCheck, Store, BedDouble, ExternalLink, Plug, Receipt, Tag, Layers, BadgePercent
} from 'lucide-react';
import { useState } from 'react';
import { useAuth } from '../../hooks/useAuth';
import { NotificationBell } from './NotificationBell';

interface NavItem {
  to: string;
  label: string;
  icon: React.ReactNode;
  roles?: string[];
  jobRoles?: string[];
  children?: { to: string; label: string }[];
}

const navItems: NavItem[] = [
  { to: '/', label: 'Dashboard', icon: <LayoutDashboard size={20} /> },
  { to: '/venues', label: 'Venues', icon: <Building2 size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/staff', label: 'Staff', icon: <Users size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['PayrollHr'] },
  { to: '/settings/users', label: 'User Access', icon: <UserCheck size={20} />, roles: ['Owner'] },
  {
    to: '/scheduling', label: 'Scheduling', icon: <CalendarClock size={20} />,
    roles: ['Owner', 'Manager'],
    children: [
      { to: '/scheduling/shifts', label: 'Shift Assignments' },
      { to: '/scheduling/templates', label: 'Shift Templates' },
      { to: '/scheduling/swaps', label: 'Shift Swaps' },
    ],
  },
  { to: '/time-clock', label: 'Time Clock', icon: <Clock size={20} /> },
  { to: '/time-off', label: 'Time Off', icon: <CalendarOff size={20} /> },
  { to: '/inventory', label: 'Inventory', icon: <Package size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'] },
  { to: '/inventory/categories', label: 'Inventory Categories', icon: <Layers size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'] },
  { to: '/menu', label: 'Menu Items', icon: <UtensilsCrossed size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'] },
  { to: '/menu/categories', label: 'Menu Categories', icon: <Tag size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'] },
  { to: '/kitchen', label: 'Kitchen', icon: <ChefHat size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['KitchenManager', 'KitchenStaff'] },
  { to: '/orders', label: 'Orders', icon: <ShoppingCart size={20} />, jobRoles: ['GeneralStaff', 'RestaurantOperations', 'Server', 'Bartender', 'Cashier'] },
  { to: '/promotions', label: 'Promotions', icon: <BadgePercent size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/payments', label: 'Payments', icon: <CreditCard size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Server', 'Cashier'] },
  { to: '/payroll', label: 'Payroll', icon: <Wallet size={20} />, roles: ['Owner'], jobRoles: ['PayrollHr'] },
  { to: '/tables', label: 'Dining Tables', icon: <Armchair size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Server', 'Host'] },
  { to: '/reservations', label: 'Reservations', icon: <CalendarCheck size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Host'] },
  { to: '/waitlist', label: 'Waitlist', icon: <UsersRound size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Host'] },
  { to: '/customers', label: 'Customers', icon: <UserCircle size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'] },
  { to: '/loyalty', label: 'Loyalty', icon: <Award size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations'] },
  { to: '/gift-cards', label: 'Gift Cards', icon: <Gift size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['RestaurantOperations', 'Cashier'] },
  { to: '/deliveries', label: 'Deliveries', icon: <Truck size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'] },
  { to: '/suppliers', label: 'Suppliers', icon: <Package size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['InventoryPurchasing'] },
  { to: '/hotel', label: 'Hotel PMS', icon: <BedDouble size={20} />, roles: ['Owner', 'Manager'], jobRoles: ['FrontDesk', 'Housekeeping', 'Finance'] },
  { to: '/finance', label: 'Finance', icon: <BookOpen size={20} />, roles: ['Owner'], jobRoles: ['Finance'] },
  { to: '/audit-log', label: 'Audit Log', icon: <ClipboardList size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/tax-rates', label: 'Tax Rates', icon: <Percent size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/meal-booking', label: 'Meal Booking', icon: <Soup size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/storefront/registrations', label: 'Storefront Signups', icon: <UserCheck size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/storefront/settings', label: 'Storefront Settings', icon: <Store size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/reports', label: 'Reports', icon: <BarChart3 size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/settings/integrations', label: 'Integrations', icon: <Plug size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/settings/billing', label: 'Subscription & Billing', icon: <Receipt size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/settings', label: 'Settings', icon: <Settings size={20} />, roles: ['Owner', 'Manager'] },
  { to: '/settings/security', label: 'Security', icon: <ShieldCheck size={20} /> },
  { to: '/settings/notifications', label: 'Notifications', icon: <Bell size={20} /> },
];

export function Sidebar({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { user, logout } = useAuth();
  const location = useLocation();
  const [expandedGroups, setExpandedGroups] = useState<string[]>([]);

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
    if (!item.roles && !item.jobRoles) return true;
    return !!user && (
      (!!item.roles && item.roles.includes(user.role))
      || (!!item.jobRoles && item.jobRoles.some(role => user.jobRoles.includes(role)))
    );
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
                      {item.children.map(child => (
                        <NavLink
                          key={child.to}
                          to={child.to}
                          onClick={onClose}
                          className={`block px-3 py-2 rounded-lg text-sm transition-colors ${
                            isActive(child.to) ? 'bg-brand-600/20 text-brand-400' : 'text-gray-400 hover:text-white hover:bg-gray-800'
                          }`}
                        >
                          {child.label}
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
                  {item.label}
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
  const location = useLocation();

  const getPageTitle = () => {
    const path = location.pathname;
    if (path === '/') return 'Dashboard';
    const item = navItems.find(i => path.startsWith(i.to) && i.to !== '/');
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
        <h1 className="text-xl font-semibold text-gray-900">{getPageTitle()}</h1>
      </div>
      <div className="flex items-center gap-4">
        <div className="hidden sm:flex items-center gap-2 px-3 py-1.5 bg-gray-100 rounded-lg">
          <Timer size={14} className="text-gray-500" />
          <span className="text-sm text-gray-600">{new Date().toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })}</span>
        </div>
        <a href="/swagger" target="_blank" rel="noreferrer" className="flex items-center gap-1.5 text-sm text-gray-600 hover:text-brand-600" aria-label="Open API documentation">
          <ExternalLink size={16} />
          <span className="hidden sm:inline">API docs</span>
        </a>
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
