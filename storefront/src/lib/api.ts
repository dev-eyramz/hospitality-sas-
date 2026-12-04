import { resolveSubdomainForDisplay, usesQueryTenantRouting } from './tenant';

const API_BASE = '/api/v1/storefront';

// Deliberately separate localStorage keys from the staff ui/ app
// (auth_token / refresh_token) — a customer session and a staff
// session are different principals and must never collide if
// someone, oddly, ran both apps against the same browser profile.
const TOKEN_KEY = 'customer_auth_token';
const REFRESH_KEY = 'customer_refresh_token';

type TokenExpiredCallback = () => void;

class StorefrontApiClient {
  private token: string | null = null;
  private tokenStorageKey: string | null = null;
  private onTokenExpired: TokenExpiredCallback | null = null;
  // Single-flight refresh so concurrent 401s don't race/rotate-refresh incorrectly.
  private refreshPromise: Promise<boolean> | null = null;

  private storageKey(key: string): string {
    if (!usesQueryTenantRouting()) return key;
    const tenant = resolveSubdomainForDisplay();
    return tenant ? `${key}:${tenant.toLowerCase()}` : key;
  }

  private requestUrl(path: string): string {
    const url = new URL(`${API_BASE}${path}`, window.location.origin);
    if (usesQueryTenantRouting()) {
      const tenant = resolveSubdomainForDisplay();
      if (tenant) url.searchParams.set('tenant', tenant);
    }
    return `${url.pathname}${url.search}${url.hash}`;
  }

  setToken(token: string | null) {
    this.token = token;
    this.tokenStorageKey = this.storageKey(TOKEN_KEY);
    if (token) localStorage.setItem(this.tokenStorageKey, token);
    else localStorage.removeItem(this.tokenStorageKey);
  }

  getToken(): string | null {
    const key = this.storageKey(TOKEN_KEY);
    if (this.tokenStorageKey !== key) {
      this.token = null;
      this.tokenStorageKey = key;
    }
    if (!this.token) this.token = localStorage.getItem(key);
    return this.token;
  }

  setRefreshToken(token: string | null) {
    const key = this.storageKey(REFRESH_KEY);
    if (token) localStorage.setItem(key, token);
    else localStorage.removeItem(key);
  }

  getRefreshToken(): string | null {
    return localStorage.getItem(this.storageKey(REFRESH_KEY));
  }

  setOnTokenExpired(cb: TokenExpiredCallback | null) {
    this.onTokenExpired = cb;
  }

  private isPublicAuthRequest(path: string): boolean {
    return [
      '/auth/login',
      '/auth/team-login-code',
      '/auth/register/',
      '/auth/refresh',
      '/register/',
      '/account/forgot-password',
      '/account/reset-password',
      '/account/verify-email',
      '/account/resend-verification',
      '/team/join',
    ].some((route) => path.startsWith(route));
  }

  private clearSession() {
    this.setToken(null);
    this.setRefreshToken(null);
  }

  // Attempts a silent token refresh using the stored refresh token.
  // Returns true when new tokens were stored and the caller may retry once.
  private async tryRefreshToken(): Promise<boolean> {
    if (this.refreshPromise) return this.refreshPromise;

    this.refreshPromise = (async () => {
      const refreshToken = this.getRefreshToken();
      if (!refreshToken) return false;
      try {
        const response = await fetch(this.requestUrl('/auth/refresh'), {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ refreshToken }),
        });
        if (!response.ok) return false;
        const data = await response.json().catch(() => null) as
          { token?: string; refreshToken?: string } | null;
        if (!data?.token) return false;
        this.setToken(data.token);
        // Refresh endpoint may rotate the refresh token; persist when provided.
        if (data.refreshToken) this.setRefreshToken(data.refreshToken);
        return true;
      } catch {
        return false;
      } finally {
        this.refreshPromise = null;
      }
    })();

    return this.refreshPromise;
  }

  async request<T>(path: string, options: RequestInit = {}, _retry = false): Promise<T> {
    // Multipart bodies need the browser to set the boundary itself.
    const isForm = typeof FormData !== 'undefined' && options.body instanceof FormData;
    const headers: Record<string, string> = {
      ...(isForm ? {} : { 'Content-Type': 'application/json' }),
      ...(options.headers as Record<string, string>),
    };

    const publicAuthRequest = this.isPublicAuthRequest(path);
    const token = publicAuthRequest ? null : this.getToken();
    if (token) headers['Authorization'] = `Bearer ${token}`;

    const response = await fetch(this.requestUrl(path), { ...options, headers });

    if (response.status === 401 && !publicAuthRequest) {
      // Access token may be expired: try a single transparent refresh+retry.
      if (!_retry && await this.tryRefreshToken()) {
        return this.request<T>(path, options, true);
      }
      this.clearSession();
      this.onTokenExpired?.();
      throw new Error('Session expired. Please log in again.');
    }

    if (!response.ok) {
      const error = await response.json().catch(() => ({ message: response.statusText }));
      throw new Error(error.error || error.message || `HTTP ${response.status}`);
    }

    if (response.status === 204) return undefined as T;
    const text = await response.text();
    if (!text) return undefined as T;
    return JSON.parse(text) as T;
  }

  get<T>(path: string) {
    return this.request<T>(path, { method: 'GET' });
  }
  upload<T>(path: string, form: FormData) {
    return this.request<T>(path, { method: 'POST', body: form });
  }
  post<T>(path: string, body?: unknown) {
    return this.request<T>(path, { method: 'POST', body: body !== undefined ? JSON.stringify(body) : undefined });
  }
  put<T>(path: string, body: unknown) {
    return this.request<T>(path, { method: 'PUT', body: JSON.stringify(body) });
  }
}

export const api = new StorefrontApiClient();
