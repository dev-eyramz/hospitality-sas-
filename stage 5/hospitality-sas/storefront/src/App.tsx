import { BrowserRouter, Routes, Route } from 'react-router-dom';
import { CustomerAuthProvider } from './hooks/useCustomerAuth';
import { BrowsePage } from './pages/BrowsePage';
import { OrdersPage } from './pages/OrdersPage';
import { RegisterPage } from './pages/auth/RegisterPage';
import { LoginPage } from './pages/auth/LoginPage';
import { TeamPage } from './pages/TeamPage';
import { JoinTeamPage } from './pages/auth/JoinTeamPage';
import { RequireCustomerAuth } from './components/RequireCustomerAuth';

export function App() {
  return (
    <CustomerAuthProvider>
      <BrowserRouter>
        <Routes>
          <Route path="/" element={<BrowsePage />} />
          <Route path="/register" element={<RegisterPage />} />
          <Route path="/login" element={<LoginPage />} />
          <Route path="/join" element={<JoinTeamPage />} />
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
        </Routes>
      </BrowserRouter>
    </CustomerAuthProvider>
  );
}
