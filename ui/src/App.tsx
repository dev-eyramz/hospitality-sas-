import { Routes, Route, Navigate } from 'react-router-dom';
import { AuthProvider, useAuth } from './hooks/useAuth';
import { PlatformAdminAuthProvider, usePlatformAdminAuth } from './hooks/usePlatformAdminAuth';
import { AppLayout } from './components/layout/AppLayout';
import { LoginPage, RegisterPage, OAuthCallbackPage } from './pages/auth/AuthPages';
import { DashboardPage } from './pages/dashboard/DashboardPage';
import { VenuesPage } from './pages/venues/VenuesPage';
import { StaffPage } from './pages/staff/StaffPage';
import { ShiftsPage, ShiftSwapsPage } from './pages/shifts/ShiftsPages';
import { OperationalShiftsPage } from './pages/shifts/OperationalShiftsPage';
import { TimeClockPage } from './pages/time-clock/TimeClockPage';
import { TimeOffPage } from './pages/time-off/TimeOffPage';
import { InventoryPage } from './pages/inventory/InventoryPage';
import { InventoryCategoriesPage, MenuCategoriesPage } from './pages/catalog/CategoriesPages';
import { MenuItemsPage } from './pages/menu/MenuPage';
import { KitchenPage } from './pages/kitchen/KitchenPage';
import { OrdersPage } from './pages/orders/OrdersPage';
import { PromotionsPage } from './pages/promotions/PromotionsPage';
import { PaymentsPage } from './pages/payments/PaymentsPage';
import { PayrollPage } from './pages/payroll/PayrollPage';
import { ReservationsPage } from './pages/reservations/ReservationsPage';
import { WaitlistPage } from './pages/waitlist/WaitlistPage';
import { TablesPage } from './pages/tables/TablesPage';
import { ReportsPage } from './pages/reports/ReportsPage';
import { SettingsPage } from './pages/settings/SettingsPage';
import { CustomersPage } from './pages/customers/CustomersPage';
import { LoyaltyPage } from './pages/loyalty/LoyaltyPage';
import { GiftCardsPage } from './pages/gift-cards/GiftCardsPage';
import { DeliveriesPage } from './pages/deliveries/DeliveriesPage';
import { SuppliersPage } from './pages/suppliers/SuppliersPage';
import { FinancePage } from './pages/finance/FinancePage';
import { HotelPmsPage } from './pages/hotel/HotelPmsPage';
import { TaxRatesPage } from './pages/tax-rates/TaxRatesPage';
import MealBookingPage from './pages/meal-booking/MealBookingPage';
import MealPortalPage from './pages/meal-booking/MealPortalPage';
import { SecuritySettingsPage } from './pages/settings/SecuritySettingsPage';
import { NotificationPreferencesPage } from './pages/settings/NotificationPreferencesPage';
import { UserAccessPage } from './pages/settings/UserAccessPage';
import { IntegrationsPage } from './pages/settings/IntegrationsPage';
import { SubscriptionPage } from './pages/settings/SubscriptionPage';
import { AuditLogsPage } from './pages/audit/AuditLogsPage';
import { StorefrontRegistrationsPage } from './pages/storefront/StorefrontRegistrationsPage';
import { StorefrontSettingsPage } from './pages/storefront/StorefrontSettingsPage';
import { PlatformAdminLayout } from './pages/platform-admin/PlatformAdminLayout';
import { PlatformAdminLoginPage } from './pages/platform-admin/PlatformAdminLoginPage';
import { PlatformAdminBillingPage } from './pages/platform-admin/PlatformAdminBillingPage';
import { PlatformAdminPaymentAccountsPage } from './pages/platform-admin/PlatformAdminPaymentAccountsPage';
import {
  PlatformAdminDashboardPage,
  PlatformAdminTenantsPage,
  PlatformAdminAdminsPage,
  PlatformAdminAuditLogPage,
  PlatformAdminPaymentGatewaysPage,
  PlatformAdminIntegrationsPage,
  PlatformAdminSettingsPage,
} from './pages/platform-admin/PlatformAdminPages';
import type { ReactNode } from 'react';

function ProtectedRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = useAuth();
  if (!isAuthenticated) return <Navigate to="/login" replace />;
  return <>{children}</>;
}

function PublicRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = useAuth();
  if (isAuthenticated) return <Navigate to="/" replace />;
  return <>{children}</>;
}

function PlatformAdminProtectedRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = usePlatformAdminAuth();
  if (!isAuthenticated) return <Navigate to="/admin/login" replace />;
  return <>{children}</>;
}

function PlatformAdminPublicRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = usePlatformAdminAuth();
  if (isAuthenticated) return <Navigate to="/admin" replace />;
  return <>{children}</>;
}

