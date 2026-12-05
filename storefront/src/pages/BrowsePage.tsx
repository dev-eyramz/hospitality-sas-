import { lazy, Suspense, useEffect, useMemo, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { useCustomerAuth } from '../hooks/useCustomerAuth';
import { useStorefrontSettings, type StorefrontPageBlock } from '../hooks/useStorefrontSettings';
import { api } from '../lib/api';
import { useTheme } from '../hooks/useTheme';
import { Heart, MessageCircle, Monitor, Moon, Search, Share2, Star, Sun, X } from 'lucide-react';
import { CustomerPaymentPanel } from '../components/CustomerPaymentPanel';
import { usesQueryTenantRouting } from '../lib/tenant';

const DeliveryTrackingMap = lazy(() => import('../components/DeliveryTrackingMap')
  .then(module => ({ default: module.DeliveryTrackingMap })));

interface TenantInfo {
  id: string;
  name: string;
  subdomain: string;
  venueTypeDefault: string | null;
}

interface Venue {
  id: string;
  name: string;
  venueType: string;
  operatingHours: string | null;
}
interface MenuItem {
  id: string;
  name: string;
  description: string | null;
  category: string | null;
  price: number;
  photoUrl: string | null;
  venueId: string;
  currencyCode: string;
  averageRating: number | null;
  ratingCount: number;
}

interface ProductReview {
  id: string;
  rating: number;
  comment: string | null;
  createdAt: string;
  isMine: boolean;
}

interface ProductReviewSummary {
  averageRating: number | null;
  ratingCount: number;
  myReview: ProductReview | null;
  reviews: ProductReview[];
}

interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

interface CheckoutDraft {
  cart: Record<string, number>;
  selectedVenueId: string | null;
  fulfillmentType: 'Pickup' | 'Delivery';
  customerName: string;
  customerPhone: string;
  paymentMethod: 'cash' | 'mobile_money' | 'card';
  deliveryAddress: {
    street: string; city: string; region: string; postalCode: string; country: string; notes: string;
    latitude: number | null; longitude: number | null;
  };
  saveAsRecurring: boolean;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readCheckoutDraft(state: unknown): CheckoutDraft | null {
  if (!isRecord(state) || !isRecord(state.checkoutDraft)) return null;
  const raw = state.checkoutDraft;
  if (!isRecord(raw.cart)) return null;

  const cart: Record<string, number> = {};
  for (const [id, quantity] of Object.entries(raw.cart)) {
    if (id && typeof quantity === 'number' && Number.isInteger(quantity) && quantity > 0 && quantity <= 99)
      cart[id] = quantity;
  }

  const rawAddress = isRecord(raw.deliveryAddress) ? raw.deliveryAddress : {};
  const addressValue = (key: string) => typeof rawAddress[key] === 'string' ? rawAddress[key] as string : '';
  const coordinateValue = (key: string) => typeof rawAddress[key] === 'number' && Number.isFinite(rawAddress[key])
    ? rawAddress[key] as number
    : null;
  return {
    cart,
    selectedVenueId: typeof raw.selectedVenueId === 'string' ? raw.selectedVenueId : null,
    fulfillmentType: raw.fulfillmentType === 'Delivery' ? 'Delivery' : 'Pickup',
    customerName: typeof raw.customerName === 'string' ? raw.customerName : '',
    customerPhone: typeof raw.customerPhone === 'string' ? raw.customerPhone : '',
    paymentMethod: raw.paymentMethod === 'cash' || raw.paymentMethod === 'card'
      ? raw.paymentMethod
      : 'mobile_money',
    deliveryAddress: {
      street: addressValue('street'),
      city: addressValue('city'),
      region: addressValue('region'),
      postalCode: addressValue('postalCode'),
      country: addressValue('country'),
      notes: addressValue('notes'),
      latitude: coordinateValue('latitude'),
      longitude: coordinateValue('longitude'),
    },
    saveAsRecurring: raw.saveAsRecurring === true,
  };
}

function marketplaceUrl(): string {
  if (usesQueryTenantRouting()) {
    const url = new URL('/shop/', window.location.origin);
    url.searchParams.set('view', 'marketplace');
    return url.toString();
  }

  const hostname = window.location.hostname.toLowerCase();
  const apex = hostname === 'localhost' || hostname === '127.0.0.1' || hostname.endsWith('.localhost')
    ? 'localhost'
    : hostname.split('.').slice(-2).join('.');
  const marketHost = apex === 'localhost' ? apex : `www.${apex}`;
  const port = window.location.port ? `:${window.location.port}` : '';
  return `${window.location.protocol}//${marketHost}${port}/shop/`;
}

function formatCurrency(amount: number, currencyCode: string): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode }).format(amount);
}

/**
 * Public landing/menu-browse page — no login required, per spec.
 * Pulls from GET /storefront/tenant, /storefront/venues,
 * /storefront/menu — all [AllowAnonymous] and tenant-scoped by the
 * subdomain server-side (see StorefrontBrowseController).
 *
 * The cart is anonymous; checkout offers tenant-scoped account
 * registration or sign-in while preserving the cart in router state.
 * Order placement still uses the approved CustomerAccount required by
 * POST /storefront/orders (StorefrontOrdersController).
 */
