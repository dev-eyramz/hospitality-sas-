import { BrowserRouter, Routes, Route } from 'react-router-dom';
import { StorefrontSettingsProvider } from './hooks/useStorefrontSettings';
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

export function App() {
  return (
    <ThemeProvider>
      <StorefrontSettingsProvider>
      <CustomerAuthProvider>
        <BrowserRouter basename="/shop">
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
        </Routes>
        </BrowserRouter>
      </CustomerAuthProvider>
      </StorefrontSettingsProvider>
    </ThemeProvider>
  );
}
