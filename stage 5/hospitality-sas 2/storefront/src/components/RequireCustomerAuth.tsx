import type { ReactNode } from 'react';
import { Navigate } from 'react-router-dom';
import { useCustomerAuth } from '../hooks/useCustomerAuth';

/**
 * Route guard for storefront pages that need a logged-in
 * CustomerAccount (currently just /orders). Kept deliberately simple —
 * the REAL enforcement is server-side ([Authorize(Roles = "Customer")]
 * on StorefrontOrdersController); this only avoids flashing an empty
 * "My orders" page before redirecting to /login.
 */
export function RequireCustomerAuth({ children }: { children: ReactNode }) {
  const { session, loading } = useCustomerAuth();

  if (loading) return null;
  if (!session) return <Navigate to="/login" replace />;

  return <>{children}</>;
}
