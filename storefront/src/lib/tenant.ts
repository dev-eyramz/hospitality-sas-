const TENANT_SESSION_KEY = 'storefront:tenant';
const QUERY_ROUTING_SESSION_KEY = 'storefront:query-routing';

export function usesQueryTenantRouting(): boolean {
  return sessionStorage.getItem(QUERY_ROUTING_SESSION_KEY) === 'true';
}

function clearQueryTenantRouting(): void {
  sessionStorage.removeItem(TENANT_SESSION_KEY);
  sessionStorage.removeItem(QUERY_ROUTING_SESSION_KEY);
}

/**
 * Resolves the tenant for the storefront UI. On Railway's shared host,
 * the tenant is selected explicitly with ?tenant=<subdomain>; on a
 * tenant subdomain, the hostname remains authoritative.
 */
export function resolveSubdomainForDisplay(): string | null {
  const params = new URLSearchParams(window.location.search);
  if (params.get('view') === 'marketplace') {
    clearQueryTenantRouting();
    return null;
  }

  const host = window.location.hostname.toLowerCase();
  const parts = host.split('.');

  if (host.endsWith('.localhost')) {
    return parts[0] ?? null;
  }

  if (parts.length >= 3 && host.endsWith('hospitality-sas.com')) {
    return parts[0] === 'www' ? null : parts[0] ?? null;
  }

  const queryTenant = params.get('tenant')?.trim();
  if (queryTenant) {
    sessionStorage.setItem(TENANT_SESSION_KEY, queryTenant);
    sessionStorage.setItem(QUERY_ROUTING_SESSION_KEY, 'true');
    return queryTenant;
  }

  if (usesQueryTenantRouting()) {
    return sessionStorage.getItem(TENANT_SESSION_KEY);
  }

  const devTenant = import.meta.env.VITE_DEV_SUBDOMAIN ?? null;
  if (devTenant) {
    sessionStorage.setItem(TENANT_SESSION_KEY, devTenant);
    sessionStorage.setItem(QUERY_ROUTING_SESSION_KEY, 'true');
  }
  return devTenant;
}
