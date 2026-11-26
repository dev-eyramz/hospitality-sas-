import { Routes, Route, Navigate } from 'react-router-dom';
import { AuthProvider, useAuth } from './hooks/useAuth';
import { PlatformAdminAuthProvider, usePlatformAdminAuth } from './hooks/usePlatformAdminAuth';
import { AppLayout } from './components/layout/AppLayout';
import { lazy, Suspense, type ReactNode } from 'react';
import { PlatformAdminLayout } from './pages/platform-admin/PlatformAdminLayout';
import { ModuleGate } from './components/entitlements/ModuleGate';

const LoginPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.LoginPage })));
const RegisterPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.RegisterPage })));
const OAuthCallbackPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.OAuthCallbackPage })));
const DashboardPage = lazy(() => import('./pages/dashboard/DashboardPage').then(module => ({ default: module.DashboardPage })));
const VenuesPage = lazy(() => import('./pages/venues/VenuesPage').then(module => ({ default: module.VenuesPage })));
const StaffPage = lazy(() => import('./pages/staff/StaffPage').then(module => ({ default: module.StaffPage })));
const ShiftsPage = lazy(() => import('./pages/shifts/ShiftsPages').then(module => ({ default: module.ShiftsPage })));
const ShiftSwapsPage = lazy(() => import('./pages/shifts/ShiftsPages').then(module => ({ default: module.ShiftSwapsPage })));
const OperationalShiftsPage = lazy(() => import('./pages/shifts/OperationalShiftsPage').then(module => ({ default: module.OperationalShiftsPage })));
const TimeClockPage = lazy(() => import('./pages/time-clock/TimeClockPage').then(module => ({ default: module.TimeClockPage })));
const TimeOffPage = lazy(() => import('./pages/time-off/TimeOffPage').then(module => ({ default: module.TimeOffPage })));
const InventoryPage = lazy(() => import('./pages/inventory/InventoryPage').then(module => ({ default: module.InventoryPage })));
const InventoryCategoriesPage = lazy(() => import('./pages/catalog/CategoriesPages').then(module => ({ default: module.InventoryCategoriesPage })));
const MenuCategoriesPage = lazy(() => import('./pages/catalog/CategoriesPages').then(module => ({ default: module.MenuCategoriesPage })));
const MenuItemsPage = lazy(() => import('./pages/menu/MenuPage').then(module => ({ default: module.MenuItemsPage })));
const KitchenPage = lazy(() => import('./pages/kitchen/KitchenPage').then(module => ({ default: module.KitchenPage })));
const OrdersPage = lazy(() => import('./pages/orders/OrdersPage').then(module => ({ default: module.OrdersPage })));
const PromotionsPage = lazy(() => import('./pages/promotions/PromotionsPage').then(module => ({ default: module.PromotionsPage })));
const PaymentsPage = lazy(() => import('./pages/payments/PaymentsPage').then(module => ({ default: module.PaymentsPage })));
const PayrollPage = lazy(() => import('./pages/payroll/PayrollPage').then(module => ({ default: module.PayrollPage })));
const ReservationsPage = lazy(() => import('./pages/reservations/ReservationsPage').then(module => ({ default: module.ReservationsPage })));
const WaitlistPage = lazy(() => import('./pages/waitlist/WaitlistPage').then(module => ({ default: module.WaitlistPage })));
const TablesPage = lazy(() => import('./pages/tables/TablesPage').then(module => ({ default: module.TablesPage })));
const ReportsPage = lazy(() => import('./pages/reports/ReportsPage').then(module => ({ default: module.ReportsPage })));
const SettingsPage = lazy(() => import('./pages/settings/SettingsPage').then(module => ({ default: module.SettingsPage })));
const CustomersPage = lazy(() => import('./pages/customers/CustomersPage').then(module => ({ default: module.CustomersPage })));
const LoyaltyPage = lazy(() => import('./pages/loyalty/LoyaltyPage').then(module => ({ default: module.LoyaltyPage })));
const GiftCardsPage = lazy(() => import('./pages/gift-cards/GiftCardsPage').then(module => ({ default: module.GiftCardsPage })));
const DeliveriesPage = lazy(() => import('./pages/deliveries/DeliveriesPage').then(module => ({ default: module.DeliveriesPage })));
const DeliveryRiderPortalPage = lazy(() => import('./pages/deliveries/DeliveryRiderPortalPage').then(module => ({ default: module.DeliveryRiderPortalPage })));
const SuppliersPage = lazy(() => import('./pages/suppliers/SuppliersPage').then(module => ({ default: module.SuppliersPage })));
const FinancePage = lazy(() => import('./pages/finance/FinancePage').then(module => ({ default: module.FinancePage })));
const HotelPmsPage = lazy(() => import('./pages/hotel/HotelPmsPage').then(module => ({ default: module.HotelPmsPage })));
const TaxRatesPage = lazy(() => import('./pages/tax-rates/TaxRatesPage').then(module => ({ default: module.TaxRatesPage })));
const MealBookingPage = lazy(() => import('./pages/meal-booking/MealBookingPage'));
const MealPortalPage = lazy(() => import('./pages/meal-booking/MealPortalPage'));
const SecuritySettingsPage = lazy(() => import('./pages/settings/SecuritySettingsPage').then(module => ({ default: module.SecuritySettingsPage })));
const NotificationPreferencesPage = lazy(() => import('./pages/settings/NotificationPreferencesPage').then(module => ({ default: module.NotificationPreferencesPage })));
const UserAccessPage = lazy(() => import('./pages/settings/UserAccessPage').then(module => ({ default: module.UserAccessPage })));
const IntegrationsPage = lazy(() => import('./pages/settings/IntegrationsPage').then(module => ({ default: module.IntegrationsPage })));
const SubscriptionPage = lazy(() => import('./pages/settings/SubscriptionPage').then(module => ({ default: module.SubscriptionPage })));
const AuditLogsPage = lazy(() => import('./pages/audit/AuditLogsPage').then(module => ({ default: module.AuditLogsPage })));
const StorefrontRegistrationsPage = lazy(() => import('./pages/storefront/StorefrontRegistrationsPage').then(module => ({ default: module.StorefrontRegistrationsPage })));
const StorefrontOperationsPage = lazy(() => import('./pages/storefront/StorefrontOperationsPage').then(module => ({ default: module.StorefrontOperationsPage })));
const StorefrontSettingsPage = lazy(() => import('./pages/storefront/StorefrontSettingsPage').then(module => ({ default: module.StorefrontSettingsPage })));
const PlatformAdminLoginPage = lazy(() => import('./pages/platform-admin/PlatformAdminLoginPage').then(module => ({ default: module.PlatformAdminLoginPage })));
const PlatformAdminBillingPage = lazy(() => import('./pages/platform-admin/PlatformAdminBillingPage').then(module => ({ default: module.PlatformAdminBillingPage })));
const PlatformAdminPaymentAccountsPage = lazy(() => import('./pages/platform-admin/PlatformAdminPaymentAccountsPage').then(module => ({ default: module.PlatformAdminPaymentAccountsPage })));
const PlatformAdminDashboardPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminDashboardPage })));
const PlatformAdminTenantsPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminTenantsPage })));
const PlatformAdminAdminsPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminAdminsPage })));
const PlatformAdminAuditLogPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminAuditLogPage })));
const PlatformAdminPaymentGatewaysPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminPaymentGatewaysPage })));
const PlatformAdminIntegrationsPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminIntegrationsPage })));
const PlatformAdminSettingsPage = lazy(() => import('./pages/platform-admin/PlatformAdminPages').then(module => ({ default: module.PlatformAdminSettingsPage })));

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
        <Suspense fallback={<div role="status" className="p-6 text-center text-sm text-gray-500">Loading page…</div>}>
        <Routes>
          {/* Public auth routes */}
          <Route path="/rider" element={<DeliveryRiderPortalPage />} />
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
        </Suspense>
      </PlatformAdminAuthProvider>
    </AuthProvider>
  );
}
