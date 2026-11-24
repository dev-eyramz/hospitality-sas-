import { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { api } from '../lib/api';
import type { PlatformAdminUser } from '../lib/platformAdminTypes';

interface PlatformAdminAuthState {
  admin: PlatformAdminUser | null;
  token: string | null;
  isAuthenticated: boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => void;
}

function decodeAdminJwt(token: string): PlatformAdminUser {
  const payload = JSON.parse(atob(token.split('.')[1]!));
  return {
    email: payload.email,
    tokenType: payload.token_type,
  };
}

const PlatformAdminAuthContext = createContext<PlatformAdminAuthState | null>(null);

export function PlatformAdminAuthProvider({ children }: { children: ReactNode }) {
  const [token, setToken] = useState<string | null>(() => localStorage.getItem('platform_admin_token'));
  const [admin, setAdmin] = useState<PlatformAdminUser | null>(() => {
    const t = localStorage.getItem('platform_admin_token');
    if (!t) return null;
    try { return decodeAdminJwt(t); } catch { return null; }
  });

  useEffect(() => {
    if (token) {
      api.setPlatformAdminToken(token);
      try { setAdmin(decodeAdminJwt(token)); } catch { setAdmin(null); }
    } else {
      api.setPlatformAdminToken(null);
      setAdmin(null);
    }
  }, [token]);

  useEffect(() => {
    api.setOnTokenExpired(() => {
      setToken(null);
      setAdmin(null);
    }, 'platformAdmin');
    return () => api.setOnTokenExpired(null, 'platformAdmin');
  }, []);

  const login = useCallback(async (email: string, password: string) => {
    const res = await api.postUnauthenticated<{ token: string; expiresAt: string }>('/platform-admin/auth/login', { email, password });
    localStorage.setItem('platform_admin_token', res.token);
    setToken(res.token);
  }, []);

  const logout = useCallback(() => {
    setToken(null);
    api.setPlatformAdminToken(null);
    localStorage.removeItem('platform_admin_token');
  }, []);

  return (
    <PlatformAdminAuthContext.Provider value={{ admin, token, isAuthenticated: !!token, login, logout }}>
      {children}
    </PlatformAdminAuthContext.Provider>
  );
}

export function usePlatformAdminAuth() {
  const ctx = useContext(PlatformAdminAuthContext);
  if (!ctx) throw new Error('usePlatformAdminAuth must be used within PlatformAdminAuthProvider');
  return ctx;
}
