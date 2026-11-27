import { NavLink, useLocation, Outlet } from 'react-router-dom';
import {
  LayoutDashboard, Building2, ScrollText, CreditCard, ArrowLeftRight,
  LogOut, X, Menu, Shield, Settings, Server, Plug, Receipt, ExternalLink, Wallet,
  Sun, Moon, Monitor,
} from 'lucide-react';
import { useState } from 'react';
import { usePlatformAdminAuth } from '../../hooks/usePlatformAdminAuth';
import { useTheme, type ThemePreference } from '../../hooks/useTheme';

interface NavItem {
  to: string;
  label: string;
  icon: React.ReactNode;
  description: string;
}

const navItems: NavItem[] = [
  { to: '/admin', label: 'Overview', icon: <LayoutDashboard size={18} />, description: 'Platform metrics' },
  { to: '/admin/tenants', label: 'Tenants', icon: <Building2 size={18} />, description: 'Manage organizations' },
  { to: '/admin/admins', label: 'Access', icon: <Shield size={18} />, description: 'Platform roles & accounts' },
  { to: '/admin/audit-log', label: 'Audit Log', icon: <ScrollText size={18} />, description: 'Activity trail' },
  { to: '/admin/payment-gateways', label: 'Gateways', icon: <CreditCard size={18} />, description: 'Payment providers' },
  { to: '/admin/payment-accounts', label: 'Payment Accounts', icon: <Wallet size={18} />, description: 'Tenant balances & transfers' },
  { to: '/admin/transactions', label: 'Transactions', icon: <ArrowLeftRight size={18} />, description: 'Platform collections & payouts' },
  { to: '/admin/integrations', label: 'Integrations', icon: <Plug size={18} />, description: 'Email, SMS, Maps' },
  { to: '/admin/billing', label: 'Billing', icon: <Receipt size={18} />, description: 'Subscriptions & revenue' },
  { to: '/admin/settings', label: 'Settings', icon: <Settings size={18} />, description: 'Platform config' },
];

export function PlatformAdminLayout() {
  const [sidebarOpen, setSidebarOpen] = useState(false);

  return (
    <div className="flex h-screen overflow-hidden bg-slate-100">
      <PlatformAdminSidebar open={sidebarOpen} onClose={() => setSidebarOpen(false)} />
      <div className="flex-1 flex flex-col overflow-hidden">
        <PlatformAdminHeader onMenuToggle={() => setSidebarOpen(true)} />
        <main className="app-main flex-1 overflow-y-auto p-4 lg:p-8">
          <Outlet />
        </main>
      </div>
    </div>
  );
}

