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

  setPlatformAdminToken(token: string | null) {
    if (token) {
      localStorage.setItem('platform_admin_token', token);
    } else {
      localStorage.removeItem('platform_admin_token');
    }
  }

  setRiderToken(token: string | null) {
    if (token) localStorage.setItem('rider_token', token);
    else localStorage.removeItem('rider_token');
  }

  getToken(type: AuthTokenType = 'tenant'): string | null {
    if (type === 'platformAdmin') return localStorage.getItem('platform_admin_token');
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
    const hostname = window.location.hostname;
    const isLocalhost = hostname === 'localhost' || hostname === '127.0.0.1';
    const subdomain = isLocalhost ? localStorage.getItem('tenant_subdomain') : null;
    return subdomain && !path.startsWith('/platform-admin/') && !path.startsWith('/riders/')
      ? { 'X-Tenant-ID': subdomain }
      : {};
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

    const token = publicAuthRequest ? null : this.getToken(tokenType);
    if (token) {
      headers['Authorization'] = `Bearer ${token}`;
    }

    const response = await fetch(`${API_BASE}${path}`, {
      ...options,
      headers,
    });

    // Auto-logout on 401 (token expired or invalid)
    if (response.status === 401 && !publicAuthRequest) {
      if (tokenType === 'platformAdmin') this.setPlatformAdminToken(null);
      else if (tokenType === 'rider') this.setRiderToken(null);
      else this.setToken(null);
      this.onTokenExpired[tokenType]?.();
      throw new Error('Session expired. Please log in again.');
    }

    if (!response.ok) {
      const error = await response.json().catch(() => ({ message: response.statusText }));
      throw new Error(error.error || error.message || `HTTP ${response.status}`);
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
    const token = this.getToken(tokenType);
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await fetch(`${API_BASE}${path}`, { headers });
    if (response.status === 401) {
      if (tokenType === 'platformAdmin') this.setPlatformAdminToken(null);
      else this.setToken(null);
      this.onTokenExpired[tokenType]?.();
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
    return fetch(`${API_BASE}${path}`, {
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
