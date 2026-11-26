import { useState } from 'react';
import { Outlet } from 'react-router-dom';
import { Sidebar, Header } from './Sidebar';
import { EntitlementsProvider } from '../../hooks/useEntitlements';

export function AppLayout() {
  const [sidebarOpen, setSidebarOpen] = useState(false);

  return (
    <EntitlementsProvider>
      <div className="flex h-dvh overflow-hidden bg-gray-50">
        <Sidebar open={sidebarOpen} onClose={() => setSidebarOpen(false)} />
        <div className="flex-1 flex flex-col overflow-hidden">
          <Header onMenuToggle={() => setSidebarOpen(true)} />
          <main className="app-main min-w-0 flex-1 overflow-y-auto px-4 py-5 sm:px-6 lg:px-8 lg:py-7">
            <Outlet />
          </main>
        </div>
      </div>
    </EntitlementsProvider>
  );
}
