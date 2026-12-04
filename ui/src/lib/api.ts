const API_BASE = '/api/v1';

type TokenExpiredCallback = () => void;
type AuthTokenType = 'tenant' | 'platformAdmin' | 'rider';

function isPagedResult(value: unknown): value is {
  items: unknown[];
  page: number;
  pageSize: number;
  totalCount: number;
} {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
  const result = value as Record<string, unknown>;
  return Array.isArray(result.items)
    && typeof result.page === 'number'
    && typeof result.pageSize === 'number'
    && typeof result.totalCount === 'number';
}

class ApiClient {
  private readonly onTokenExpired: Partial<Record<AuthTokenType, TokenExpiredCallback>> = {};

  setToken(token: string | null) {
    if (token) {
      localStorage.setItem('auth_token', token);
    } else {
      localStorage.removeItem('auth_token');
    }
  }

  setRiderToken(token: string | null) {
    if (token) localStorage.setItem('rider_token', token);
    else localStorage.removeItem('rider_token');
  }

  getToken(type: AuthTokenType = 'tenant'): string | null {
    if (type === 'platformAdmin') return null;
    return localStorage.getItem(type === 'rider' ? 'rider_token' : 'auth_token');
  }

  setOnTokenExpired(cb: TokenExpiredCallback | null, type: AuthTokenType = 'tenant') {
    if (cb) this.onTokenExpired[type] = cb;
    else delete this.onTokenExpired[type];
  }

  private getAuthTokenType(path: string): AuthTokenType {
    if (path.startsWith('/platform-admin/')) return 'platformAdmin';
    return path.startsWith('/riders/') ? 'rider' : 'tenant';
  }

  private isPublicAuthRequest(path: string): boolean {
    if (/^\/auth\/oauth\/[^/]+\/(?:authorize-url|callback)$/.test(path)) {
      return true;
    }

    return [
      '/platform-admin/auth/bootstrap',
      '/platform-admin/auth/csrf',
      '/platform-admin/auth/login',
      '/platform-admin/auth/logout',
      '/riders/tenants',
      '/riders/register',
      '/riders/login',
      '/auth/login',
      '/auth/refresh',
      '/auth/logout',
      '/auth/forgot-password',
      '/auth/reset-password',
      '/auth/verify-email',
      '/auth/resend-verification',
      '/auth/mfa/verify-login',
    ].some((route) => path.startsWith(route));
  }

  private getTenantHeader(path: string): Record<string, string> {
    const subdomain = localStorage.getItem('tenant_subdomain');
    return subdomain && !path.startsWith('/platform-admin/') && !path.startsWith('/riders/')
      ? { 'X-Tenant-ID': subdomain }
      : {};
  }

  private getCookie(name: string): string | null {
    const cookie = document.cookie
      .split(';')
      .map(value => value.trim())
      .find(value => value.startsWith(`${name}=`));
    return cookie ? decodeURIComponent(cookie.slice(name.length + 1)) : null;
  }

  async fetchRaw(input: RequestInfo | URL, options: RequestInit = {}): Promise<Response> {
    const target = typeof input === 'string' || input instanceof URL ? input.toString() : input.url;
    const url = new URL(target, window.location.origin);
    const isPlatformAdminRequest = url.origin === window.location.origin
      && url.pathname.startsWith(`${API_BASE}/platform-admin/`);
    const headers = new Headers(options.headers);

    if (isPlatformAdminRequest) {
      headers.delete('Authorization');
      const method = (options.method ?? 'GET').toUpperCase();
      if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) {
        const csrfToken = this.getCookie('platform_admin_csrf');
        if (csrfToken) headers.set('X-PlatformAdmin-CSRF', csrfToken);
      }
    }

