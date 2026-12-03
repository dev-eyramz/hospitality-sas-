import { useEffect, useMemo, useState } from 'react';
import { ArrowUpRight, Search, ShoppingBag } from 'lucide-react';
import {
  getStorefrontUrl,
  listMarketplaceProducts,
  listMarketplaceStorefronts,
  type PagedResponse,
  type MarketplaceProduct,
  type MarketplaceStorefront,
} from '../lib/marketplaceApi';

export function MarketplacePage() {
  const [storefronts, setStorefronts] = useState<MarketplaceStorefront[]>([]);
  const [products, setProducts] = useState<MarketplaceProduct[]>([]);
  const [storePage, setStorePage] = useState(1);
  const [storePageInfo, setStorePageInfo] = useState<PagedResponse<MarketplaceStorefront> | null>(null);
  const [productPages, setProductPages] = useState<Record<string, { page: number; totalPages: number }>>({});
  const [catalogErrors, setCatalogErrors] = useState<{ name: string; message: string }[]>([]);
  const [search, setSearch] = useState('');
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    async function loadMarketplace() {
      setLoading(true);
      setProducts([]);
      setProductPages({});
      setCatalogErrors([]);
      try {
        const storeResult = await listMarketplaceStorefronts(storePage);
        const stores = storeResult.items;
        if (cancelled) return;
        setStorefronts(stores);
        setStorePageInfo(storeResult);

        const loadedProducts: MarketplaceProduct[] = [];
        const loadedPages: Record<string, { page: number; totalPages: number }> = {};
        const failedCatalogs: { name: string; message: string }[] = [];
        for (let offset = 0; offset < stores.length; offset += 8) {
          const batch = stores.slice(offset, offset + 8);
          const results = await Promise.all(batch.map(async (store) => {
            try {
              return { store, result: await listMarketplaceProducts(store), error: null };
            } catch (err) {
              return {
                store,
                result: null,
                error: err instanceof Error ? err.message : 'Could not load this storefront catalog.',
              };
            }
          }));
          if (cancelled) return;

          for (const result of results) {
            if (result.result) {
              loadedProducts.push(...result.result.items);
              loadedPages[result.store.subdomain] = {
                page: result.result.page,
                totalPages: result.result.totalPages,
              };
            }
            if (result.error) failedCatalogs.push({ name: result.store.name, message: result.error });
          }
          setProducts([...loadedProducts]);
          setProductPages({ ...loadedPages });
          setCatalogErrors([...failedCatalogs]);
        }
      } catch (err) {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load the marketplace.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    }
    void loadMarketplace();
    return () => { cancelled = true; };
  }, [storePage]);

  async function loadMoreProducts() {
    const remaining = storefronts.filter((store) => {
      const progress = productPages[store.subdomain];
      return progress && progress.page < progress.totalPages;
    });
    if (remaining.length === 0) return;

    setLoadingMore(true);
    try {
      for (let offset = 0; offset < remaining.length; offset += 8) {
        const batch = remaining.slice(offset, offset + 8);
        const results = await Promise.all(batch.map(async (store) => {
          const progress = productPages[store.subdomain];
          if (!progress) return { store, result: null, error: 'Catalog page state is missing.' };
          try {
            return {
              store,
              result: await listMarketplaceProducts(store, progress.page + 1),
              error: null,
            };
          } catch (err) {
            return {
              store,
              result: null,
              error: err instanceof Error ? err.message : 'Could not load more products.',
            };
          }
        }));

        for (const result of results) {
          if (result.result) {
            setProducts(current => [...current, ...result.result.items]);
            setProductPages(current => ({
              ...current,
              [result.store.subdomain]: {
                page: result.result.page,
                totalPages: result.result.totalPages,
              },
            }));
          } else {
            setCatalogErrors(current => [...current, { name: result.store.name, message: result.error ?? 'Could not load more products.' }]);
          }
        }
      }
    } finally {
      setLoadingMore(false);
    }
  }

  const normalizedSearch = search.trim().toLocaleLowerCase();
  const filteredProducts = useMemo(() => {
    if (!normalizedSearch) return products;
    return products.filter((product) =>
      [
        product.name,
        product.description,
        product.category,
        product.storefront.name,
        product.storefront.venueType,
        product.storefront.countryCode,
      ].some((value) => value?.toLocaleLowerCase().includes(normalizedSearch)),
    );
  }, [normalizedSearch, products]);
  const filteredStorefronts = useMemo(() => {
    if (!normalizedSearch) return storefronts;
    return storefronts.filter((store) =>
      [store.name, store.venueType, store.countryCode]
        .some((value) => value?.toLocaleLowerCase().includes(normalizedSearch)),
    );
  }, [normalizedSearch, storefronts]);

  const searchDescription = useMemo(() => {
    const query = search.trim().toLocaleLowerCase();
    return query ? `Search results for “${search.trim()}”` : 'Available across participating storefronts';
  }, [search]);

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
            Shop across local storefronts
          </h1>
          <p className="mt-3 text-slate-600">
            Search products and meals from participating businesses in one place. Browse without an account; request an account from a shop when you are ready to check out.
          </p>
          <label className="mt-6 flex items-center gap-2 rounded-xl border bg-white px-3 py-2.5 shadow-sm">
            <Search size={18} className="text-slate-400" aria-hidden="true" />
            <span className="sr-only">Search storefronts</span>
            <input
              className="w-full bg-transparent text-sm outline-none placeholder:text-slate-600"
              placeholder="Search products, meals, categories, or shops"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
          </label>
        </div>

        <div className="mt-10">
          {error ? (
            <p role="alert" className="rounded-lg bg-red-50 px-4 py-3 text-sm text-red-700">{error}</p>
          ) : (
            <>
              <section aria-labelledby="marketplace-products-title">
                <div className="mb-4 flex flex-wrap items-baseline justify-between gap-2">
                  <h2 id="marketplace-products-title" className="text-xl font-semibold text-slate-900">Products and meals</h2>
                  <p className="text-sm text-slate-500">{searchDescription}</p>
                </div>
                {loading && products.length === 0 ? (
                  <p className="text-sm text-slate-500">Loading products from participating storefronts…</p>
                ) : filteredProducts.length === 0 ? (
                  <p className="rounded-xl border bg-white p-6 text-sm text-slate-600">
                    {loading
                      ? 'Loading matching products…'
                      : products.length
                        ? 'No products match that search.'
                        : 'No products are available yet. Please check back soon.'}
                  </p>
                ) : (
                  <div
                    aria-label="Marketplace products"
                    className="max-h-[70dvh] overflow-y-auto overscroll-contain pr-2 focus-visible:outline focus-visible:outline-2 focus-visible:outline-brand-600"
                    tabIndex={0}
                  >
                    <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
                      {filteredProducts.map((product) => (
                        <article key={`${product.storefront.subdomain}:${product.id}`} className="overflow-hidden rounded-2xl border bg-white shadow-sm">
                          {product.photoUrl && (
                            <img src={product.photoUrl} alt={product.name} className="h-44 w-full object-cover" />
                          )}
                          <div className="p-5">
                            <div className="flex items-start justify-between gap-3">
                              <h3 className="font-semibold text-slate-900">{product.name}</h3>
                              <span className="shrink-0 text-sm font-semibold text-slate-800">
                                {product.price.toFixed(2)} {product.currencyCode}
                              </span>
                            </div>
                            {product.category && <p className="mt-1 text-xs text-slate-500">{product.category}</p>}
                            {product.description && <p className="mt-3 line-clamp-2 text-sm text-slate-600">{product.description}</p>}
                            <div className="mt-4 flex items-center justify-between gap-3 border-t pt-3">
                              <span className="truncate text-sm text-slate-600">{product.storefront.name}</span>
                              <a
                                className="inline-flex shrink-0 items-center gap-1 text-sm font-medium text-brand-600"
                                href={getStorefrontUrl(product.storefront)}
                              >
                                Visit shop <ArrowUpRight size={15} aria-hidden="true" />
                              </a>
                            </div>
                          </div>
                        </article>
                      ))}
                    </div>
                  </div>
                )}
                {catalogErrors.length > 0 && (
                  <div role="status" className="mt-4 rounded-lg bg-amber-50 px-4 py-3 text-sm text-amber-800">
                    Could not load catalogs from {catalogErrors.map((failure) => failure.name).join(', ')}.
                    <span className="sr-only"> {catalogErrors.map((failure) => failure.message).join(' ')}</span>
                  </div>
                )}
                {loading && products.length > 0 && (
                  <p className="mt-3 text-xs text-slate-500">Loading remaining storefront catalogs…</p>
                )}
                {Object.values(productPages).some(progress => progress.page < progress.totalPages) && (
                  <button
                    type="button"
                    onClick={() => void loadMoreProducts()}
                    disabled={loadingMore}
                    className="mt-5 rounded-lg border px-4 py-2 text-sm font-medium text-brand-700 disabled:opacity-50"
                  >
                    {loadingMore ? 'Loading products…' : 'Load more products'}
                  </button>
                )}
              </section>

              <section aria-labelledby="marketplace-stores-title" className="mt-12">
                <h2 id="marketplace-stores-title" className="mb-4 text-xl font-semibold text-slate-900">Participating storefronts</h2>
                {filteredStorefronts.length === 0 ? (
                  <p className="rounded-xl border bg-white p-6 text-sm text-slate-600">
                    {loading
                      ? 'Loading storefronts…'
                      : storefronts.length
                        ? 'No storefronts match that search.'
                        : 'No storefronts are available yet. Please check back soon.'}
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
                            <h3 className="truncate font-semibold text-slate-900">{store.name}</h3>
                            <p className="mt-1 text-sm text-slate-500">
                              {[store.venueType, store.countryCode].filter(Boolean).join(' · ') || 'Storefront'}
                            </p>
                          </div>
                        </div>
                        <a
                          className="mt-5 inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white hover:opacity-90"
                          href={getStorefrontUrl(store)}
                        >
                          Visit storefront <ArrowUpRight size={16} aria-hidden="true" />
                        </a>
                      </article>
                    ))}
                  </div>
                )}
                {storePageInfo && storePageInfo.totalPages > 1 && (
                  <div className="mt-6 flex items-center justify-between">
                    <p className="text-sm text-slate-500">
                      {storePageInfo.totalCount} storefronts · Page {storePageInfo.page} of {storePageInfo.totalPages}
                    </p>
                    <div className="flex gap-2">
                      <button
                        type="button"
                        disabled={storePage <= 1 || loading}
                        onClick={() => setStorePage(current => current - 1)}
                        className="rounded-lg border px-3 py-1.5 text-sm disabled:opacity-50"
                      >
                        Previous
                      </button>
                      <button
                        type="button"
                        disabled={storePage >= storePageInfo.totalPages || loading}
                        onClick={() => setStorePage(current => current + 1)}
                        className="rounded-lg border px-3 py-1.5 text-sm disabled:opacity-50"
                      >
                        Next
                      </button>
                    </div>
                  </div>
                )}
              </section>
            </>
          )}
        </div>
      </section>
    </main>
  );
}
