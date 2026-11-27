import { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { api } from '../lib/api';
import type { PlatformAdminUser } from '../lib/platformAdminTypes';

interface PlatformAdminAuthState {
  admin: PlatformAdminUser | null;
  token: string | null;
  isAuthenticated: boolean;
  isReady: boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => void;
}

interface PlatformAdminTokenResponse {
  token: string;
  expiresAt: string;
  refreshToken: string;
}

function getTokenExpiry(token: string): number | null {
  try {
    const encodedPayload = token.split('.')[1];
    if (!encodedPayload) return null;
    const base64Payload = encodedPayload.replace(/-/g, '+').replace(/_/g, '/');
    const payload = JSON.parse(atob(base64Payload + '='.repeat((4 - base64Payload.length % 4) % 4)));
    return typeof payload.exp === 'number' ? payload.exp * 1000 : null;
  } catch {
    return null;
  }
}

function getTokenRefreshLead(token: string): number {
  try {
    const encodedPayload = token.split('.')[1];
    if (!encodedPayload) return 3 * 60_000;
    const base64Payload = encodedPayload.replace(/-/g, '+').replace(/_/g, '/');
    const payload = JSON.parse(atob(base64Payload + '='.repeat((4 - base64Payload.length % 4) % 4)));
    if (typeof payload.exp !== 'number' || typeof payload.iat !== 'number') return 3 * 60_000;
    const lifetime = (payload.exp - payload.iat) * 1000;
    return Math.min(3 * 60_000, Math.max(30_000, lifetime * 0.1));
  } catch {
    return 3 * 60_000;
  }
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
  const [isReady, setIsReady] = useState(() => !localStorage.getItem('platform_admin_token'));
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

  const logout = useCallback(() => {
    const refreshToken = localStorage.getItem('platform_admin_refresh_token');
    if (refreshToken) {
      void api.postUnauthenticated('/platform-admin/auth/logout', { refreshToken })
        .catch((error: unknown) => console.error('Could not revoke platform-admin session.', error));
    }
    setToken(null);
    setIsReady(true);
    api.setPlatformAdminToken(null);
    localStorage.removeItem('platform_admin_refresh_token');
  }, []);

  useEffect(() => {
    api.setOnTokenExpired(() => {
      logout();
    }, 'platformAdmin');
    return () => api.setOnTokenExpired(null, 'platformAdmin');
  }, [logout]);

  useEffect(() => {
    const syncToken = (event: StorageEvent) => {
      if (event.key === 'platform_admin_token') {
        setToken(event.newValue);
        if (!event.newValue) setIsReady(true);
      }
    };
    window.addEventListener('storage', syncToken);
    return () => window.removeEventListener('storage', syncToken);
  }, []);

  useEffect(() => {
    if (!token) {
      setIsReady(true);
      return;
    }

    const refreshToken = localStorage.getItem('platform_admin_refresh_token');
    const expiresAt = getTokenExpiry(token);
    if (!refreshToken || expiresAt === null) {
      logout();
      return;
    }

    const accessTokenExpiresIn = expiresAt - Date.now();
    const refreshLead = getTokenRefreshLead(token);
    setIsReady(accessTokenExpiresIn > refreshLead);
    let timer: number;
    let cancelled = false;

    const refreshSession = async () => {
      try {
        const rotateToken = async () => {
          const currentRefreshToken = localStorage.getItem('platform_admin_refresh_token');
          if (currentRefreshToken !== refreshToken) {
            const currentToken = localStorage.getItem('platform_admin_token');
            if (currentToken) setToken(currentToken);
            setIsReady(true);
            return;
          }

          const result = await api.postUnauthenticated<PlatformAdminTokenResponse>(
            '/platform-admin/auth/refresh',
            { refreshToken },
          );
          if (cancelled) {
            try {
              await api.postUnauthenticated('/platform-admin/auth/logout', { refreshToken: result.refreshToken });
            } catch (error) {
              console.error('Could not revoke a platform-admin token refreshed during sign-out.', error);
            }
            return;
          }
          localStorage.setItem('platform_admin_refresh_token', result.refreshToken);
          localStorage.setItem('platform_admin_token', result.token);
          setToken(result.token);
          setIsReady(true);
        };

        if (navigator.locks) {
          await navigator.locks.request('platform-admin-token-refresh', rotateToken);
        } else {
          await rotateToken();
        }
      } catch (error) {
        if (cancelled) return;
        if (Date.now() >= expiresAt) {
          console.error('Platform-admin session refresh failed after the access token expired.', error);
          logout();
          return;
        }
        console.error('Platform-admin session refresh failed; retrying shortly.', error);
        timer = window.setTimeout(() => void refreshSession(), 30_000);
      }
    };

    const refreshIn = Math.max(0, accessTokenExpiresIn - refreshLead);
    timer = window.setTimeout(() => void refreshSession(), refreshIn);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [token, logout]);

  const login = useCallback(async (email: string, password: string) => {
    const res = await api.postUnauthenticated<PlatformAdminTokenResponse>('/platform-admin/auth/login', { email, password });
    localStorage.setItem('platform_admin_refresh_token', res.refreshToken);
    localStorage.setItem('platform_admin_token', res.token);
    setToken(res.token);
    api.setPlatformAdminToken(res.token);
    setIsReady(true);
  }, []);

  return (
    <PlatformAdminAuthContext.Provider value={{ admin, token, isAuthenticated: !!token, isReady, login, logout }}>
      {children}
    </PlatformAdminAuthContext.Provider>
  );
}

export function usePlatformAdminAuth() {
  const ctx = useContext(PlatformAdminAuthContext);
  if (!ctx) throw new Error('usePlatformAdminAuth must be used within PlatformAdminAuthProvider');
  return ctx;
}
