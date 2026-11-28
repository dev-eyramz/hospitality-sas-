/**
 * Resolves which tenant's storefront this is, for DISPLAY purposes
 * only (e.g. "Welcome to Mama Cordelia's"). This is NOT how the
 * backend scopes requests — the API always derives the tenant from
 * the Host header's subdomain via TenantResolutionMiddleware,
 * server-side, on every request. Nothing here is trusted input; it's
 * just so the UI knows what to call itself before the first API
 * response comes back (e.g. GET /api/v1/storefront/tenant).
 *
 * In production, mama-cordelia.hospitality-sas.com IS the subdomain
 * the browser's Host header carries — no query param needed. Locally,
 * there's no real subdomain (you're on localhost:5174), so we fall
 * back to a ?tenant= query param or VITE_DEV_SUBDOMAIN so local dev
 * can still exercise the tenant-scoped flows.
 */
export function resolveSubdomainForDisplay(): string | null {
  const host = window.location.hostname;
  const parts = host.split('.');

  if (host.endsWith('.localhost')) {
    return parts[0] ?? null;
  }

  // "mama-cordelia.hospitality-sas.com" -> "mama-cordelia".
  // Bare "hospitality-sas.com" or "localhost" has no tenant segment.
  if (parts.length >= 3 && host.endsWith('hospitality-sas.com')) {
    return parts[0] === 'www' ? null : parts[0] ?? null;
  }

  const params = new URLSearchParams(window.location.search);
  return params.get('tenant') ?? import.meta.env.VITE_DEV_SUBDOMAIN ?? null;
}