export function PlatformAdminSidebar({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { admin, logout } = usePlatformAdminAuth();
  const location = useLocation();

  const isActive = (to: string) => {
    if (to === '/admin') return location.pathname === '/admin';
    return location.pathname.startsWith(to);
  };

  return (
    <>
      {open && (
        <div className="fixed inset-0 z-40 bg-black/60 lg:hidden" onClick={onClose} />
      )}
      <aside className={`fixed top-0 left-0 z-50 h-full w-72 transform transition-transform duration-200 ease-in-out lg:translate-x-0 lg:static lg:z-0 flex flex-col ${open ? 'translate-x-0' : '-translate-x-full'}`}
        style={{ background: 'linear-gradient(180deg, #1e1b4b 0%, #312e81 50%, #3730a3 100%)' }}
      >
        {/* Brand */}
        <div className="flex items-center gap-3 px-5 h-20 border-b border-white/10">
          <div className="w-10 h-10 bg-white/15 backdrop-blur-sm rounded-xl flex items-center justify-center border border-white/20">
            <Server size={20} className="text-indigo-200" />
          </div>
          <div>
            <span className="text-base font-bold text-white tracking-tight block leading-tight">Control Center</span>
            <span className="text-[11px] text-indigo-300 font-medium">Platform Administration</span>
          </div>
          <button onClick={onClose} className="lg:hidden ml-auto text-indigo-300 hover:text-white">
            <X size={20} />
          </button>
        </div>

        {/* Navigation */}
        <nav className="flex-1 overflow-y-auto py-6 px-4 space-y-1">
          <p className="text-[10px] font-bold text-indigo-400 uppercase tracking-widest px-3 mb-3">Navigation</p>
          {navItems.map(item => (
            <NavLink
              key={item.to}
              to={item.to}
              onClick={onClose}
              className={`flex items-start gap-3 px-3 py-3 rounded-xl text-sm transition-all duration-150 group ${
                isActive(item.to)
                  ? 'bg-white/15 text-white shadow-lg shadow-indigo-900/30'
                  : 'text-indigo-200/70 hover:bg-white/8 hover:text-white'
              }`}
            >
              <div className={`mt-0.5 ${isActive(item.to) ? 'text-indigo-300' : 'text-indigo-400/60 group-hover:text-indigo-300'}`}>
                {item.icon}
              </div>
              <div>
                <span className="font-medium block">{item.label}</span>
                <span className={`text-[11px] ${isActive(item.to) ? 'text-indigo-300/80' : 'text-indigo-400/50 group-hover:text-indigo-300/70'}`}>{item.description}</span>
              </div>
            </NavLink>
          ))}
        </nav>

        {/* Admin profile */}
        <div className="p-4 border-t border-white/10">
          <div className="flex items-center gap-3 px-2">
            <div className="w-9 h-9 bg-indigo-500/40 rounded-lg flex items-center justify-center border border-indigo-400/30">
              <Shield size={16} className="text-indigo-200" />
            </div>
            <div className="flex-1 min-w-0">
              <p className="text-sm font-medium text-white truncate">{admin?.email}</p>
              <p className="text-[11px] text-indigo-300">Super Admin</p>
            </div>
            <button onClick={logout} className="text-indigo-400 hover:text-red-300 transition-colors" title="Sign out">
              <LogOut size={16} />
            </button>
          </div>
        </div>
      </aside>
    </>
  );
}

export function PlatformAdminHeader({ onMenuToggle }: { onMenuToggle: () => void }) {
  const { admin } = usePlatformAdminAuth();
  const { preference, setPreference } = useTheme();
  const location = useLocation();

  const getPageTitle = () => {
    const path = location.pathname;
    if (path === '/admin') return 'Overview';
    const item = navItems.find(i => path.startsWith(i.to) && i.to !== '/admin');
    return item?.label || 'Page';
  };

  return (
    <header className="platform-admin-header sticky top-0 z-30 backdrop-blur-md border-b px-4 lg:px-8 h-16 flex items-center justify-between">
      <div className="flex items-center gap-4">
        <button onClick={onMenuToggle} className="lg:hidden text-slate-600 hover:text-slate-900">
          <Menu size={24} />
        </button>
        <div>
          <h1 className="text-lg font-semibold text-slate-800">{getPageTitle()}</h1>
          <p className="text-xs text-slate-400 -mt-0.5 hidden sm:block">Platform Administration</p>
        </div>
      </div>
      <div className="flex items-center gap-3">
        <label className="theme-control" title="Choose platform admin appearance">
          <span className="sr-only">Platform admin appearance</span>
          {preference === 'system' ? <Monitor size={16} aria-hidden="true" /> : preference === 'dark' ? <Moon size={16} aria-hidden="true" /> : <Sun size={16} aria-hidden="true" />}
          <select aria-label="Platform admin appearance preference" value={preference} onChange={event => setPreference(event.target.value as ThemePreference)}>
            <option value="system">System</option>
            <option value="light">Light</option>
            <option value="dark">Dark</option>
          </select>
        </label>
        <a href="/swagger" target="_blank" rel="noreferrer" className="flex items-center gap-1.5 px-3 py-1.5 text-sm text-slate-600 hover:text-indigo-700 rounded-lg hover:bg-indigo-50" aria-label="Open API documentation">
          <ExternalLink size={15} />
          <span className="hidden sm:inline">API docs</span>
        </a>
        <div className="flex items-center gap-2 px-3 py-1.5 bg-indigo-50 rounded-lg border border-indigo-200/60">
          <div className="w-2 h-2 bg-indigo-500 rounded-full animate-pulse" />
          <span className="text-xs font-semibold text-indigo-700 uppercase tracking-wide">Admin</span>
        </div>
        <div className="w-8 h-8 bg-indigo-100 rounded-lg flex items-center justify-center">
          <span className="text-sm font-semibold text-indigo-700">{admin?.email?.[0]?.toUpperCase()}</span>
        </div>
      </div>
    </header>
  );
}
