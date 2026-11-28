export interface MarketplaceStorefront {
  name: string;
  subdomain: string;
  venueType: string | null;
  countryCode: string | null;
  currencyCode: string;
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

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function storefrontOrigin(store: MarketplaceStorefront): string {
  const hostname = window.location.hostname.toLowerCase();
  const apex = hostname === 'localhost' || hostname === '127.0.0.1'
    ? 'localhost'
    : hostname.split('.').slice(-2).join('.');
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

export async function listMarketplaceStorefronts(): Promise<MarketplaceStorefront[]> {
  const response = await fetch('/api/v1/marketplace/storefronts', {
    headers: { Accept: 'application/json' },
  });
  const body = await response.text();

  if (!response.ok)
    throw new Error(responseError(body, response.statusText, response.status));

  return body ? JSON.parse(body) as MarketplaceStorefront[] : [];
}

export async function listMarketplaceProducts(store: MarketplaceStorefront): Promise<MarketplaceProduct[]> {
  const response = await fetch(`${storefrontOrigin(store)}/api/v1/storefront/menu`, {
    headers: { Accept: 'application/json' },
  });
  const body = await response.text();
  if (!response.ok)
    throw new Error(responseError(body, response.statusText, response.status));

  const items: unknown = body ? JSON.parse(body) : [];
  if (!Array.isArray(items))
    throw new Error('The storefront returned an invalid catalog response.');

  return items.map((value): MarketplaceProduct => {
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
}
