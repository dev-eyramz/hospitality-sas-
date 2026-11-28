export interface MarketplaceStorefront {
  name: string;
  subdomain: string;
  venueType: string | null;
  countryCode: string | null;
  currencyCode: string;
}

export async function listMarketplaceStorefronts(): Promise<MarketplaceStorefront[]> {
  const response = await fetch('/api/v1/marketplace/storefronts', {
    headers: { Accept: 'application/json' },
  });
  const body = await response.text();

  if (!response.ok) {
    let message = response.statusText;
    try {
      const error = JSON.parse(body) as { error?: string; message?: string };
      message = error.error || error.message || message;
    } catch {
      if (body) message = body;
    }
    throw new Error(message || `HTTP ${response.status}`);
  }

  return body ? JSON.parse(body) as MarketplaceStorefront[] : [];
}