export function BrowsePage() {
  const { session, logout } = useCustomerAuth();
  const { preference, setPreference } = useTheme();
  const location = useLocation();
  const { settings, error: settingsError } = useStorefrontSettings();
  const [initialCheckoutDraft] = useState(() => readCheckoutDraft(location.state));
  const [tenant, setTenant] = useState<TenantInfo | null>(null);
  const [venues, setVenues] = useState<Venue[]>([]);
  const [selectedVenueId, setSelectedVenueId] = useState<string | null>(initialCheckoutDraft?.selectedVenueId ?? null);
  const [menu, setMenu] = useState<MenuItem[]>([]);
  const [menuSearch, setMenuSearch] = useState('');
  const [menuPageNumber, setMenuPageNumber] = useState(1);
  const [menuPageInfo, setMenuPageInfo] = useState<PagedResponse<MenuItem> | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [favoriteItemIds, setFavoriteItemIds] = useState<Set<string>>(() => new Set());
  const [favoritesReady, setFavoritesReady] = useState(false);
  const [favoritesError, setFavoritesError] = useState<string | null>(null);
  const [shareMessage, setShareMessage] = useState<string | null>(null);
  const [reviewMenuItem, setReviewMenuItem] = useState<MenuItem | null>(null);
  const [reviewSummary, setReviewSummary] = useState<ProductReviewSummary | null>(null);
  const [reviewLoading, setReviewLoading] = useState(false);
  const [reviewError, setReviewError] = useState<string | null>(null);
  const [reviewSaved, setReviewSaved] = useState(false);
  const [reviewRating, setReviewRating] = useState(0);
  const [reviewComment, setReviewComment] = useState('');
  const [savingReview, setSavingReview] = useState(false);

  // menuItemId -> quantity. The checkout draft is carried in router
  // state while the customer requests an account or signs in.
  const [cart, setCart] = useState<Record<string, number>>(initialCheckoutDraft?.cart ?? {});
  const [fulfillmentType, setFulfillmentType] = useState<'Pickup' | 'Delivery'>(initialCheckoutDraft?.fulfillmentType ?? 'Pickup');
  const [customerName, setCustomerName] = useState(initialCheckoutDraft?.customerName ?? '');
  const [customerPhone, setCustomerPhone] = useState(initialCheckoutDraft?.customerPhone ?? '');
  const [paymentMethod, setPaymentMethod] = useState<CheckoutDraft['paymentMethod']>(initialCheckoutDraft?.paymentMethod ?? 'mobile_money');
  const [deliveryAddress, setDeliveryAddress] = useState(initialCheckoutDraft?.deliveryAddress ?? {
    street: '', city: '', region: '', postalCode: '', country: '', notes: '', latitude: null, longitude: null,
  });
  const [locationMessage, setLocationMessage] = useState<string | null>(null);
  const [placingOrder, setPlacingOrder] = useState(false);
  const [saveAsRecurring, setSaveAsRecurring] = useState(initialCheckoutDraft?.saveAsRecurring ?? false);
  const [showAccountPrompt, setShowAccountPrompt] = useState(false);
  const [orderError, setOrderError] = useState<string | null>(null);
  const [orderConfirmation, setOrderConfirmation] = useState<string | null>(null);
  const [paymentOrderId, setPaymentOrderId] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    async function loadShell() {
      try {
        const [tenantResult, venueResult] = await Promise.all([
          api.get<TenantInfo>('/tenant'),
          api.get<Venue[]>('/venues'),
        ]);
        if (cancelled) return;
        setTenant(tenantResult);
        setVenues(venueResult);
        const savedVenueId = initialCheckoutDraft?.selectedVenueId;
        const venueId = savedVenueId && venueResult.some((venue) => venue.id === savedVenueId)
          ? savedVenueId
          : venueResult[0]?.id ?? null;
        setSelectedVenueId(venueId);
        if (savedVenueId && venueId !== savedVenueId) setCart({});
      } catch (err) {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load this storefront.');
      }
    }
    loadShell();
    return () => { cancelled = true; };
  }, [initialCheckoutDraft]);

  useEffect(() => {
    if (!tenant) return;
    try {
      const saved = localStorage.getItem(`storefront:favorites:${tenant.id}`);
      const parsed: unknown = saved ? JSON.parse(saved) : [];
      if (!Array.isArray(parsed) || !parsed.every(id => typeof id === 'string')) {
        throw new Error('Saved favorites are invalid.');
      }
      setFavoriteItemIds(new Set(parsed));
      setFavoritesError(null);
    } catch {
      setFavoriteItemIds(new Set());
      setFavoritesError('Saved favorites could not be loaded from this browser.');
    } finally {
      setFavoritesReady(true);
    }
  }, [tenant?.id]);

  useEffect(() => {
    setMenuPageNumber(1);
    setMenu([]);
    setMenuPageInfo(null);
  }, [selectedVenueId, menuSearch]);

  useEffect(() => {
    let cancelled = false;
    async function loadMenu() {
      setLoading(true);
      try {
        const params = new URLSearchParams({ page: String(menuPageNumber), pageSize: '24' });
        if (selectedVenueId) params.set('venueId', selectedVenueId);
        if (menuSearch.trim()) params.set('search', menuSearch.trim());
        const result = await api.get<PagedResponse<MenuItem>>(`/menu?${params.toString()}`);
        if (!cancelled) {
          setMenu(items => menuPageNumber === 1 ? result.items : [...items, ...result.items]);
          setMenuPageInfo(result);
        }
      } catch (err) {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load the menu.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    }
    loadMenu();
    setOrderConfirmation(null);
    return () => { cancelled = true; };
  }, [selectedVenueId, menuSearch, menuPageNumber]);

  useEffect(() => {
    if (!reviewMenuItem) return;
    let cancelled = false;
    setReviewLoading(true);
    setReviewError(null);
    setReviewSaved(false);
    setReviewSummary(null);
    api.get<ProductReviewSummary>(`/menu/${reviewMenuItem.id}/reviews`)
      .then(summary => {
        if (cancelled) return;
        setReviewSummary(summary);
        setReviewRating(summary.myReview?.rating ?? 0);
        setReviewComment(summary.myReview?.comment ?? '');
      })
      .catch(reason => {
        if (!cancelled) setReviewError(reason instanceof Error ? reason.message : 'Reviews could not be loaded.');
      })
      .finally(() => {
        if (!cancelled) setReviewLoading(false);
      });
    return () => { cancelled = true; };
  }, [reviewMenuItem?.id]);

  const grouped = menu.reduce<Record<string, MenuItem[]>>((acc, item) => {
    const key = item.category ?? 'Other';
    (acc[key] ??= []).push(item);
    return acc;
  }, {});

  const menuById = useMemo(() => Object.fromEntries(menu.map((m) => [m.id, m])), [menu]);

  const cartLines = Object.entries(cart).filter(([, qty]) => qty > 0);
  const cartTotal = cartLines.reduce((sum, [id, qty]) => sum + (menuById[id]?.price ?? 0) * qty, 0);
  const cartCount = cartLines.reduce((sum, [, qty]) => sum + qty, 0);
  const cartCurrency = cartLines.map(([id]) => menuById[id]?.currencyCode).find(Boolean) ?? '';

  function adjustQuantity(menuItemId: string, delta: number) {
    setCart((prev) => {
      const next = Math.max(0, (prev[menuItemId] ?? 0) + delta);
      return { ...prev, [menuItemId]: next };
    });
    setOrderConfirmation(null);
  }

  function selectVenue(venueId: string) {
    setSelectedVenueId(venueId);
    setMenuPageNumber(1);
    setCart({});
    setOrderConfirmation(null);
  }

  function toggleFavorite(menuItemId: string) {
    if (!tenant || !favoritesReady) return;
    const next = new Set(favoriteItemIds);
    if (next.has(menuItemId)) next.delete(menuItemId);
    else next.add(menuItemId);
    setFavoriteItemIds(next);
    try {
      localStorage.setItem(`storefront:favorites:${tenant.id}`, JSON.stringify([...next]));
      setFavoritesError(null);
    } catch {
      setFavoritesError('Favorite changed for this visit, but could not be saved in this browser.');
    }
  }

  async function shareProduct(item: MenuItem) {
    const url = new URL(window.location.href);
    url.hash = `product-${item.id}`;
    const shareData = { title: item.name, text: `Take a look at ${item.name}.`, url: url.toString() };
    try {
      if (navigator.share) {
        await navigator.share(shareData);
        setShareMessage(`Shared ${item.name}.`);
        return;
      }
      await navigator.clipboard.writeText(shareData.url);
      setShareMessage(`Link to ${item.name} copied.`);
    } catch (reason) {
      if (reason instanceof DOMException && reason.name === 'AbortError') return;
      setShareMessage('Could not share or copy the product link. You can copy it from the address bar.');
    }
  }

  async function saveProductReview(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!reviewMenuItem || reviewRating < 1) return;
    setSavingReview(true);
    setReviewError(null);
    setReviewSaved(false);
    try {
      const summary = await api.put<ProductReviewSummary>(
        `/menu/${reviewMenuItem.id}/reviews`,
        { rating: reviewRating, comment: reviewComment },
      );
      setReviewSummary(summary);
      setMenu(items => items.map(item => item.id === reviewMenuItem.id
        ? { ...item, averageRating: summary.averageRating, ratingCount: summary.ratingCount }
        : item));
      setReviewSaved(true);
    } catch (reason) {
      setReviewError(reason instanceof Error ? reason.message : 'Your review could not be saved.');
    } finally {
      setSavingReview(false);
    }
  }

  function checkoutRouteState() {
    return {
      checkoutDraft: {
        cart,
        selectedVenueId,
        fulfillmentType,
        customerName,
        customerPhone,
        paymentMethod,
        deliveryAddress,
        saveAsRecurring,
      } satisfies CheckoutDraft,
    };
  }

  async function handleCheckout() {
    if (!session) {
      setShowAccountPrompt(true);
      return;
    }
    if (session.entityType !== 'Individual') {
      setOrderError('Storefront checkout requires an Individual customer account. Sign out and use an Individual account to continue.');
      return;
    }
    if (!selectedVenueId || cartLines.length === 0) return;
    if (!customerName.trim()) {
      setOrderError('Enter the name for this order.');
      return;
    }
    if (!customerPhone.trim()) {
      setOrderError('Enter a phone number for order updates.');
      return;
    }
    if (fulfillmentType === 'Delivery' && !deliveryAddress.street.trim()) {
      setOrderError('Street address is required for delivery orders.');
      return;
    }

    setPlacingOrder(true);
    setOrderError(null);
    try {
      const lines = cartLines.map(([menuItemId, quantity]) => ({ menuItemId, quantity, notes: null }));
      const address = fulfillmentType === 'Delivery'
        ? {
            street: deliveryAddress.street.trim(),
            city: deliveryAddress.city.trim() || null,
            region: deliveryAddress.region.trim() || null,
            postalCode: deliveryAddress.postalCode.trim() || null,
            country: deliveryAddress.country.trim() || null,
            notes: deliveryAddress.notes.trim() || null,
            latitude: deliveryAddress.latitude,
            longitude: deliveryAddress.longitude,
          }
        : null;

      const order = await api.post<{ orderId: string }>('/orders', {
        venueId: selectedVenueId,
        fulfillmentType,
        lines,
        customerName: customerName.trim(),
        customerPhone: customerPhone.trim(),
        paymentMethod,
        deliveryAddress: address,
      });

      let templateWarning: string | null = null;
      if (saveAsRecurring) {
        try {
          await api.post('/orders/templates', {
            venueId: selectedVenueId,
            name: `My usual — ${new Date().toLocaleDateString()}`,
            fulfillmentType,
            lines,
            activeDays: 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
            deliveryAddress: address,
          });
        } catch (err) {
          templateWarning = err instanceof Error
            ? `Order placed, but the recurring template could not be saved: ${err.message}`
            : 'Order placed, but the recurring template could not be saved.';
        }
      }

      setCart({});
      setSaveAsRecurring(false);
      if (paymentMethod === 'cash') {
        setPaymentOrderId(null);
        setOrderConfirmation(templateWarning ??
          `Order placed (#${order.orderId.slice(0, 8)}). Pay cash ${fulfillmentType === 'Delivery' ? 'when your order arrives' : 'when you pick it up'}.`);
      } else {
        setPaymentOrderId(order.orderId);
        setOrderConfirmation(templateWarning ??
          `Order placed (#${order.orderId.slice(0, 8)}). Continue with ${paymentMethod === 'card' ? 'card' : 'mobile money'} payment.`);
      }
    } catch (err) {
      setOrderError(err instanceof Error ? err.message : 'Could not place the order.');
    } finally {
      setPlacingOrder(false);
    }
  }

  function setCurrentDropoffPin() {
    if (!navigator.geolocation) {
      setLocationMessage('This browser does not support location access.');
      return;
    }
    setLocationMessage('Requesting your location…');
    navigator.geolocation.getCurrentPosition(
      position => {
        setDeliveryAddress(address => ({
          ...address,
          latitude: position.coords.latitude,
          longitude: position.coords.longitude,
        }));
        setLocationMessage('Drop-off pin saved. It will be shared with the assigned delivery rider.');
      },
      error => setLocationMessage(`Could not set a drop-off pin: ${error.message}`),
      { enableHighAccuracy: true, maximumAge: 0, timeout: 10_000 },
    );
  }

  function updateDeliveryAddressField(
    field: 'street' | 'city' | 'region' | 'postalCode' | 'country',
    value: string,
  ) {
    setDeliveryAddress(address => ({
      ...address,
      [field]: value,
      latitude: null,
      longitude: null,
    }));
    setLocationMessage(null);
  }

  const pageBuilder = settings?.pageBuilder;
  const hasCustomPage = pageBuilder?.version === 1;

  function renderMenuItems(items: MenuItem[]) {
    return items.map(item => {
      const quantity = cart[item.id] ?? 0;
      const isFavorite = favoriteItemIds.has(item.id);
      const reviewsOpen = reviewMenuItem?.id === item.id;
      return (
        <article
          key={item.id}
          id={`product-${item.id}`}
          className={`menu-card menu-card--${settings?.productHoverEffect ?? 'lift'} flex flex-col gap-2 rounded-xl border p-4`}
          data-hover-effect={settings?.productHoverEffect ?? 'lift'}
          data-transition={settings?.productTransition ?? 'smooth'}
        >
          {item.photoUrl && <img src={item.photoUrl} alt={item.name} className="h-32 w-full rounded-lg object-cover" />}
          <div className="flex items-start justify-between gap-2">
            <span className="font-medium">{item.name}</span>
            <span className="whitespace-nowrap text-sm text-gray-700">{formatCurrency(item.price, item.currencyCode)}</span>
          </div>
          {item.description && <p className="menu-item-details text-sm text-gray-500">{item.description}</p>}
          <div className="mt-1 flex flex-wrap items-center justify-between gap-2 border-t border-gray-100 pt-2">
            <button
              type="button"
              onClick={() => setReviewMenuItem(reviewsOpen ? null : item)}
              aria-expanded={reviewsOpen}
              className="inline-flex min-h-10 items-center gap-1.5 rounded-lg px-2 text-sm text-amber-700 hover:bg-amber-50 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
              aria-label={item.ratingCount > 0
                ? `${item.averageRating?.toFixed(1)} out of 5 stars from ${item.ratingCount} reviews. Open reviews for ${item.name}.`
                : `Rate ${item.name} and read reviews`}
            >
              <Star size={17} fill={item.ratingCount ? 'currentColor' : 'none'} aria-hidden="true" />
              <span>{item.ratingCount ? `${item.averageRating?.toFixed(1)} (${item.ratingCount})` : 'Rate'}</span>
            </button>
            <div className="flex items-center gap-1">
              <button
                type="button"
                onClick={() => toggleFavorite(item.id)}
                disabled={!favoritesReady}
                aria-pressed={isFavorite}
                aria-label={isFavorite ? `Remove ${item.name} from favorites` : `Add ${item.name} to favorites`}
                title={isFavorite ? 'Remove from favorites' : 'Add to favorites'}
                className={`inline-flex h-10 w-10 items-center justify-center rounded-lg transition-colors hover:bg-rose-50 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600 disabled:opacity-50 ${isFavorite ? 'text-rose-600' : 'text-gray-500 hover:text-rose-600'}`}
              >
                <Heart size={19} fill={isFavorite ? 'currentColor' : 'none'} aria-hidden="true" />
              </button>
              <button
                type="button"
                onClick={() => setReviewMenuItem(reviewsOpen ? null : item)}
                aria-expanded={reviewsOpen}
                aria-label={`Read or comment on ${item.name}${item.ratingCount ? `, ${item.ratingCount} reviews` : ''}`}
                title="Reviews and comments"
                className="inline-flex h-10 w-10 items-center justify-center rounded-lg text-gray-500 transition-colors hover:bg-gray-100 hover:text-brand-700 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
              >
                <MessageCircle size={19} aria-hidden="true" />
              </button>
              <button
                type="button"
                onClick={() => void shareProduct(item)}
                aria-label={`Share ${item.name}`}
                title="Share product"
                className="inline-flex h-10 w-10 items-center justify-center rounded-lg text-gray-500 transition-colors hover:bg-gray-100 hover:text-brand-700 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
              >
                <Share2 size={19} aria-hidden="true" />
              </button>
            </div>
          </div>
          {reviewsOpen && (
            <section aria-label={`Reviews for ${item.name}`} className="space-y-3 border-t border-gray-100 pt-3">
              <div className="flex items-center justify-between gap-3">
                <h3 className="font-semibold text-gray-900">Reviews</h3>
                <button
                  type="button"
                  onClick={() => setReviewMenuItem(null)}
                  aria-label={`Close reviews for ${item.name}`}
                  className="inline-flex h-9 w-9 items-center justify-center rounded-lg text-gray-500 hover:bg-gray-100 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
                >
                  <X size={17} aria-hidden="true" />
                </button>
              </div>
              {reviewLoading && <p role="status" className="text-sm text-gray-500">Loading reviews…</p>}
              {reviewError && <p role="alert" className="text-sm text-red-700">{reviewError}</p>}
              {reviewSaved && <p role="status" className="text-sm text-green-700">Your review is saved.</p>}
              {session ? (
                <form onSubmit={event => void saveProductReview(event)} className="space-y-2">
                  <fieldset>
                    <legend className="mb-1 text-sm font-medium text-gray-700">
                      {reviewSummary?.myReview ? 'Update your rating' : 'Your rating'}
                    </legend>
                    <div role="radiogroup" aria-label="Your product rating" className="flex gap-1">
                      {[1, 2, 3, 4, 5].map(value => (
                        <button
                          key={value}
                          type="button"
                          role="radio"
                          aria-checked={reviewRating === value}
                          aria-label={`${value} star${value === 1 ? '' : 's'}`}
                          onClick={() => setReviewRating(value)}
                          className="inline-flex h-10 w-10 items-center justify-center rounded-lg text-amber-600 hover:bg-amber-50 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
                        >
                          <Star size={20} fill={reviewRating >= value ? 'currentColor' : 'none'} aria-hidden="true" />
                        </button>
                      ))}
                    </div>
                  </fieldset>
                  <label className="block text-sm font-medium text-gray-700" htmlFor={`review-comment-${item.id}`}>
                    Comment (optional)
                  </label>
                  <textarea
                    id={`review-comment-${item.id}`}
                    value={reviewComment}
                    onChange={event => setReviewComment(event.target.value)}
                    maxLength={2000}
                    rows={3}
                    placeholder="Share what you liked about this product"
                    className="w-full rounded-lg border px-3 py-2 text-sm"
                  />
                  <div className="flex justify-end">
                    <button
                      type="submit"
                      disabled={savingReview || reviewRating < 1 || reviewLoading}
                      className="min-h-10 rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white hover:bg-brand-700 disabled:cursor-not-allowed disabled:opacity-50"
                    >
                      {savingReview ? 'Saving…' : reviewSummary?.myReview ? 'Update review' : 'Post review'}
                    </button>
                  </div>
                </form>
              ) : (
                <p className="text-sm text-gray-600">
                  <Link to="/login" state={checkoutRouteState()} className="font-medium text-brand-700 underline underline-offset-2">Log in</Link>
                  {' '}to rate or comment on this product.
                </p>
              )}
              {reviewSummary && (
                <div className="space-y-3">
                  {reviewSummary.reviews.length === 0
                    ? <p className="text-sm text-gray-500">No reviews yet. Be the first to share your experience.</p>
                    : reviewSummary.reviews.map(review => (
                      <article key={review.id} className="border-t border-gray-100 pt-3">
                        <div className="flex items-center justify-between gap-3">
                          <span className="text-sm font-medium text-gray-800">{review.isMine ? 'Your review' : 'Storefront customer'}</span>
                          <span className="inline-flex items-center gap-1 text-sm text-amber-700" aria-label={`${review.rating} out of 5 stars`}>
                            <Star size={14} fill="currentColor" aria-hidden="true" /> {review.rating}/5
                          </span>
                        </div>
                        <time className="text-xs text-gray-500" dateTime={review.createdAt}>{new Date(review.createdAt).toLocaleDateString()}</time>
                        {review.comment && <p className="mt-1 whitespace-pre-wrap text-sm text-gray-700">{review.comment}</p>}
                      </article>
                    ))}
                </div>
              )}
            </section>
          )}
          <div className="mt-1 flex items-center justify-end gap-3">
            {quantity > 0 && (
              <>
                <button onClick={() => adjustQuantity(item.id, -1)} className="h-11 w-11 rounded-full border text-lg text-gray-600" aria-label={`Remove one ${item.name}`}>−</button>
                <span className="w-4 text-center text-sm">{quantity}</span>
              </>
            )}
            <button onClick={() => adjustQuantity(item.id, 1)} className="h-11 w-11 rounded-full bg-brand-600 text-lg text-white shadow-sm transition-transform hover:scale-105" aria-label={`Add one ${item.name}`}>+</button>
          </div>
        </article>
      );
    });
  }

  function renderMenuBlock(block: StorefrontPageBlock) {
    const category = block.productCategory?.trim();
    const entries = category
      ? Object.entries(grouped).filter(([name]) => name === category)
      : Object.entries(grouped);
    if (loading) return <p className="text-sm text-gray-600">Loading menu…</p>;
    if (entries.length === 0)
      return <p className="text-sm text-gray-600">{category ? `No products in ${category} yet.` : 'Nothing on the menu yet — check back soon.'}</p>;
    return (
      <>
        {block.title && <h3 className="mb-4 text-base font-semibold text-gray-800">{block.title}</h3>}
        {entries.map(([name, items]) => (
          <section key={name} className="mb-6">
            {!category && <h4 className="mb-3 text-sm font-medium text-gray-700">{name}</h4>}
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">{renderMenuItems(items)}</div>
          </section>
        ))}
      </>
    );
  }

  function renderPageBlock(block: StorefrontPageBlock) {
    const position = {
      gridColumn: `${block.column + 1} / span ${block.columnSpan}`,
      gridRow: `${block.row + 1} / span ${block.rowSpan}`,
    };
    const blockBody = block.type === 'menu'
      ? renderMenuBlock(block)
      : (
        <>
          {block.imageUrl && (
            <img src={block.imageUrl} alt={block.title ?? ''} className="mb-3 max-h-56 w-full rounded-lg object-cover" />
          )}
          {block.title && <h2 className="text-xl font-semibold text-gray-900">{block.title}</h2>}
          {block.text && <p className="mt-2 max-w-prose whitespace-pre-wrap text-sm leading-6 text-gray-700">{block.text}</p>}
          {block.buttonLabel && block.buttonUrl && (
            <a href={block.buttonUrl} className="mt-4 inline-flex rounded-md bg-brand-600 px-4 py-2 text-sm font-medium text-white hover:bg-brand-700">
              {block.buttonLabel}
            </a>
          )}
        </>
      );
    return (
      <div
        key={block.id}
        id={block.type === 'menu' ? 'menu' : undefined}
        style={position}
        className={`storefront-builder-block min-w-0 overflow-hidden rounded-xl border border-gray-200 bg-white p-4 ${block.type === 'hero' ? 'bg-brand-50' : ''}`}
      >
        {blockBody}
      </div>
    );
  }

  if (error) {
    return (
      <div className="max-w-md mx-auto mt-16 p-6 text-center text-gray-600">
        <p role="alert">{error}</p>
      </div>
    );
  }

  return (
    <div className="pb-24">
      <header
        className="storefront-header relative flex flex-wrap items-center justify-between gap-3 overflow-hidden border-b px-4 py-4 sm:px-6"
      >
        {settings?.wallpaperUrl && <img src={settings.wallpaperUrl} alt="" aria-hidden="true" className="absolute inset-0 h-full w-full object-cover opacity-20" />}
        <div className="relative z-10 flex w-full flex-wrap items-center justify-between gap-3">
        <div className="flex items-center gap-3">
          {settings?.logoUrl && <img src={settings.logoUrl} alt="" className="h-9 w-9 rounded-full object-cover" referrerPolicy="no-referrer" />}
          <div>
            <span className="font-semibold text-lg block leading-tight">{settings?.shopName || tenant?.name || 'Storefront'}</span>
            {settings?.tagline && <span className="text-xs text-gray-500">{settings.tagline}</span>}
            {settings?.headerContent && <span className="block max-w-prose text-xs text-gray-600">{settings.headerContent}</span>}
          </div>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-3 sm:gap-4">
        <a href={marketplaceUrl()} className="text-sm text-brand-600">Browse marketplace</a>
        {session ? (
          <div className="flex flex-wrap items-center gap-3 text-sm sm:gap-4">
            {session.entityType === 'Team'
              ? <Link to="/team" className="text-brand-600">My team</Link>
              : <Link to="/orders" className="text-brand-600">My orders</Link>}
            <Link to="/reservations" className="text-brand-600">Reservations</Link>
            <Link to="/communications" className="text-brand-600">Communication preferences</Link>
            <button onClick={logout} className="text-gray-600">Log out ({session.email})</button>
          </div>
        ) : (
          <div className="flex gap-4 text-sm">
            <Link to="/reservations" className="text-brand-600">Reserve a table</Link>
            <Link to="/login" className="text-brand-600">Log in</Link>
            <Link to="/register" className="text-brand-600 font-medium">Register</Link>
          </div>
        )}
        <label className="shop-theme-control" title="Choose appearance">
          {preference === 'system' ? <Monitor size={15} aria-hidden="true" /> : preference === 'dark' ? <Moon size={15} aria-hidden="true" /> : <Sun size={15} aria-hidden="true" />}
          <span className="sr-only">Appearance</span>
          <select aria-label="Appearance preference" value={preference} onChange={event => setPreference(event.target.value as 'light' | 'dark' | 'system')}>
            <option value="system">System</option><option value="light">Light</option><option value="dark">Dark</option>
          </select>
        </label>
        </div>
        </div>
      </header>

      {!hasCustomPage && settings?.bannerImageUrl && (
        <div className="storefront-banner relative h-40 overflow-hidden sm:h-56" role="img" aria-label={`${settings.shopName || tenant?.name || 'Store'} banner`}>
          <img src={settings.bannerImageUrl} alt="" aria-hidden="true" className="h-full w-full object-cover" />
        </div>
      )}

      {venues.length > 1 && (
        <div className="flex gap-2 overflow-x-auto px-4 sm:px-6 py-3 border-b">
          {venues.map((v) => (
            <button
              key={v.id}
              onClick={() => selectVenue(v.id)}
              className={`shrink-0 px-3 py-1.5 rounded-full text-sm border ${
                selectedVenueId === v.id
                  ? 'border-brand-600 bg-brand-50 text-brand-700'
                  : 'border-gray-200 text-gray-600'
              }`}
            >
              {v.name}
            </button>
          ))}
        </div>
      )}

      {settings?.orderingPaused && (
        <div className="mx-4 sm:mx-6 mt-4 rounded-lg bg-amber-50 text-amber-800 text-sm px-4 py-3">
          {settings.pausedMessage ?? 'Online ordering is paused right now. You can still browse the menu.'}
        </div>
      )}
      {settingsError && (
        <div className="mx-4 sm:mx-6 mt-4 rounded-lg bg-amber-50 text-amber-800 text-sm px-4 py-3">
          Storefront settings could not be loaded: {settingsError}
        </div>
      )}
      {(favoritesError || shareMessage) && (
        <div className="mx-4 mt-3 flex flex-wrap gap-x-4 gap-y-1 text-sm sm:mx-6">
          {favoritesError && <p role="status" className="text-amber-800">{favoritesError}</p>}
          {shareMessage && <p role="status" className="text-gray-600">{shareMessage}</p>}
        </div>
      )}

      {!hasCustomPage && (settings?.description || settings?.openingHours || settings?.address || settings?.contactPhone) && (
        <div className="mx-4 sm:mx-6 mt-4 text-sm text-gray-600 space-y-1">
          {settings.description && <p>{settings.description}</p>}
          {settings.openingHours && <p><span className="text-gray-400">Hours:</span> {settings.openingHours}</p>}
          {settings.address && <p><span className="text-gray-400">Find us:</span> {settings.address}</p>}
          {settings.contactPhone && <p><span className="text-gray-400">Call:</span> {settings.contactPhone}</p>}
        </div>
      )}

      {orderConfirmation && (
        <div className="mx-4 sm:mx-6 mt-4 rounded-lg bg-green-50 text-green-700 text-sm px-4 py-3">
          {orderConfirmation}
        </div>
      )}
      {paymentOrderId && (
        <CustomerPaymentPanel
          orderId={paymentOrderId}
          initialPaymentType={paymentMethod === 'card' ? 'CARD' : 'MOMO'}
          onClose={() => setPaymentOrderId(null)}
          onPaymentUpdate={payment => setOrderConfirmation(
            ['successful', 'succeeded'].includes(payment.status.toLowerCase())
              ? `Payment received for order #${paymentOrderId.slice(0, 8)}.`
              : payment.status.toLowerCase() === 'failed'
                ? `Payment failed for order #${paymentOrderId.slice(0, 8)}. Try again from My orders.`
                : `Payment initiated for order #${paymentOrderId.slice(0, 8)}; waiting for provider confirmation.`,
          )}
        />
      )}

      <main className="px-4 sm:px-6 py-6">
        <label className="mb-6 flex max-w-md items-center gap-2 rounded-lg border bg-white px-3 py-2">
          <Search size={16} className="text-gray-400" aria-hidden="true" />
          <span className="sr-only">Search menu</span>
          <input
            value={menuSearch}
            onChange={event => {
              setMenuSearch(event.target.value);
              setMenuPageNumber(1);
            }}
            placeholder="Search menu items"
            className="min-w-0 flex-1 bg-transparent text-sm outline-none"
          />
        </label>
        {pageBuilder?.version === 1 ? (
          pageBuilder.sections.filter(section => section.visible).map(section => (
            <section key={section.id} className="storefront-builder-section mb-10">
              <h2 className="mb-4 text-lg font-semibold text-gray-900">{section.name}</h2>
              <div className="storefront-builder-canvas grid grid-cols-12 auto-rows-[36px] gap-3">
                {section.blocks.map(renderPageBlock)}
              </div>
            </section>
          ))
        ) : loading && menu.length === 0 ? (
          <p className="text-gray-500">Loading menu…</p>
        ) : menu.length === 0 ? (
          <p className="text-gray-500">Nothing on the menu yet — check back soon.</p>
        ) : (
          <div
            aria-label="Menu items"
            className="max-h-[70dvh] overflow-y-auto overscroll-contain pr-2 focus-visible:outline focus-visible:outline-2 focus-visible:outline-brand-600"
            tabIndex={0}
          >
            {Object.entries(grouped).map(([category, items]) => (
              <section key={category} id={category === 'Other' ? 'menu' : undefined} className="mb-8">
                <h2 className="mb-3 text-base font-semibold text-gray-800">{category}</h2>
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">{renderMenuItems(items)}</div>
              </section>
            ))}
          </div>
        )}
        {menuPageInfo && menuPageInfo.page < menuPageInfo.totalPages && (
          <div className="mt-8 flex flex-col items-center gap-2">
            <p className="text-xs text-gray-500">
              Showing {menu.length} of {menuPageInfo.totalCount} items
            </p>
            <button
              type="button"
              onClick={() => setMenuPageNumber(current => current + 1)}
              disabled={loading}
              className="rounded-lg border px-4 py-2 text-sm font-medium text-brand-700 disabled:opacity-50"
            >
              {loading ? 'Loading…' : 'Load more menu items'}
            </button>
          </div>
        )}
      </main>

      <footer className="flex flex-wrap gap-4 border-t px-4 sm:px-6 py-5 text-sm text-brand-600">
        {settings?.footerContent && <p className="w-full max-w-3xl text-sm text-gray-600">{settings.footerContent}</p>}
        {settings?.termsAndConditions && <Link to="/terms">Terms and conditions</Link>}
        {settings?.privacyPolicy && <Link to="/privacy">Privacy policy</Link>}
      </footer>

      {cartCount > 0 && (
        <div className="fixed bottom-0 left-0 right-0 border-t bg-white px-4 sm:px-6 py-3 shadow-[0_-2px_8px_rgba(0,0,0,0.06)] max-h-[55vh] overflow-y-auto">
          <div className="max-w-3xl mx-auto flex flex-col gap-2">
            <div className="flex flex-wrap items-center gap-3">
              <label className="text-sm text-gray-700">Fulfillment:</label>
              <select value={fulfillmentType} onChange={(e) => setFulfillmentType(e.target.value as 'Pickup' | 'Delivery')} className="border rounded-lg px-2 py-1 text-sm">
                <option value="Pickup">Pickup</option>
                <option value="Delivery">Delivery</option>
              </select>
            </div>
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
              <label className="text-sm text-gray-700">
                Name
                <input
                  required
                  autoComplete="name"
                  maxLength={120}
                  className="mt-1 w-full rounded-lg border px-3 py-2 text-sm"
                  value={customerName}
                  onChange={event => setCustomerName(event.target.value)}
                  placeholder="Name for this order"
                />
              </label>
              <label className="text-sm text-gray-700">
                Phone number
                <input
                  required
                  type="tel"
                  autoComplete="tel"
                  maxLength={40}
                  className="mt-1 w-full rounded-lg border px-3 py-2 text-sm"
                  value={customerPhone}
                  onChange={event => setCustomerPhone(event.target.value)}
                  placeholder="For order updates"
                />
              </label>
              <label className="text-sm text-gray-700 sm:col-span-2">
                Payment method
                <select
                  value={paymentMethod}
                  onChange={event => setPaymentMethod(event.target.value as CheckoutDraft['paymentMethod'])}
                  className="mt-1 w-full rounded-lg border px-3 py-2 text-sm"
                >
                  <option value="mobile_money">Mobile Money</option>
                  <option value="card">Card</option>
                  <option value="cash">Cash on {fulfillmentType === 'Delivery' ? 'delivery' : 'pickup'}</option>
                </select>
              </label>
            </div>
            {fulfillmentType === 'Delivery' && (
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                <input className="border rounded-lg px-3 py-2 text-sm sm:col-span-2" placeholder="Street address *" value={deliveryAddress.street} onChange={(e) => updateDeliveryAddressField('street', e.target.value)} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="City" value={deliveryAddress.city} onChange={(e) => updateDeliveryAddressField('city', e.target.value)} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Region/State" value={deliveryAddress.region} onChange={(e) => updateDeliveryAddressField('region', e.target.value)} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Postal code" value={deliveryAddress.postalCode} onChange={(e) => updateDeliveryAddressField('postalCode', e.target.value)} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Country" value={deliveryAddress.country} onChange={(e) => updateDeliveryAddressField('country', e.target.value)} />
                <input className="border rounded-lg px-3 py-2 text-sm sm:col-span-2" placeholder="Delivery notes (optional)" value={deliveryAddress.notes} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, notes: e.target.value })} />
                <div className="sm:col-span-2">
                  <button type="button" onClick={setCurrentDropoffPin} className="text-sm font-medium text-brand-700 underline underline-offset-2">
                    {deliveryAddress.latitude != null ? 'Update drop-off pin from my location' : 'Use my current location as the drop-off pin'}
                  </button>
                  {deliveryAddress.latitude != null && (
                    <button
                      type="button"
                      onClick={() => {
                        setDeliveryAddress(address => ({ ...address, latitude: null, longitude: null }));
                        setLocationMessage('Drop-off pin removed. The rider will use the written address.');
                      }}
                      className="ml-3 text-sm text-gray-600 underline underline-offset-2"
                    >
                      Remove pin
                    </button>
                  )}
                  <p className="mt-1 text-xs text-gray-500">Choose this only if you are at the delivery address. Your location is used as the drop-off point and shared with the assigned rider.</p>
                  {locationMessage && <p role="status" className="mt-1 text-xs text-gray-600">{locationMessage}</p>}
                  {deliveryAddress.latitude != null && deliveryAddress.longitude != null && (
                    <Suspense fallback={<p className="mt-2 text-xs text-gray-500">Loading map…</p>}>
                      <DeliveryTrackingMap
                        latitude={deliveryAddress.latitude}
                        longitude={deliveryAddress.longitude}
                        updatedAt={null}
                      />
                    </Suspense>
                  )}
                </div>
              </div>
            )}
            {session && (
              <label className="flex items-center gap-2 text-xs text-gray-500">
                <input type="checkbox" checked={saveAsRecurring} onChange={(e) => setSaveAsRecurring(e.target.checked)} />
                Save this as a recurring order I can reorder later
              </label>
            )}
            {orderError && <p role="alert" className="text-sm">{orderError}</p>}
            <div className="flex items-center justify-between gap-3">
              <span className="text-sm text-gray-600">
                {cartCount} item{cartCount !== 1 ? 's' : ''} · {cartCurrency ? formatCurrency(cartTotal, cartCurrency) : cartTotal.toFixed(2)}
                {settings && settings.minOrderAmount > cartTotal && (
                  <span className="block text-xs text-amber-700">Minimum order {cartCurrency ? formatCurrency(settings.minOrderAmount, cartCurrency) : settings.minOrderAmount.toFixed(2)}</span>
                )}
              </span>
              <button
                onClick={handleCheckout}
                disabled={placingOrder || !!settings?.orderingPaused || (fulfillmentType === 'Delivery' && !deliveryAddress.street.trim())}
                className="bg-brand-600 text-white rounded-lg px-5 py-2 font-medium disabled:opacity-50"
              >
                {placingOrder ? 'Placing order…' : session ? 'Checkout' : 'Continue to checkout'}
              </button>
            </div>
          </div>
        </div>
      )}
      {showAccountPrompt && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 p-4">
          <section
            role="dialog"
            aria-modal="true"
            aria-labelledby="checkout-account-title"
            className="w-full max-w-md rounded-2xl bg-white p-6 shadow-xl"
          >
            <h2 id="checkout-account-title" className="text-lg font-semibold">An account is needed to check out</h2>
            <p className="mt-2 text-sm text-gray-600">
              You can browse without an account. Request an Individual account from this store to place an order. The store will review your request before you can sign in.
            </p>
            <div className="mt-5 flex flex-col gap-3">
              <Link
                to="/register"
                state={checkoutRouteState()}
                className="rounded-lg bg-brand-600 px-4 py-2.5 text-center text-sm font-medium text-white"
              >
                Request an Individual account
              </Link>
              <Link
                to="/login"
                state={checkoutRouteState()}
                className="rounded-lg border px-4 py-2.5 text-center text-sm font-medium text-gray-700"
              >
                I already have an account
              </Link>
              <button type="button" onClick={() => setShowAccountPrompt(false)} className="text-sm text-gray-500">
                Keep browsing
              </button>
            </div>
          </section>
        </div>
      )}
    </div>
  );
}
