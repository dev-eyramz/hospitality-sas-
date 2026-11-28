import { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { api } from '../lib/api';

interface CustomerSession {
  email: string;
  entityType: 'Individual' | 'Team';
  mustChangePassword: boolean;
}

interface AuthContextValue {
  session: CustomerSession | null;
  loading: boolean;
  login: (email: string, password: string) => Promise<{ mustChangePassword: boolean }>;
  loginWithEmailCode: (email: string, code: string) => Promise<void>;
  logout: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function CustomerAuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<CustomerSession | null>(null);
  const [loading, setLoading] = useState(true);

  const loadMe = useCallback(async () => {
    if (!api.getToken()) {
      setLoading(false);
      return;
    }
    try {
      const me = await api.get<{ email: string; entityType: 'Individual' | 'Team' }>('/auth/me');
      setSession({ email: me.email, entityType: me.entityType, mustChangePassword: false });
    } catch {
      // Token invalid/expired — request() already cleared it.
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    // Keep React session state in sync when the API client can no longer refresh.
    api.setOnTokenExpired(() => setSession(null));
    return () => api.setOnTokenExpired(null);
  }, []);

  useEffect(() => {
    loadMe();
  }, [loadMe]);

  const login = useCallback(async (email: string, password: string) => {
    const result = await api.post<{
      token: string; refreshToken: string; mustChangePassword: boolean;
    }>('/auth/login', { email, password });
    api.setToken(result.token);
    api.setRefreshToken(result.refreshToken);
    setSession({ email, entityType: 'Individual', mustChangePassword: result.mustChangePassword });
    // Re-fetch to get the real entityType from the token's claims
    // rather than assuming — cosmetic only, doesn't affect access.
    loadMe();
    return { mustChangePassword: result.mustChangePassword };
  }, [loadMe]);

  const loginWithEmailCode = useCallback(async (email: string, code: string) => {
    const result = await api.post<{
      token: string; refreshToken: string;
    }>('/auth/team-login-code/verify', { email, code });
    api.setToken(result.token);
    api.setRefreshToken(result.refreshToken);
    setSession({ email, entityType: 'Team', mustChangePassword: false });
    loadMe();
  }, [loadMe]);

  const logout = useCallback(() => {
    api.setToken(null);
    api.setRefreshToken(null);
    setSession(null);
  }, []);

  return (
    <AuthContext.Provider value={{ session, loading, login, loginWithEmailCode, logout }}>
      {children}
    </AuthContext.Provider>
  );
}

export function useCustomerAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useCustomerAuth must be used within CustomerAuthProvider');
  return ctx;
}
