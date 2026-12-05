import { Routes, Route, Navigate } from 'react-router-dom';
import { AuthProvider, useAuth } from './hooks/useAuth';
import { PlatformAdminAuthProvider, usePlatformAdminAuth } from './hooks/usePlatformAdminAuth';
import { AppLayout } from './components/layout/AppLayout';
import { lazy, Suspense, type ReactNode } from 'react';
import { PlatformAdminLayout } from './pages/platform-admin/PlatformAdminLayout';
import { ModuleGate } from './components/entitlements/ModuleGate';
import { PermissionGate } from './components/authorization/PermissionGate';

const LoginPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.LoginPage })));
const RegisterPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.RegisterPage })));
const ForgotPasswordPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.ForgotPasswordPage })));
const ResetPasswordPage = lazy(() => import('./pages/auth/AuthPages').then(module => ({ default: module.ResetPasswordPage })));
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
const CatalogImportsPage = lazy(() => import('./pages/catalog/CatalogImportsPage').then(module => ({ default: module.CatalogImportsPage })));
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
const CustomerCommunicationsPage = lazy(() => import('./pages/customers/CustomerCommunicationsPage').then(module => ({ default: module.CustomerCommunicationsPage })));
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
const EntityAdminPortalPage = lazy(() => import('./pages/meal-booking/EntityAdminPortalPage'));
const SecuritySettingsPage = lazy(() => import('./pages/settings/SecuritySettingsPage').then(module => ({ default: module.SecuritySettingsPage })));
const NotificationPreferencesPage = lazy(() => import('./pages/settings/NotificationPreferencesPage').then(module => ({ default: module.NotificationPreferencesPage })));
const UserAccessPage = lazy(() => import('./pages/settings/UserAccessPage').then(module => ({ default: module.UserAccessPage })));
const UserProfilePage = lazy(() => import('./pages/settings/UserProfilePage').then(module => ({ default: module.UserProfilePage })));
const IntegrationsPage = lazy(() => import('./pages/settings/IntegrationsPage').then(module => ({ default: module.IntegrationsPage })));
const TenantTransactionsPage = lazy(() => import('./pages/settings/IntegrationsPage').then(module => ({ default: module.TenantTransactionsPage })));
const SubscriptionPage = lazy(() => import('./pages/settings/SubscriptionPage').then(module => ({ default: module.SubscriptionPage })));
const AuditLogsPage = lazy(() => import('./pages/audit/AuditLogsPage').then(module => ({ default: module.AuditLogsPage })));
const StorefrontRegistrationsPage = lazy(() => import('./pages/storefront/StorefrontRegistrationsPage').then(module => ({ default: module.StorefrontRegistrationsPage })));
const StorefrontOperationsPage = lazy(() => import('./pages/storefront/StorefrontOperationsPage').then(module => ({ default: module.StorefrontOperationsPage })));
const StorefrontDashboardPage = lazy(() => import('./pages/storefront/StorefrontDashboardPage').then(module => ({ default: module.StorefrontDashboardPage })));
const StorefrontSettingsPage = lazy(() => import('./pages/storefront/StorefrontSettingsPage').then(module => ({ default: module.StorefrontSettingsPage })));
const PlatformAdminLoginPage = lazy(() => import('./pages/platform-admin/PlatformAdminLoginPage').then(module => ({ default: module.PlatformAdminLoginPage })));
const PlatformAdminBillingPage = lazy(() => import('./pages/platform-admin/PlatformAdminBillingPage').then(module => ({ default: module.PlatformAdminBillingPage })));
const PlatformAdminTransactionsPage = lazy(() => import('./pages/platform-admin/PlatformAdminBillingPage').then(module => ({ default: module.PlatformAdminTransactionsPage })));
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
  const { isAuthenticated, isReady } = usePlatformAdminAuth();
  if (!isReady) return <div role="status" className="p-6 text-center text-sm text-gray-500">Restoring admin session...</div>;
  if (!isAuthenticated) return <Navigate to="/admin/login" replace />;
  return <>{children}</>;
}

function PlatformAdminPublicRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated, isReady } = usePlatformAdminAuth();
  if (!isReady) return <div role="status" className="p-6 text-center text-sm text-gray-500">Restoring admin session...</div>;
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
          <Route path="/forgot-password" element={<PublicRoute><ForgotPasswordPage /></PublicRoute>} />
          <Route path="/reset-password" element={<ResetPasswordPage />} />
          <Route path="/meal-portal/admin" element={<EntityAdminPortalPage />} />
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
            <Route path="transactions" element={<PlatformAdminTransactionsPage />} />
            <Route path="integrations" element={<PlatformAdminIntegrationsPage />} />
            <Route path="billing" element={<PlatformAdminBillingPage />} />
            <Route path="settings" element={<PlatformAdminSettingsPage />} />
          </Route>

          {/* Protected app routes */}
          <Route path="/" element={<ProtectedRoute><AppLayout /></ProtectedRoute>}>
          <Route index element={<DashboardPage />} />
          <Route path="venues" element={<PermissionGate controllers="Venues"><VenuesPage /></PermissionGate>} />
          <Route path="staff" element={<PermissionGate controllers="StaffMembers"><ModuleGate moduleKey="staff_hr_access"><StaffPage /></ModuleGate></PermissionGate>} />
          <Route path="scheduling">
            <Route index element={<Navigate to="shifts" replace />} />
            <Route path="shifts" element={<PermissionGate controllers="ShiftAssignments"><ModuleGate moduleKey="time_scheduling_attendance"><ShiftsPage /></ModuleGate></PermissionGate>} />
            <Route path="templates" element={<PermissionGate controllers="OperationalShifts"><ModuleGate moduleKey="time_scheduling_attendance"><OperationalShiftsPage /></ModuleGate></PermissionGate>} />
            <Route path="swaps" element={<PermissionGate controllers="ShiftSwaps"><ModuleGate moduleKey="time_scheduling_attendance"><ShiftSwapsPage /></ModuleGate></PermissionGate>} />
          </Route>
          <Route path="time-clock" element={<PermissionGate controllers="TimeClock"><ModuleGate moduleKey="time_scheduling_attendance"><TimeClockPage /></ModuleGate></PermissionGate>} />
          <Route path="time-off" element={<PermissionGate controllers="TimeOff"><ModuleGate moduleKey="time_scheduling_attendance"><TimeOffPage /></ModuleGate></PermissionGate>} />
          <Route path="inventory" element={<PermissionGate controllers={['Inventory', 'InventoryCounts']}><ModuleGate moduleKey="inventory_stock"><InventoryPage /></ModuleGate></PermissionGate>} />
          <Route path="catalog/imports" element={<CatalogImportsPage />} />
          <Route path="inventory/categories" element={<PermissionGate controllers="InventoryCategories"><ModuleGate moduleKey="inventory_stock"><InventoryCategoriesPage /></ModuleGate></PermissionGate>} />
          <Route path="menu" element={<PermissionGate controllers="MenuItems"><ModuleGate moduleKey="menu_catalog"><MenuItemsPage /></ModuleGate></PermissionGate>} />
          <Route path="menu/categories" element={<PermissionGate controllers="MenuCategories"><ModuleGate moduleKey="menu_catalog"><MenuCategoriesPage /></ModuleGate></PermissionGate>} />
          <Route path="kitchen" element={<PermissionGate controllers="Kitchen"><ModuleGate moduleKey="kitchen_kds"><KitchenPage /></ModuleGate></PermissionGate>} />
          <Route path="pos" element={<PermissionGate controllers="Orders"><ModuleGate moduleKey="pos_orders"><OrdersPage openPointOfSaleOnLoad /></ModuleGate></PermissionGate>} />
          <Route path="orders" element={<PermissionGate controllers="Orders"><ModuleGate moduleKey="pos_orders"><OrdersPage /></ModuleGate></PermissionGate>} />
          <Route path="promotions" element={<PermissionGate controllers="Promotions"><ModuleGate moduleKey="crm_loyalty_giftcards"><PromotionsPage /></ModuleGate></PermissionGate>} />
          <Route path="payments" element={<PermissionGate controllers="Payments"><ModuleGate moduleKey="pos_orders"><PaymentsPage /></ModuleGate></PermissionGate>} />
          <Route path="transactions" element={<PermissionGate controllers="TenantPaymentAccounts"><ModuleGate moduleKey="finance_accounting"><TenantTransactionsPage /></ModuleGate></PermissionGate>} />
          <Route path="payroll" element={<PermissionGate controllers="Payroll"><ModuleGate moduleKey="payroll_compliance"><PayrollPage /></ModuleGate></PermissionGate>} />
          <Route path="reservations" element={<PermissionGate controllers="Reservations"><ModuleGate moduleKey="tables_reservations"><ReservationsPage /></ModuleGate></PermissionGate>} />
          <Route path="waitlist" element={<PermissionGate controllers="Waitlist"><ModuleGate moduleKey="tables_reservations"><WaitlistPage /></ModuleGate></PermissionGate>} />
          <Route path="tables" element={<PermissionGate controllers={['DiningTables', 'DiningSections']}><ModuleGate moduleKey="tables_reservations"><TablesPage /></ModuleGate></PermissionGate>} />
          <Route path="customers" element={<PermissionGate controllers="Customers"><ModuleGate moduleKey="crm_loyalty_giftcards"><CustomersPage /></ModuleGate></PermissionGate>} />
          <Route path="customer-communications" element={<PermissionGate controllers="Customers"><ModuleGate moduleKey="crm_loyalty_giftcards"><CustomerCommunicationsPage /></ModuleGate></PermissionGate>} />
          <Route path="loyalty" element={<PermissionGate controllers="Loyalty"><ModuleGate moduleKey="crm_loyalty_giftcards"><LoyaltyPage /></ModuleGate></PermissionGate>} />
          <Route path="gift-cards" element={<PermissionGate controllers="GiftCards"><ModuleGate moduleKey="crm_loyalty_giftcards"><GiftCardsPage /></ModuleGate></PermissionGate>} />
          <Route path="deliveries" element={<PermissionGate controllers="Deliveries"><ModuleGate moduleKey="delivery_fulfillment"><DeliveriesPage /></ModuleGate></PermissionGate>} />
          <Route path="suppliers" element={<PermissionGate controllers="Suppliers"><ModuleGate moduleKey="procurement_suppliers"><SuppliersPage /></ModuleGate></PermissionGate>} />
          <Route path="finance" element={<PermissionGate controllers="Finance"><ModuleGate moduleKey="finance_accounting"><FinancePage /></ModuleGate></PermissionGate>} />
          <Route path="audit-log" element={<PermissionGate controllers="AuditLogs"><ModuleGate moduleKey="audit_compliance_logs"><AuditLogsPage /></ModuleGate></PermissionGate>} />
          <Route path="hotel" element={<PermissionGate controllers="HotelPms"><ModuleGate moduleKey="hotel_pms"><HotelPmsPage /></ModuleGate></PermissionGate>} />
          <Route path="tax-rates" element={<PermissionGate controllers="TaxRates"><ModuleGate moduleKey="finance_accounting"><TaxRatesPage /></ModuleGate></PermissionGate>} />
          <Route path="meal-booking/*" element={<PermissionGate controllers={['ContractEntities', 'MealPortal', 'ContractMealPlans', 'MealTypeOptions']}><ModuleGate moduleKey="corporate_meal_portal"><MealBookingPage /></ModuleGate></PermissionGate>} />
          <Route path="reports" element={<PermissionGate controllers="Reporting"><ModuleGate moduleKey="reporting_analytics"><ReportsPage /></ModuleGate></PermissionGate>} />
          <Route path="settings" element={<PermissionGate actions={[{ controller: 'TaxRates', action: 'List' }]}><SettingsPage /></PermissionGate>} />
          <Route path="settings/profile" element={<UserProfilePage />} />
          <Route path="settings/integrations" element={<PermissionGate controllers={['WebhookSubscriptions', 'StorefrontChannels']}><IntegrationsPage /></PermissionGate>} />
          <Route path="settings/billing" element={<SubscriptionPage />} />
          <Route path="settings/users" element={<PermissionGate actions={[{ controller: 'TenantJobRolePermissions', action: 'ListRoles' }, { controller: 'Auth', action: 'ListUsers' }, { controller: 'Auth', action: 'InviteUser', httpMethod: 'POST' }]}><ModuleGate moduleKey="staff_hr_access"><UserAccessPage /></ModuleGate></PermissionGate>} />
          <Route path="settings/security" element={<PermissionGate controllers={['Mfa', 'OAuth']}><SecuritySettingsPage /></PermissionGate>} />
          <Route path="settings/notifications" element={<PermissionGate controllers="Notifications"><NotificationPreferencesPage /></PermissionGate>} />
          <Route path="storefront/registrations" element={<PermissionGate controllers={['StorefrontRegistrationFiles', 'StorefrontAdmin']}><ModuleGate moduleKey="storefront_online_ordering"><StorefrontRegistrationsPage /></ModuleGate></PermissionGate>} />
          <Route path="storefront" element={<PermissionGate controllers="StorefrontAdmin"><ModuleGate moduleKey="storefront_online_ordering"><StorefrontDashboardPage /></ModuleGate></PermissionGate>} />
          <Route path="storefront/operations" element={<PermissionGate controllers={['StorefrontAdmin', 'StorefrontOrders', 'StorefrontSettings']}><ModuleGate moduleKey="storefront_online_ordering"><StorefrontOperationsPage /></ModuleGate></PermissionGate>} />
          <Route path="storefront/settings" element={<PermissionGate actions={[{ controller: 'StorefrontSettings', action: 'Put', httpMethod: 'PUT' }]}><ModuleGate moduleKey="storefront_online_ordering"><StorefrontSettingsPage /></ModuleGate></PermissionGate>} />
        </Route>

        {/* Catch-all redirect */}
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
        </Suspense>
      </PlatformAdminAuthProvider>
    </AuthProvider>
  );
}
