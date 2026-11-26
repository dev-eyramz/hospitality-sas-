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
  const encodedPayload = token.split('.')[1];
  if (!encodedPayload) throw new Error('Invalid platform-admin access token.');
  const base64Payload = encodedPayload.replace(/-/g, '+').replace(/_/g, '/');
  const payload = JSON.parse(atob(base64Payload + '='.repeat((4 - base64Payload.length % 4) % 4)));
  const email = payload.email ?? payload['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress'];
  const tokenType = payload.token_type;

  if (typeof email !== 'string' || tokenType !== 'platform_admin') {
    throw new Error('Platform-admin access token is missing required user claims.');
  }

  const role = payload.platform_admin_role;
  return {
    email,
    tokenType,
    role: typeof role === 'string' ? (role as PlatformAdminUser['role']) : undefined,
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
