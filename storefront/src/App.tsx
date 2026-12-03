import { BrowserRouter, Routes, Route, Navigate, useParams } from 'react-router-dom';
import { StorefrontSettingsProvider, useStorefrontSettings } from './hooks/useStorefrontSettings';
import { CustomerAuthProvider } from './hooks/useCustomerAuth';
import { BrowsePage } from './pages/BrowsePage';
import { StorefrontLegalPage } from './pages/StorefrontLegalPage';
import { OrdersPage } from './pages/OrdersPage';
import { ReservationsPage } from './pages/ReservationsPage';
import { CommunicationPreferencesPage } from './pages/CommunicationPreferencesPage';
import { RegisterPage } from './pages/auth/RegisterPage';
import { LoginPage } from './pages/auth/LoginPage';
import { TeamPage } from './pages/TeamPage';
import { JoinTeamPage } from './pages/auth/JoinTeamPage';
import { ForgotPasswordPage } from './pages/auth/ForgotPasswordPage';
import { ResetPasswordPage } from './pages/auth/ResetPasswordPage';
import { VerifyEmailPage } from './pages/auth/VerifyEmailPage';
import { TeamOrderPage } from './pages/TeamOrderPage';
import { RequireCustomerAuth } from './components/RequireCustomerAuth';
import { ThemeProvider } from './hooks/useTheme';
import { MarketplacePage } from './pages/MarketplacePage';
import { resolveSubdomainForDisplay } from './lib/tenant';

export function App() {
  const isTenantStorefront = resolveSubdomainForDisplay() !== null;

  return (
    <ThemeProvider>
        <BrowserRouter basename="/shop">
          {isTenantStorefront ? (
            <StorefrontSettingsProvider>
              <CustomerAuthProvider>
                <TenantStorefrontRoutes />
              </CustomerAuthProvider>
            </StorefrontSettingsProvider>
          ) : (
            <Routes>
              <Route path="/" element={<MarketplacePage />} />
              <Route path="/marketplace" element={<MarketplacePage />} />
              <Route path="*" element={<MarketplacePage />} />
            </Routes>
          )}
        </BrowserRouter>
    </ThemeProvider>
  );
}

function TenantStorefrontRoutes() {
  return (
    <Routes>
      <Route path="/" element={<BrowsePage />} />
      <Route path="/terms" element={<StorefrontLegalPage type="terms" />} />
      <Route path="/privacy" element={<StorefrontLegalPage type="privacy" />} />
      <Route path="/register" element={<RegisterPage />} />
      <Route path="/login" element={<LoginPage />} />
      <Route path="/join" element={<JoinTeamPage />} />
      <Route path="/forgot-password" element={<ForgotPasswordPage />} />
      <Route path="/reset-password" element={<ResetPasswordPage />} />
      <Route path="/verify-email" element={<VerifyEmailPage />} />
      <Route
        path="/team/order"
        element={
          <RequireCustomerAuth>
            <TeamOrderPage />
          </RequireCustomerAuth>
        }
      />
      <Route
        path="/team"
        element={
          <RequireCustomerAuth>
            <TeamPage />
          </RequireCustomerAuth>
        }
      />
      <Route
        path="/orders"
        element={
          <RequireCustomerAuth>
            <OrdersPage />
          </RequireCustomerAuth>
        }
      />
      <Route
        path="/reservations"
        element={
          <RequireCustomerAuth>
            <ReservationsPage />
          </RequireCustomerAuth>
        }
      />
      <Route
        path="/communications"
        element={
          <RequireCustomerAuth>
            <CommunicationPreferencesPage />
          </RequireCustomerAuth>
        }
      />
      <Route path="/:slug" element={<StorefrontSlugRoute />} />
    </Routes>
  );
}

function StorefrontSlugRoute() {
  const { settings, error } = useStorefrontSettings();
  const { slug } = useParams();

  if (!settings) {
    return <p role={error ? 'alert' : 'status'} className="p-6 text-center text-sm text-gray-500">{error ?? 'Loading storefront…'}</p>;
  }
  if (!settings.storefrontSlug || slug !== settings.storefrontSlug) return <Navigate to="/" replace />;
  return <BrowsePage />;
}