export default function App() {
  return (
    <AuthProvider>
      <PlatformAdminAuthProvider>
        <Routes>
          {/* Public auth routes */}
          <Route path="/login" element={<PublicRoute><LoginPage /></PublicRoute>} />
          <Route path="/register" element={<PublicRoute><RegisterPage /></PublicRoute>} />
          <Route path="/meal-portal" element={<MealPortalPage />} />
          <Route path="/auth/callback/google" element={<PublicRoute><OAuthCallbackPage provider="google" /></PublicRoute>} />
          <Route path="/auth/callback/apple" element={<PublicRoute><OAuthCallbackPage provider="apple" /></PublicRoute>} />

          {/* Platform admin auth */}
          <Route path="/admin/login" element={<PlatformAdminPublicRoute><PlatformAdminLoginPage /></PlatformAdminPublicRoute>} />

          {/* Platform admin routes */}
          <Route path="/admin" element={<PlatformAdminProtectedRoute><PlatformAdminLayout /></PlatformAdminProtectedRoute>}>
            <Route index element={<PlatformAdminDashboardPage />} />
            <Route path="tenants" element={<PlatformAdminTenantsPage />} />
            <Route path="admins" element={<PlatformAdminAdminsPage />} />
            <Route path="audit-log" element={<PlatformAdminAuditLogPage />} />
            <Route path="payment-gateways" element={<PlatformAdminPaymentGatewaysPage />} />
            <Route path="payment-accounts" element={<PlatformAdminPaymentAccountsPage />} />
            <Route path="integrations" element={<PlatformAdminIntegrationsPage />} />
            <Route path="billing" element={<PlatformAdminBillingPage />} />
            <Route path="settings" element={<PlatformAdminSettingsPage />} />
          </Route>

          {/* Protected app routes */}
          <Route path="/" element={<ProtectedRoute><AppLayout /></ProtectedRoute>}>
          <Route index element={<DashboardPage />} />
          <Route path="venues" element={<VenuesPage />} />
          <Route path="staff" element={<StaffPage />} />
          <Route path="scheduling">
            <Route index element={<Navigate to="shifts" replace />} />
            <Route path="shifts" element={<ShiftsPage />} />
            <Route path="templates" element={<OperationalShiftsPage />} />
            <Route path="swaps" element={<ShiftSwapsPage />} />
          </Route>
          <Route path="time-clock" element={<TimeClockPage />} />
          <Route path="time-off" element={<TimeOffPage />} />
          <Route path="inventory" element={<InventoryPage />} />
          <Route path="inventory/categories" element={<InventoryCategoriesPage />} />
          <Route path="menu" element={<MenuItemsPage />} />
          <Route path="menu/categories" element={<MenuCategoriesPage />} />
          <Route path="kitchen" element={<KitchenPage />} />
          <Route path="orders" element={<OrdersPage />} />
          <Route path="promotions" element={<PromotionsPage />} />
          <Route path="payments" element={<PaymentsPage />} />
          <Route path="payroll" element={<PayrollPage />} />
          <Route path="reservations" element={<ReservationsPage />} />
          <Route path="waitlist" element={<WaitlistPage />} />
          <Route path="tables" element={<TablesPage />} />
          <Route path="customers" element={<CustomersPage />} />
          <Route path="loyalty" element={<LoyaltyPage />} />
          <Route path="gift-cards" element={<GiftCardsPage />} />
          <Route path="deliveries" element={<DeliveriesPage />} />
          <Route path="suppliers" element={<SuppliersPage />} />
          <Route path="finance" element={<FinancePage />} />
          <Route path="audit-log" element={<AuditLogsPage />} />
          <Route path="hotel" element={<HotelPmsPage />} />
          <Route path="tax-rates" element={<TaxRatesPage />} />
          <Route path="meal-booking/*" element={<MealBookingPage />} />
          <Route path="reports" element={<ReportsPage />} />
          <Route path="settings" element={<SettingsPage />} />
          <Route path="settings/integrations" element={<IntegrationsPage />} />
          <Route path="settings/billing" element={<SubscriptionPage />} />
          <Route path="settings/users" element={<UserAccessPage />} />
          <Route path="settings/security" element={<SecuritySettingsPage />} />
          <Route path="settings/notifications" element={<NotificationPreferencesPage />} />
          <Route path="storefront/registrations" element={<StorefrontRegistrationsPage />} />
          <Route path="storefront/settings" element={<StorefrontSettingsPage />} />
        </Route>

        {/* Catch-all redirect */}
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
      </PlatformAdminAuthProvider>
    </AuthProvider>
  );
}