    const response = await fetch(input, {
      ...options,
      headers,
      credentials: options.credentials ?? 'same-origin',
    });
    if (isPlatformAdminRequest && response.status === 401) {
      const path = url.pathname.slice(API_BASE.length);
      if (!this.isPublicAuthRequest(path))
        this.onTokenExpired.platformAdmin?.();
    }
    return response;
  }

  private async request<T>(
    path: string,
    options: RequestInit = {},
    preservePagedResult = false,
  ): Promise<T> {
    const tokenType = this.getAuthTokenType(path);
    const publicAuthRequest = this.isPublicAuthRequest(path);
    const isFormData = typeof FormData !== 'undefined' && options.body instanceof FormData;
    const headers: Record<string, string> = {
      ...(!isFormData ? { 'Content-Type': 'application/json' } : {}),
      ...this.getTenantHeader(path),
      ...(options.headers as Record<string, string>),
    };

    const token = publicAuthRequest || tokenType === 'platformAdmin' ? null : this.getToken(tokenType);
    if (token) {
      headers['Authorization'] = `Bearer ${token}`;
    }

    const response = await this.fetchRaw(`${API_BASE}${path}`, {
      ...options,
      headers,
    });

    // Auto-logout on 401 (token expired or invalid)
    if (response.status === 401 && !publicAuthRequest) {
      if (tokenType === 'rider') {
        this.setRiderToken(null);
        this.onTokenExpired[tokenType]?.();
      } else if (tokenType === 'tenant') {
        this.setToken(null);
        this.onTokenExpired[tokenType]?.();
      }
      throw new Error('Session expired. Please log in again.');
    }

    if (!response.ok) {
      const error: unknown = await response.json().catch(() => ({ message: response.statusText }));
      if (error && typeof error === 'object') {
        const payload = error as Record<string, unknown>;
        if (payload.code === 'module_entitlement_required' && typeof payload.moduleKey === 'string') {
          throw new Error(`Module not included in your subscription [${payload.moduleKey}]`);
        }
        if (typeof payload.error === 'string') throw new Error(payload.error);
        if (typeof payload.message === 'string') throw new Error(payload.message);
      }
      throw new Error(`HTTP ${response.status}`);
    }

    if (response.status === 204) return undefined as T;
    // Some endpoints return empty body on 200 (e.g. finalize, mark-paid)
    const text = await response.text();
    if (!text) return undefined as T;
    const payload: unknown = JSON.parse(text);
    return (isPagedResult(payload) && !preservePagedResult ? payload.items : payload) as T;
  }

  get<T>(path: string, params?: Record<string, string>) {
    const qs = params ? '?' + new URLSearchParams(params).toString() : '';
    return this.request<T>(`${path}${qs}`);
  }

  getPaged<T>(path: string, params?: Record<string, string>) {
    const qs = params ? '?' + new URLSearchParams(params).toString() : '';
    return this.request<T>(`${path}${qs}`, {}, true);
  }

  async getBlob(path: string): Promise<Blob> {
    const tokenType = this.getAuthTokenType(path);
    const headers: Record<string, string> = this.getTenantHeader(path);
    const token = tokenType === 'platformAdmin' ? null : this.getToken(tokenType);
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await this.fetchRaw(`${API_BASE}${path}`, { headers });
    if (response.status === 401) {
      if (tokenType !== 'platformAdmin') {
        this.setToken(null);
        this.onTokenExpired[tokenType]?.();
      }
      throw new Error('Session expired. Please log in again.');
    }
    if (!response.ok) {
      const error = await response.json().catch(() => ({ message: response.statusText }));
      throw new Error(error.error || error.message || `HTTP ${response.status}`);
    }
    return response.blob();
  }

  post<T>(path: string, body?: unknown) {
    return this.request<T>(path, {
      method: 'POST',
      body: body ? JSON.stringify(body) : undefined,
    });
  }

  postFormData<T>(path: string, body: FormData) {
    return this.request<T>(path, {
      method: 'POST',
      body,
    });
  }

  postUnauthenticated<T>(path: string, body?: unknown) {
    const headers = { 'Content-Type': 'application/json' };
    return this.fetchRaw(`${API_BASE}${path}`, {
      method: 'POST',
      headers,
      body: body ? JSON.stringify(body) : undefined,
    }).then(async (response) => {
      const payload = await response.json().catch(() => ({ message: response.statusText }));
      if (!response.ok) {
        throw new Error(payload.error || payload.message || `HTTP ${response.status}`);
      }
      return payload as T;
    });
  }

  put<T>(path: string, body?: unknown) {
    return this.request<T>(path, {
      method: 'PUT',
      body: body ? JSON.stringify(body) : undefined,
    });
  }

  patch<T>(path: string, body?: unknown) {
    return this.request<T>(path, {
      method: 'PATCH',
      body: body ? JSON.stringify(body) : undefined,
    });
  }

  delete<T>(path: string) {
    return this.request<T>(path, { method: 'DELETE' });
  }
}

export const api = new ApiClient();
