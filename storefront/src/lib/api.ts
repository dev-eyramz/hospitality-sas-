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
  private onTokenExpired: TokenExpiredCallback | null = null;

  setToken(token: string | null) {
    this.token = token;
    if (token) localStorage.setItem(TOKEN_KEY, token);
    else localStorage.removeItem(TOKEN_KEY);
  }

  getToken(): string | null {
    if (!this.token) this.token = localStorage.getItem(TOKEN_KEY);
    return this.token;
  }

  setRefreshToken(token: string | null) {
    if (token) localStorage.setItem(REFRESH_KEY, token);
    else localStorage.removeItem(REFRESH_KEY);
  }

  getRefreshToken(): string | null {
    return localStorage.getItem(REFRESH_KEY);
  }

  setOnTokenExpired(cb: TokenExpiredCallback | null) {
    this.onTokenExpired = cb;
  }

  private isPublicAuthRequest(path: string): boolean {
    return [
      '/auth/login',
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

  async request<T>(path: string, options: RequestInit = {}): Promise<T> {
    // Multipart bodies need the browser to set the boundary itself.
    const isForm = typeof FormData !== 'undefined' && options.body instanceof FormData;
    const headers: Record<string, string> = {
      ...(isForm ? {} : { 'Content-Type': 'application/json' }),
      ...(options.headers as Record<string, string>),
    };

    const publicAuthRequest = this.isPublicAuthRequest(path);
    const token = publicAuthRequest ? null : this.getToken();
    if (token) headers['Authorization'] = `Bearer ${token}`;

    const response = await fetch(`${API_BASE}${path}`, { ...options, headers });

    if (response.status === 401 && !publicAuthRequest) {
      this.setToken(null);
      this.setRefreshToken(null);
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
}

export const api = new StorefrontApiClient();
