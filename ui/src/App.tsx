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
import { StorefrontOperationsPage } from './pages/storefront/StorefrontOperationsPage';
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
import { ModuleGate } from './components/entitlements/ModuleGate';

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
          <Route path="staff" element={<ModuleGate moduleKey="staff_hr_access"><StaffPage /></ModuleGate>} />
          <Route path="scheduling">
            <Route index element={<Navigate to="shifts" replace />} />
            <Route path="shifts" element={<ModuleGate moduleKey="time_scheduling_attendance"><ShiftsPage /></ModuleGate>} />
            <Route path="templates" element={<ModuleGate moduleKey="time_scheduling_attendance"><OperationalShiftsPage /></ModuleGate>} />
            <Route path="swaps" element={<ModuleGate moduleKey="time_scheduling_attendance"><ShiftSwapsPage /></ModuleGate>} />
          </Route>
          <Route path="time-clock" element={<ModuleGate moduleKey="time_scheduling_attendance"><TimeClockPage /></ModuleGate>} />
          <Route path="time-off" element={<ModuleGate moduleKey="time_scheduling_attendance"><TimeOffPage /></ModuleGate>} />
          <Route path="inventory" element={<ModuleGate moduleKey="inventory_stock"><InventoryPage /></ModuleGate>} />
          <Route path="inventory/categories" element={<ModuleGate moduleKey="inventory_stock"><InventoryCategoriesPage /></ModuleGate>} />
          <Route path="menu" element={<ModuleGate moduleKey="menu_catalog"><MenuItemsPage /></ModuleGate>} />
          <Route path="menu/categories" element={<ModuleGate moduleKey="menu_catalog"><MenuCategoriesPage /></ModuleGate>} />
          <Route path="kitchen" element={<ModuleGate moduleKey="kitchen_kds"><KitchenPage /></ModuleGate>} />
          <Route path="orders" element={<ModuleGate moduleKey="pos_orders"><OrdersPage /></ModuleGate>} />
          <Route path="promotions" element={<ModuleGate moduleKey="crm_loyalty_giftcards"><PromotionsPage /></ModuleGate>} />
          <Route path="payments" element={<ModuleGate moduleKey="pos_orders"><PaymentsPage /></ModuleGate>} />
          <Route path="payroll" element={<ModuleGate moduleKey="payroll_compliance"><PayrollPage /></ModuleGate>} />
          <Route path="reservations" element={<ModuleGate moduleKey="tables_reservations"><ReservationsPage /></ModuleGate>} />
          <Route path="waitlist" element={<ModuleGate moduleKey="tables_reservations"><WaitlistPage /></ModuleGate>} />
          <Route path="tables" element={<ModuleGate moduleKey="tables_reservations"><TablesPage /></ModuleGate>} />
          <Route path="customers" element={<ModuleGate moduleKey="crm_loyalty_giftcards"><CustomersPage /></ModuleGate>} />
          <Route path="loyalty" element={<ModuleGate moduleKey="crm_loyalty_giftcards"><LoyaltyPage /></ModuleGate>} />
          <Route path="gift-cards" element={<ModuleGate moduleKey="crm_loyalty_giftcards"><GiftCardsPage /></ModuleGate>} />
          <Route path="deliveries" element={<ModuleGate moduleKey="delivery_fulfillment"><DeliveriesPage /></ModuleGate>} />
          <Route path="suppliers" element={<ModuleGate moduleKey="procurement_suppliers"><SuppliersPage /></ModuleGate>} />
          <Route path="finance" element={<ModuleGate moduleKey="finance_accounting"><FinancePage /></ModuleGate>} />
          <Route path="audit-log" element={<ModuleGate moduleKey="audit_compliance_logs"><AuditLogsPage /></ModuleGate>} />
          <Route path="hotel" element={<ModuleGate moduleKey="hotel_pms"><HotelPmsPage /></ModuleGate>} />
          <Route path="tax-rates" element={<ModuleGate moduleKey="finance_accounting"><TaxRatesPage /></ModuleGate>} />
          <Route path="meal-booking/*" element={<ModuleGate moduleKey="corporate_meal_portal"><MealBookingPage /></ModuleGate>} />
          <Route path="reports" element={<ModuleGate moduleKey="reporting_analytics"><ReportsPage /></ModuleGate>} />
          <Route path="settings" element={<SettingsPage />} />
          <Route path="settings/integrations" element={<ModuleGate moduleKey="integrations_api_webhooks"><IntegrationsPage /></ModuleGate>} />
          <Route path="settings/billing" element={<SubscriptionPage />} />
          <Route path="settings/users" element={<ModuleGate moduleKey="staff_hr_access"><UserAccessPage /></ModuleGate>} />
          <Route path="settings/security" element={<SecuritySettingsPage />} />
          <Route path="settings/notifications" element={<NotificationPreferencesPage />} />
          <Route path="storefront/registrations" element={<ModuleGate moduleKey="storefront_online_ordering"><StorefrontRegistrationsPage /></ModuleGate>} />
          <Route path="storefront/operations" element={<ModuleGate moduleKey="storefront_online_ordering"><StorefrontOperationsPage /></ModuleGate>} />
          <Route path="storefront/settings" element={<ModuleGate moduleKey="storefront_online_ordering"><StorefrontSettingsPage /></ModuleGate>} />
        </Route>

        {/* Catch-all redirect */}
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
      </PlatformAdminAuthProvider>
    </AuthProvider>
  );
}
