export interface MarketplaceStorefront {
  name: string;
  subdomain: string;
  venueType: string | null;
  countryCode: string | null;
  currencyCode: string;
  storefrontHost?: string | null;
}

export interface MarketplaceProduct {
  id: string;
  name: string;
  description: string | null;
  category: string | null;
  price: number;
  currencyCode: string;
  photoUrl: string | null;
  venueId: string;
  storefront: MarketplaceStorefront;
}

export interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function storefrontOrigin(store: MarketplaceStorefront): string {
  if (store.storefrontHost)
    return `${window.location.protocol}//${store.storefrontHost}`;

  const hostname = window.location.hostname.toLowerCase();
  const isLocal = hostname === 'localhost' || hostname === '127.0.0.1' || hostname.endsWith('.localhost');
  if (!isLocal && hostname.endsWith('.up.railway.app'))
    throw new Error('The storefront domain is not configured. Ask your platform administrator to configure the storefront base domain and wildcard DNS.');

  const apex = isLocal ? 'localhost' : hostname.split('.').slice(-2).join('.');
  const port = window.location.port ? `:${window.location.port}` : '';
  return `${window.location.protocol}//${store.subdomain}.${apex}${port}`;
}

export function getStorefrontUrl(store: MarketplaceStorefront): string {
  return `${storefrontOrigin(store)}/shop/`;
}

function responseError(body: string, statusText: string, status: number): string {
  try {
    const error = JSON.parse(body) as { error?: string; message?: string };
    return error.error || error.message || statusText || `HTTP ${status}`;
  } catch {
    return body || statusText || `HTTP ${status}`;
  }
}

export async function listMarketplaceStorefronts(page = 1): Promise<PagedResponse<MarketplaceStorefront>> {
  const response = await fetch(`/api/v1/marketplace/storefronts?page=${page}&pageSize=24`, {
    headers: { Accept: 'application/json' },
  });
  const body = await response.text();

  if (!response.ok)
    throw new Error(responseError(body, response.statusText, response.status));

  const result: unknown = body ? JSON.parse(body) : null;
  if (!isRecord(result) || !Array.isArray(result.items) ||
      typeof result.page !== 'number' || typeof result.pageSize !== 'number' ||
      typeof result.totalCount !== 'number' || typeof result.totalPages !== 'number') {
    throw new Error('The marketplace returned an invalid storefront response.');
  }
  return {
    items: result.items as MarketplaceStorefront[],
    page: result.page,
    pageSize: result.pageSize,
    totalCount: result.totalCount,
    totalPages: result.totalPages,
  };
}

export async function listMarketplaceProducts(
  store: MarketplaceStorefront,
  page = 1,
): Promise<PagedResponse<MarketplaceProduct>> {
  const response = await fetch(`${storefrontOrigin(store)}/api/v1/storefront/menu?page=${page}&pageSize=24`, {
    headers: { Accept: 'application/json' },
  });
  const body = await response.text();
  if (!response.ok)
    throw new Error(responseError(body, response.statusText, response.status));

  const result: unknown = body ? JSON.parse(body) : null;
  if (!isRecord(result) || !Array.isArray(result.items) ||
      typeof result.page !== 'number' || typeof result.pageSize !== 'number' ||
      typeof result.totalCount !== 'number' || typeof result.totalPages !== 'number')
    throw new Error('The storefront returned an invalid catalog response.');

  const items = result.items.map((value): MarketplaceProduct => {
    if (!isRecord(value) ||
        typeof value.id !== 'string' ||
        typeof value.name !== 'string' ||
        typeof value.price !== 'number' ||
        !Number.isFinite(value.price) ||
        typeof value.currencyCode !== 'string' ||
        typeof value.venueId !== 'string' ||
        !(value.description === null || typeof value.description === 'string') ||
        !(value.category === null || typeof value.category === 'string') ||
        !(value.photoUrl === null || typeof value.photoUrl === 'string')) {
      throw new Error('The storefront returned an invalid catalog item.');
    }

    return {
      id: value.id,
      name: value.name,
      description: value.description,
      category: value.category,
      price: value.price,
      currencyCode: value.currencyCode,
      photoUrl: value.photoUrl,
      venueId: value.venueId,
      storefront: store,
    };
  });
  return {
    items,
    page: result.page,
    pageSize: result.pageSize,
    totalCount: result.totalCount,
    totalPages: result.totalPages,
  };
}
