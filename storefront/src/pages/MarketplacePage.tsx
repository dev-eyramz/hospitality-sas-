import { useEffect, useMemo, useState } from 'react';
import { ArrowUpRight, Search, ShoppingBag } from 'lucide-react';
import { listMarketplaceStorefronts, type MarketplaceStorefront } from '../lib/marketplaceApi';

function storefrontUrl(store: MarketplaceStorefront): string {
  const hostname = window.location.hostname.toLowerCase();
  const apex = hostname === 'localhost' || hostname === '127.0.0.1'
    ? 'localhost'
    : hostname.split('.').slice(-2).join('.');
  const port = window.location.port ? `:${window.location.port}` : '';
  return `${window.location.protocol}//${store.subdomain}.${apex}${port}/shop/`;
}

export function MarketplacePage() {
  const [storefronts, setStorefronts] = useState<MarketplaceStorefront[]>([]);
  const [search, setSearch] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    listMarketplaceStorefronts()
      .then((results) => { if (!cancelled) setStorefronts(results); })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load storefronts.');
      })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, []);

  const filteredStorefronts = useMemo(() => {
    const query = search.trim().toLocaleLowerCase();
    if (!query) return storefronts;
    return storefronts.filter((store) =>
      [store.name, store.venueType, store.countryCode]
        .some((value) => value?.toLocaleLowerCase().includes(query)),
    );
  }, [search, storefronts]);

  return (
    <main className="min-h-screen bg-slate-50">
      <header className="border-b bg-white">
        <div className="mx-auto flex max-w-6xl items-center gap-3 px-4 py-4 sm:px-6">
          <ShoppingBag className="text-brand-600" aria-hidden="true" />
          <span className="text-lg font-semibold">Hospitality Market</span>
        </div>
      </header>

      <section className="mx-auto max-w-6xl px-4 py-12 sm:px-6">
        <div className="max-w-2xl">
          <p className="text-sm font-semibold uppercase tracking-wide text-brand-600">One place to discover local businesses</p>
          <h1 className="mt-3 text-3xl font-bold tracking-tight text-slate-900 sm:text-4xl">
            Find your next favourite
          </h1>
          <p className="mt-3 text-slate-600">
            Browse participating storefronts and their menus without an account. You can request an account when you are ready to check out.
          </p>
          <label className="mt-6 flex items-center gap-2 rounded-xl border bg-white px-3 py-2.5 shadow-sm">
            <Search size={18} className="text-slate-400" aria-hidden="true" />
            <span className="sr-only">Search storefronts</span>
            <input
              className="w-full bg-transparent text-sm outline-none"
              placeholder="Search by shop, type, or country"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
          </label>
        </div>

        <div className="mt-10">
          {loading ? (
            <p className="text-sm text-slate-500">Loading storefronts…</p>
          ) : error ? (
            <p role="alert" className="rounded-lg bg-red-50 px-4 py-3 text-sm text-red-700">{error}</p>
          ) : filteredStorefronts.length === 0 ? (
            <p className="rounded-xl border bg-white p-6 text-sm text-slate-600">
              {storefronts.length ? 'No storefronts match that search.' : 'No storefronts are available yet. Please check back soon.'}
            </p>
          ) : (
            <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
              {filteredStorefronts.map((store) => (
                <article key={store.subdomain} className="rounded-2xl border bg-white p-5 shadow-sm">
                  <div className="flex items-start gap-3">
                    <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-brand-50 text-brand-600">
                      <ShoppingBag size={20} aria-hidden="true" />
                    </span>
                    <div className="min-w-0">
                      <h2 className="truncate font-semibold text-slate-900">{store.name}</h2>
                      <p className="mt-1 text-sm text-slate-500">
                        {[store.venueType, store.countryCode].filter(Boolean).join(' · ') || 'Storefront'}
                      </p>
                    </div>
                  </div>
                  <a
                    className="mt-5 inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white hover:opacity-90"
                    href={storefrontUrl(store)}
                  >
                    Visit storefront <ArrowUpRight size={16} aria-hidden="true" />
                  </a>
                </article>
              ))}
            </div>
          )}
        </div>
      </section>
    </main>
  );
}
