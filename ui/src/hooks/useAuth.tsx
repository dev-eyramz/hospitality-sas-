import { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { api } from '../lib/api';
import { authApi } from '../lib/services';
import type { User } from '../lib/types';

// Returned by /auth/login and /auth/oauth/*/callback when the caller
// has TOTP MFA enrolled — password (or the OAuth identity) was
// correct, but the login isn't complete yet. The frontend must
// collect a code and call verifyMfa() with the challenge token below.
export interface MfaChallenge {
  mfaChallengeToken: string;
}

interface AuthState {
  user: User | null;
  token: string | null;
  isAuthenticated: boolean;
  profilePhotoUrl: string | null;
  profileLoading: boolean;
  profileError: string | null;
  uploadProfilePhoto: (file: File) => Promise<void>;
  // Resolves to an MfaChallenge when the account has MFA enrolled
  // (caller should render the MFA code prompt); resolves to undefined
  // when login completed immediately (no MFA enrolled).
  login: (email: string, password: string, subdomain: string) => Promise<MfaChallenge | undefined>;
  // Completes an MFA-gated login — pass the token from the MfaChallenge
  // above and the 6-digit code (or an XXXX-XXXX backup code).
  verifyMfa: (challengeToken: string, code: string) => Promise<void>;
  oauthLogin: (provider: 'google' | 'apple', code: string, state: string, subdomain: string) => Promise<MfaChallenge | undefined>;
  logout: () => void;
}

const AuthContext = createContext<AuthState | null>(null);

function decodeJwt(token: string): User {
  const encodedPayload = token.split('.')[1];
  if (!encodedPayload) throw new Error('Invalid tenant access token.');
  const base64Payload = encodedPayload.replace(/-/g, '+').replace(/_/g, '/');
  const payload = JSON.parse(atob(base64Payload + '='.repeat((4 - base64Payload.length % 4) % 4)));
  const email = payload.email ?? payload['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress'];
  const role = payload.role ?? payload['http://schemas.microsoft.com/ws/2008/06/identity/claims/role'];
  const rawJobRoles = payload.job_role;
  const jobRoles = Array.isArray(rawJobRoles)
    ? rawJobRoles.filter((value: unknown): value is string => typeof value === 'string')
    : typeof rawJobRoles === 'string' ? [rawJobRoles] : [];
  const tenantId = payload.tenant_id;

  if (typeof email !== 'string' || typeof tenantId !== 'string'
    || (role !== 'Owner' && role !== 'Manager' && role !== 'Staff')) {
    throw new Error('Tenant access token is missing required user claims.');
  }

  return {
    email,
    role,
    jobRoles,
    tenantId,
    staffMemberId: payload.staff_member_id || null,
  };
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [token, setToken] = useState<string | null>(() => localStorage.getItem('auth_token'));
  const [profilePhotoUrl, setProfilePhotoUrl] = useState<string | null>(null);
  const [profileLoading, setProfileLoading] = useState(false);
  const [profileError, setProfileError] = useState<string | null>(null);
  const [user, setUser] = useState<User | null>(() => {
    const t = localStorage.getItem('auth_token');
    if (!t) return null;
    try { return decodeJwt(t); } catch { return null; }
  });

  useEffect(() => {
    if (token) {
      api.setToken(token);
      try { setUser(decodeJwt(token)); } catch { setUser(null); }
    } else {
      api.setToken(null);
      setUser(null);
    }
  }, [token]);

  useEffect(() => {
    if (!token) {
      setProfilePhotoUrl(null);
      setProfileError(null);
      setProfileLoading(false);
      return;
    }

    let cancelled = false;
    setProfileLoading(true);
    setProfileError(null);
    authApi.me()
      .then(profile => {
        if (!cancelled) setProfilePhotoUrl(profile.profilePhotoUrl);
      })
      .catch(error => {
        if (!cancelled) setProfileError(error instanceof Error ? error.message : 'Failed to load your profile.');
      })
      .finally(() => {
        if (!cancelled) setProfileLoading(false);
      });

    return () => { cancelled = true; };
  }, [token]);

  const uploadProfilePhoto = useCallback(async (file: File) => {
    const result = await authApi.uploadProfilePhoto(file);
    setProfilePhotoUrl(result.profilePhotoUrl);
    setProfileError(null);
  }, []);

  // Auto-logout when API detects a 401 response
  useEffect(() => {
    api.setOnTokenExpired(() => {
      setToken(null);
      setUser(null);
    }, 'tenant');
    return () => api.setOnTokenExpired(null, 'tenant');
  }, []);

  const login = useCallback(async (email: string, password: string, subdomain: string) => {
    const res = await api.post<{ token?: string; expiresAt?: string; mfaRequired?: boolean; mfaChallengeToken?: string }>(
      '/auth/login', { email, password, subdomain }
    );
    if (res.mfaRequired && res.mfaChallengeToken) {
      // Password was correct but MFA hasn't been satisfied yet — don't
      // set a token, hand the challenge back so the caller can render
      // the code-entry prompt and call verifyMfa() next.
      return { mfaChallengeToken: res.mfaChallengeToken };
    }
    if (res.token) setToken(res.token);
    return undefined;
  }, []);

  const verifyMfa = useCallback(async (challengeToken: string, code: string) => {
    const res = await api.post<{ token: string; expiresAt: string }>('/auth/mfa/verify-login', {
      challengeToken, code,
    });
    setToken(res.token);
  }, []);

  // "Sign in with Google/Apple" — step 2 (the callback). Step 1
  // (redirecting the browser to the provider) is a plain window
  // navigation, not part of this hook — see AuthPages.tsx's
  // OAuthButtons component.
  const oauthLogin = useCallback(async (provider: 'google' | 'apple', code: string, state: string, subdomain: string) => {
    const res = await api.post<{ token?: string; mfaRequired?: boolean; mfaChallengeToken?: string }>(
      `/auth/oauth/${provider}/callback`, { code, state, subdomain }
    );
    if (res.mfaRequired && res.mfaChallengeToken) {
      return { mfaChallengeToken: res.mfaChallengeToken };
    }
    if (res.token) setToken(res.token);
    return undefined;
  }, []);

  const logout = useCallback(() => {
    setToken(null);
    localStorage.removeItem('auth_token');
  }, []);

  return (
    <AuthContext.Provider value={{
      user, token, isAuthenticated: !!token, profilePhotoUrl, profileLoading, profileError,
      uploadProfilePhoto, login, verifyMfa, oauthLogin, logout,
    }}>
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used within AuthProvider');
  return ctx;
}
