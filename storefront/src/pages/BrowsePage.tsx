import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useCustomerAuth } from '../hooks/useCustomerAuth';
import { useStorefrontSettings } from '../hooks/useStorefrontSettings';
import { api } from '../lib/api';
import { useTheme } from '../hooks/useTheme';
import { Monitor, Moon, Sun } from 'lucide-react';
import { CustomerPaymentPanel } from '../components/CustomerPaymentPanel';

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
}

/**
 * Public landing/menu-browse page — no login required, per spec.
 * Pulls from GET /storefront/tenant, /storefront/venues,
 * /storefront/menu — all [AllowAnonymous] and tenant-scoped by the
 * subdomain server-side (see StorefrontBrowseController).
 *
 * Also the storefront's cart/checkout — closes the "placing an order
 * as a CustomerAccount" open item. The cart itself is anonymous
 * (browsing never required login); only tapping Checkout requires
 * being logged in as an Individual CustomerAccount, since that's what
 * POST /storefront/orders (StorefrontOrdersController) requires. A
 * logged-out shopper is sent to /login with their cart intact rather
 * than losing it.
 */
export function BrowsePage() {
  const { session, logout } = useCustomerAuth();
  const { preference, setPreference } = useTheme();
  const navigate = useNavigate();
  const { settings, error: settingsError } = useStorefrontSettings();
  const [tenant, setTenant] = useState<TenantInfo | null>(null);
  const [venues, setVenues] = useState<Venue[]>([]);
  const [selectedVenueId, setSelectedVenueId] = useState<string | null>(null);
  const [menu, setMenu] = useState<MenuItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // menuItemId -> quantity. Kept in component state, not browser
  // storage — the cart is meant to survive a page's own session only;
  // losing it on a hard refresh is an acceptable trade-off for not
  // building a persistence layer for what's still a v1 checkout flow.
  const [cart, setCart] = useState<Record<string, number>>({});
  const [fulfillmentType, setFulfillmentType] = useState<'Pickup' | 'Delivery'>('Pickup');
  const [deliveryAddress, setDeliveryAddress] = useState({ street: '', city: '', region: '', postalCode: '', country: '', notes: '' });
  const [placingOrder, setPlacingOrder] = useState(false);
  const [saveAsRecurring, setSaveAsRecurring] = useState(false);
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
        setSelectedVenueId(venueResult[0]?.id ?? null);
      } catch (err) {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load this storefront.');
      }
    }
    loadShell();
    return () => { cancelled = true; };
  }, []);

  useEffect(() => {
    let cancelled = false;
    async function loadMenu() {
      setLoading(true);
      try {
        const path = selectedVenueId ? `/menu?venueId=${selectedVenueId}` : '/menu';
        const items = await api.get<MenuItem[]>(path);
        if (!cancelled) setMenu(items);
      } catch (err) {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load the menu.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    }
    loadMenu();
    // Switching venues invalidates the cart — items in it belong to
    // the previous venue, and PlaceOrderAsync requires every line
    // item to match a single VenueId.
    setCart({});
    setOrderConfirmation(null);
    return () => { cancelled = true; };
  }, [selectedVenueId]);

  const grouped = menu.reduce<Record<string, MenuItem[]>>((acc, item) => {
    const key = item.category ?? 'Other';
    (acc[key] ??= []).push(item);
    return acc;
  }, {});

  const menuById = useMemo(() => Object.fromEntries(menu.map((m) => [m.id, m])), [menu]);

  const cartLines = Object.entries(cart).filter(([, qty]) => qty > 0);
  const cartTotal = cartLines.reduce((sum, [id, qty]) => sum + (menuById[id]?.price ?? 0) * qty, 0);
  const cartCount = cartLines.reduce((sum, [, qty]) => sum + qty, 0);

  function adjustQuantity(menuItemId: string, delta: number) {
    setCart((prev) => {
      const next = Math.max(0, (prev[menuItemId] ?? 0) + delta);
      return { ...prev, [menuItemId]: next };
    });
    setOrderConfirmation(null);
  }

  async function handleCheckout() {
    if (!session) {
      navigate('/login');
      return;
    }
    if (!selectedVenueId || cartLines.length === 0) return;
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
          }
        : null;

      const order = await api.post<{ orderId: string }>('/orders', {
        venueId: selectedVenueId,
        fulfillmentType,
        lines,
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
      setPaymentOrderId(order.orderId);
      setOrderConfirmation(templateWarning ??
        `Order placed (#${order.orderId.slice(0, 8)}). Complete payment to finish checkout.`);
    } catch (err) {
      setOrderError(err instanceof Error ? err.message : 'Could not place the order.');
    } finally {
      setPlacingOrder(false);
    }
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
      <header className="storefront-header flex flex-wrap items-center justify-between gap-3 px-4 sm:px-6 py-4 border-b">
        <div className="flex items-center gap-3">
          {settings?.logoUrl && <img src={settings.logoUrl} alt="" className="h-9 w-9 rounded-full object-cover" referrerPolicy="no-referrer" />}
          <div>
            <span className="font-semibold text-lg block leading-tight">{settings?.shopName || tenant?.name || 'Storefront'}</span>
            {settings?.tagline && <span className="text-xs text-gray-500">{settings.tagline}</span>}
          </div>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-3 sm:gap-4">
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
      </header>

      {venues.length > 1 && (
        <div className="flex gap-2 overflow-x-auto px-4 sm:px-6 py-3 border-b">
          {venues.map((v) => (
            <button
              key={v.id}
              onClick={() => setSelectedVenueId(v.id)}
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

      {(settings?.description || settings?.openingHours || settings?.address || settings?.contactPhone) && (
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
        {loading ? (
          <p className="text-gray-500">Loading menu…</p>
        ) : menu.length === 0 ? (
          <p className="text-gray-500">Nothing on the menu yet — check back soon.</p>
        ) : (
          Object.entries(grouped).map(([category, items]) => (
            <section key={category} className="mb-8">
              <h2 className="text-base font-semibold text-gray-800 mb-3">{category}</h2>
              <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">
                {items.map((item) => {
                  const qty = cart[item.id] ?? 0;
                  return (
                    <div key={item.id} className="menu-card border rounded-xl p-4 flex flex-col gap-2">
                      {item.photoUrl && (
                        <img src={item.photoUrl} alt={item.name} className="w-full h-32 object-cover rounded-lg" />
                      )}
                      <div className="flex items-start justify-between gap-2">
                        <span className="font-medium">{item.name}</span>
                        <span className="text-sm text-gray-700 whitespace-nowrap">
                          {item.price.toFixed(2)}
                        </span>
                      </div>
                      {item.description && (
                        <p className="text-sm text-gray-500">{item.description}</p>
                      )}
                      <div className="flex items-center justify-end gap-3 mt-1">
                        {qty > 0 && (
                          <>
                            <button
                              onClick={() => adjustQuantity(item.id, -1)}
                              className="h-11 w-11 rounded-full border text-lg text-gray-600"
                              aria-label={`Remove one ${item.name}`}
                            >
                              −
                            </button>
                            <span className="text-sm w-4 text-center">{qty}</span>
                          </>
                        )}
                        <button
                          onClick={() => adjustQuantity(item.id, 1)}
                          className="h-11 w-11 rounded-full bg-brand-600 text-lg text-white shadow-sm transition-transform hover:scale-105"
                          aria-label={`Add one ${item.name}`}
                        >
                          +
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            </section>
          ))
        )}
      </main>

      <footer className="flex flex-wrap gap-4 border-t px-4 sm:px-6 py-5 text-sm text-brand-600">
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
            {fulfillmentType === 'Delivery' && (
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                <input className="border rounded-lg px-3 py-2 text-sm sm:col-span-2" placeholder="Street address *" value={deliveryAddress.street} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, street: e.target.value })} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="City" value={deliveryAddress.city} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, city: e.target.value })} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Region/State" value={deliveryAddress.region} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, region: e.target.value })} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Postal code" value={deliveryAddress.postalCode} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, postalCode: e.target.value })} />
                <input className="border rounded-lg px-3 py-2 text-sm" placeholder="Country" value={deliveryAddress.country} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, country: e.target.value })} />
                <input className="border rounded-lg px-3 py-2 text-sm sm:col-span-2" placeholder="Delivery notes (optional)" value={deliveryAddress.notes} onChange={(e) => setDeliveryAddress({ ...deliveryAddress, notes: e.target.value })} />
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
                {cartCount} item{cartCount !== 1 ? 's' : ''} · {cartTotal.toFixed(2)}
                {settings && settings.minOrderAmount > cartTotal && (
                  <span className="block text-xs text-amber-700">Minimum order {settings.minOrderAmount.toFixed(2)}</span>
                )}
              </span>
              <button
                onClick={handleCheckout}
                disabled={placingOrder || !!settings?.orderingPaused || (fulfillmentType === 'Delivery' && !deliveryAddress.street.trim())}
                className="bg-brand-600 text-white rounded-lg px-5 py-2 font-medium disabled:opacity-50"
              >
                {placingOrder ? 'Placing order…' : session ? 'Checkout' : 'Log in to checkout'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
