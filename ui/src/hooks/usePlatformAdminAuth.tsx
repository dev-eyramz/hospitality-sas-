import { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { api } from '../lib/api';
import type { PlatformAdminUser } from '../lib/platformAdminTypes';

interface PlatformAdminAuthState {
  admin: PlatformAdminUser | null;
  isAuthenticated: boolean;
  isReady: boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => void;
}

interface PlatformAdminSessionResponse {
  admin: PlatformAdminUser | null;
  expiresAt: string | null;
}

const PlatformAdminAuthContext = createContext<PlatformAdminAuthState | null>(null);

export function PlatformAdminAuthProvider({ children }: { children: ReactNode }) {
  const [admin, setAdmin] = useState<PlatformAdminUser | null>(null);
  const [isReady, setIsReady] = useState(false);

  const logout = useCallback(() => {
    setAdmin(null);
    setIsReady(true);
    void api.postUnauthenticated('/platform-admin/auth/logout')
      .catch((error: unknown) => console.error('Could not revoke platform-admin session.', error));
  }, []);

  useEffect(() => {
    api.setOnTokenExpired(logout, 'platformAdmin');
    return () => api.setOnTokenExpired(null, 'platformAdmin');
  }, [logout]);

  useEffect(() => {
    let active = true;
    localStorage.removeItem('platform_admin_token');
    localStorage.removeItem('platform_admin_refresh_token');

    const restoreSession = async () => {
      try {
        await api.get('/platform-admin/auth/csrf');
        const session = await api.get<PlatformAdminSessionResponse>('/platform-admin/auth/session');
        if (active) setAdmin(session.admin);
      } catch (error) {
        if (active) {
          if (!(error instanceof Error && error.message === 'Session expired. Please log in again.'))
            console.error('Could not restore platform-admin session.', error);
          setAdmin(null);
        }
      } finally {
        if (active) setIsReady(true);
      }
    };

    void restoreSession();
    return () => { active = false; };
  }, []);

  const login = useCallback(async (email: string, password: string) => {
    await api.get('/platform-admin/auth/csrf');
    const session = await api.postUnauthenticated<PlatformAdminSessionResponse>(
      '/platform-admin/auth/login',
      { email, password },
    );
    setAdmin(session.admin);
    setIsReady(true);
  }, []);

  return (
    <PlatformAdminAuthContext.Provider value={{ admin, isAuthenticated: !!admin, isReady, login, logout }}>
      {children}
    </PlatformAdminAuthContext.Provider>
  );
}

export function usePlatformAdminAuth() {
  const ctx = useContext(PlatformAdminAuthContext);
  if (!ctx) throw new Error('usePlatformAdminAuth must be used within PlatformAdminAuthProvider');
  return ctx;
}
