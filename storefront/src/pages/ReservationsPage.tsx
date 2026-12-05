import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface Venue {
  id: string;
  name: string;
}

interface MenuItem {
  id: string;
  name: string;
  description: string | null;
  category: string | null;
  price: number;
  currencyCode: string;
}

interface AvailableTable {
  id: string;
  label: string;
  seatCapacity: number;
}

interface AvailableRoom {
  roomId: string;
  roomNumber: string;
  roomTypeName: string;
  nightlyRate: number;
  currencyCode: string;
  capacity: number;
  ratePlanId: string | null;
  stayTotal: number | null;
  roomTypeId: string | null;
  depositRequiredAmount: number;
  depositDueDate: string | null;
}

interface ReservationPackage {
  id: string;
  name: string;
  description: string | null;
  price: number;
  pricingBasis: 'PerGuest' | 'PerBooking';
  currencyCode: string;
  items: { name: string; quantity: number; quantityBasis: 'PerGuest' | 'PerBooking' }[];
}

interface PaymentSettings {
  tableDepositEnabled: boolean;
  tableDepositCalculationType: 'Fixed' | 'Percentage';
  tableDepositValue: number;
  tableNoShowFeeCalculationType: 'Fixed' | 'Percentage';
  tableNoShowFeeValue: number;
  paymentHoldMinutes: number;
}

interface PaymentOptions {
  provider: string;
  partners: { code: string; accountType: string; name: string | null }[];
  supportsHostedCardCheckout: boolean;
}

interface BookingPaymentResult {
  bookingType: 'table' | 'hotel';
  bookingId: string;
  status: string;
  depositAmount: number;
  currency: string | null;
  paymentAttemptId: string | null;
  clientSecret: string | null;
  redirectHtml: string | null;
}

interface Reservation {
  id: string;
  venueId: string;
  venueName: string;
  partySize: number;
  reservationTime: string;
  status: string;
  notes: string | null;
  createdAt: string;
  diningTableLabel: string | null;
}

interface HotelReservation {
  id: string;
  status: string;
  checkIn: string;
  checkOut: string;
  adults: number;
  children: number;
  currencyCode: string;
  roomRate: number;
  depositRequiredAmount: number;
  depositCollectedAmount: number;
  balance: number;
  roomNumber: string | null;
  roomTypeName: string | null;
}

const STATUS_LABEL: Record<string, string> = {
  Requested: 'Awaiting confirmation',
  PaymentPending: 'Awaiting deposit payment',
  Confirmed: 'Confirmed',
  Seated: 'Seated',
  Completed: 'Completed',
  Cancelled: 'Cancelled',
  NoShow: 'No-show',
};

function localDateTimeValue(date: Date) {
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000);
  return local.toISOString().slice(0, 16);
}

function localDateValue(date: Date) {
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000);
  return local.toISOString().slice(0, 10);
}

export function ReservationsPage() {
  const [venues, setVenues] = useState<Venue[]>([]);
  const [reservations, setReservations] = useState<Reservation[]>([]);
  const [hotelReservations, setHotelReservations] = useState<HotelReservation[]>([]);
  const [menuItems, setMenuItems] = useState<MenuItem[]>([]);
  const [reservationPackages, setReservationPackages] = useState<ReservationPackage[]>([]);
  const [paymentSettings, setPaymentSettings] = useState<PaymentSettings | null>(null);
  const [paymentOptions, setPaymentOptions] = useState<PaymentOptions | null>(null);
  const [selectedPackageId, setSelectedPackageId] = useState('');
  const [paymentForm, setPaymentForm] = useState({
    channel: 'mobile_money' as 'mobile_money' | 'card',
    partnerCode: '', accountNumber: '', accountName: '', email: '',
    expiryDateMonth: '', expiryDateYear: '', cvv: '',
  });
  const [bookingPayment, setBookingPayment] = useState<BookingPaymentResult | null>(null);
  const [paymentOptionsError, setPaymentOptionsError] = useState<string | null>(null);
  const [loadingPaymentOptions, setLoadingPaymentOptions] = useState(false);
  const [availableTables, setAvailableTables] = useState<AvailableTable[]>([]);
  const [availableRooms, setAvailableRooms] = useState<AvailableRoom[]>([]);
  const [selectedTableId, setSelectedTableId] = useState('');
  const [selectedRoomId, setSelectedRoomId] = useState('');
  const [menuQuantities, setMenuQuantities] = useState<Record<string, number>>({});
  const [venueId, setVenueId] = useState('');
  const [reservationTime, setReservationTime] = useState('');
  const [partySize, setPartySize] = useState(2);
  const [checkIn, setCheckIn] = useState(() => localDateValue(new Date(Date.now() + 86_400_000)));
  const [checkOut, setCheckOut] = useState(() => localDateValue(new Date(Date.now() + 2 * 86_400_000)));
  const [adults, setAdults] = useState(1);
  const [children, setChildren] = useState(0);
  const [notes, setNotes] = useState('');
  const [loading, setLoading] = useState(true);
  const [loadingAvailability, setLoadingAvailability] = useState(false);
  const [loadingRoomAvailability, setLoadingRoomAvailability] = useState(false);
  const [loadingMenu, setLoadingMenu] = useState(false);
  const [loadingPaymentSettings, setLoadingPaymentSettings] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const [bookingRoom, setBookingRoom] = useState(false);
  const [ordering, setOrdering] = useState(false);
  const [cancellingId, setCancellingId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [availabilityError, setAvailabilityError] = useState<string | null>(null);
  const [roomAvailabilityError, setRoomAvailabilityError] = useState<string | null>(null);
  const [hotelReservationsError, setHotelReservationsError] = useState<string | null>(null);
  const [menuError, setMenuError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const selectedPackage = reservationPackages.find(item => item.id === selectedPackageId);
  const selectedPackageTotal = selectedPackage
    ? selectedPackage.price * (selectedPackage.pricingBasis === 'PerGuest' ? partySize : 1)
    : 0;
  const depositEstimate = paymentSettings
    ? paymentSettings.tableDepositCalculationType === 'Percentage'
      ? selectedPackageTotal * paymentSettings.tableDepositValue / 100
      : Math.min(paymentSettings.tableDepositValue, selectedPackageTotal)
    : 0;
  const selectedRoom = availableRooms.find(item => item.roomId === selectedRoomId);
  const matchingPartners = useMemo(() => paymentOptions?.partners.filter(partner => {
    const type = partner.accountType.toLowerCase();
    return paymentForm.channel === 'card' ? type.includes('card') : type.includes('momo') || type.includes('mobile');
  }) ?? [], [paymentForm.channel, paymentOptions?.partners]);
  const usesHostedCardCheckout = paymentForm.channel === 'card'
    && !!paymentOptions?.supportsHostedCardCheckout
    && !paymentForm.partnerCode;

  async function load() {
    setLoading(true);
    setError(null);
    try {
      const [venueResult, reservationResult] = await Promise.all([
        api.get<Venue[]>('/venues'),
        api.get<Reservation[]>('/reservations'),
      ]);
      setVenues(venueResult);
      setReservations(reservationResult);
      setVenueId(current => current || venueResult[0]?.id || '');
      setHotelReservationsError(null);
      try {
        setHotelReservations(await api.get<HotelReservation[]>('/hotel-reservations'));
      } catch (err) {
        setHotelReservations([]);
        setHotelReservationsError(err instanceof Error ? err.message : 'Could not load room reservations.');
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load reservations.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void load();
  }, []);

  useEffect(() => {
    setSelectedPackageId('');
  }, [venueId]);

  useEffect(() => {
    let active = true;
    if (!venueId) {
      setReservationPackages([]);
      return () => { active = false; };
    }

    setLoadingPaymentSettings(true);
    api.get<PaymentSettings>('/reservations/payment-settings')
      .then(settings => { if (active) setPaymentSettings(settings); })
      .catch(err => {
        if (active) setError(err instanceof Error ? err.message : 'Could not load reservation payment settings.');
      })
      .finally(() => { if (active) setLoadingPaymentSettings(false); });
    api.get<ReservationPackage[]>(`/reservations/packages?venueId=${encodeURIComponent(venueId)}`)
      .then(items => { if (active) setReservationPackages(items); })
      .catch(err => {
        if (active) setError(err instanceof Error ? err.message : 'Could not load reservation packages.');
      });

    return () => { active = false; };
  }, [venueId]);

  useEffect(() => {
    if (paymentForm.partnerCode === '__hosted__' && paymentForm.channel === 'card' && paymentOptions?.supportsHostedCardCheckout)
      return;
    if (matchingPartners.some(partner => partner.code === paymentForm.partnerCode)) return;
    const defaultPartner = matchingPartners[0]?.code
      ?? (paymentForm.channel === 'card' && paymentOptions?.supportsHostedCardCheckout ? '__hosted__' : '');
    setPaymentForm(current => ({ ...current, partnerCode: defaultPartner }));
  }, [matchingPartners, paymentForm.channel, paymentForm.partnerCode, paymentOptions?.supportsHostedCardCheckout]);

  useEffect(() => {
    const attemptId = bookingPayment?.paymentAttemptId;
    if (!attemptId || bookingPayment.status.toLowerCase() !== 'pending') return;
    const endpoint = bookingPayment.bookingType === 'table'
      ? `/reservations/payment-attempts/${attemptId}/refresh`
      : `/hotel-reservations/payment-attempts/${attemptId}/refresh`;
    const timer = window.setInterval(() => {
      void api.post<{ status: string; bookingId: string }>(endpoint)
        .then(result => {
          setBookingPayment(current => current ? { ...current, status: result.status } : current);
          if (result.status.toLowerCase() !== 'pending') {
            setMessage(result.status.toLowerCase() === 'succeeded'
              ? 'Deposit received. Your reservation is secured.'
              : `Payment status: ${result.status}.`);
            void load();
          }
        })
        .catch(err => setError(err instanceof Error ? err.message : 'Could not refresh the booking payment.'));
    }, 5000);
    return () => window.clearInterval(timer);
  }, [bookingPayment?.paymentAttemptId, bookingPayment?.status, bookingPayment?.bookingType]);

  useEffect(() => {
    const needsCollection = paymentSettings?.tableDepositEnabled || (selectedRoom?.depositRequiredAmount ?? 0) > 0;
    if (!needsCollection || paymentOptions) return;
    let active = true;
    setLoadingPaymentOptions(true);
    setPaymentOptionsError(null);
    api.get<PaymentOptions>('/reservations/payment-options')
      .then(options => { if (active) setPaymentOptions(options); })
      .catch(err => {
        if (active) setPaymentOptionsError(err instanceof Error ? err.message : 'Could not load payment providers.');
      })
      .finally(() => { if (active) setLoadingPaymentOptions(false); });
    return () => { active = false; };
  }, [paymentSettings?.tableDepositEnabled, selectedRoom?.depositRequiredAmount, paymentOptions]);

  function collectionDetails() {
    return {
      channel: paymentForm.channel,
      partnerCode: paymentForm.partnerCode === '__hosted__' ? undefined : paymentForm.partnerCode || undefined,
      accountNumber: usesHostedCardCheckout ? undefined : paymentForm.accountNumber || undefined,
      accountName: paymentForm.accountName || undefined,
      email: paymentForm.email || undefined,
      expiryDateMonth: Number(paymentForm.expiryDateMonth) || 0,
      expiryDateYear: Number(paymentForm.expiryDateYear) || 0,
      cvv: paymentForm.cvv || undefined,
    };
  }

  function renderCollectionFields() {
    return (
      <div className="space-y-3">
        {loadingPaymentOptions && <p role="status" className="text-sm text-gray-600">Loading tenant payment providers…</p>}
        {paymentOptionsError && <p role="alert" className="text-sm text-red-700">{paymentOptionsError}</p>}
        {paymentOptions && (
          <>
            <label className="block text-sm font-medium">
              Payment method
              <select value={paymentForm.channel} onChange={event => setPaymentForm(current => ({
                ...current, channel: event.target.value as 'mobile_money' | 'card', partnerCode: '',
              }))} className="mt-1 block w-full border px-3 py-2">
                <option value="mobile_money">Mobile money</option>
                <option value="card">Card</option>
              </select>
            </label>
            <label className="block text-sm font-medium">
              Provider
              <select required value={paymentForm.partnerCode} onChange={event => setPaymentForm(current => ({
                ...current, partnerCode: event.target.value,
              }))} className="mt-1 block w-full border px-3 py-2">
                <option value="">Choose provider</option>
                {matchingPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
                {paymentForm.channel === 'card' && paymentOptions.supportsHostedCardCheckout
                  && <option value="__hosted__">Secure hosted card checkout</option>}
              </select>
            </label>
            {paymentForm.channel === 'mobile_money' ? (
              <>
                <label className="block text-sm font-medium">
                  Payer mobile number
                  <input required autoComplete="tel" value={paymentForm.accountNumber}
                    onChange={event => setPaymentForm(current => ({ ...current, accountNumber: event.target.value }))}
                    className="mt-1 block w-full border px-3 py-2" placeholder="024 000 0000" />
                </label>
                <label className="block text-sm font-medium">
                  Account holder name
                  <input value={paymentForm.accountName} onChange={event => setPaymentForm(current => ({ ...current, accountName: event.target.value }))}
                    className="mt-1 block w-full border px-3 py-2" />
                </label>
              </>
            ) : usesHostedCardCheckout ? (
              <label className="block text-sm font-medium">
                Email for secure checkout
                <input required type="email" autoComplete="email" value={paymentForm.email}
                  onChange={event => setPaymentForm(current => ({ ...current, email: event.target.value }))}
                  className="mt-1 block w-full border px-3 py-2" />
              </label>
            ) : (
              <>
                <label className="block text-sm font-medium">
                  Cardholder name
                  <input autoComplete="cc-name" value={paymentForm.accountName}
                    onChange={event => setPaymentForm(current => ({ ...current, accountName: event.target.value }))}
                    className="mt-1 block w-full border px-3 py-2" />
                </label>
                <label className="block text-sm font-medium">
                  Email
                  <input type="email" autoComplete="email" value={paymentForm.email}
                    onChange={event => setPaymentForm(current => ({ ...current, email: event.target.value }))}
                    className="mt-1 block w-full border px-3 py-2" />
                </label>
                <label className="block text-sm font-medium">
                  Card number
                  <input required inputMode="numeric" autoComplete="cc-number" value={paymentForm.accountNumber}
                    onChange={event => setPaymentForm(current => ({ ...current, accountNumber: event.target.value }))}
                    className="mt-1 block w-full border px-3 py-2" />
                </label>
                <div className="grid grid-cols-3 gap-2">
                  <label className="block text-sm font-medium">Month
                    <input required inputMode="numeric" autoComplete="cc-exp-month" value={paymentForm.expiryDateMonth}
                      onChange={event => setPaymentForm(current => ({ ...current, expiryDateMonth: event.target.value }))}
                      className="mt-1 block w-full border px-3 py-2" placeholder="MM" />
                  </label>
                  <label className="block text-sm font-medium">Year
                    <input required inputMode="numeric" autoComplete="cc-exp-year" value={paymentForm.expiryDateYear}
                      onChange={event => setPaymentForm(current => ({ ...current, expiryDateYear: event.target.value }))}
                      className="mt-1 block w-full border px-3 py-2" placeholder="YYYY" />
                  </label>
                  <label className="block text-sm font-medium">CVV
                    <input required inputMode="numeric" autoComplete="cc-csc" value={paymentForm.cvv}
                      onChange={event => setPaymentForm(current => ({ ...current, cvv: event.target.value }))}
                      className="mt-1 block w-full border px-3 py-2" />
                  </label>
                </div>
              </>
            )}
            {paymentOptions.partners.length === 0 && !paymentOptions.supportsHostedCardCheckout
              && <p role="alert" className="text-sm text-red-700">No active collection methods are available.</p>}
          </>
        )}
      </div>
    );
  }

  useEffect(() => {
    let active = true;
    if (!venueId) {
      setMenuItems([]);
      return () => { active = false; };
    }

    setLoadingMenu(true);
    setMenuError(null);
    api.get<MenuItem[]>(`/menu?venueId=${encodeURIComponent(venueId)}`)
      .then(items => {
        if (active) setMenuItems(items);
      })
      .catch(err => {
        if (active) setMenuError(err instanceof Error ? err.message : 'Could not load the current menu.');
      })
      .finally(() => {
        if (active) setLoadingMenu(false);
      });

    return () => { active = false; };
  }, [venueId]);

  useEffect(() => {
    let active = true;
    if (!venueId || !reservationTime || partySize < 1 || partySize > 20) {
      setAvailableTables([]);
      setSelectedTableId('');
      setAvailabilityError(null);
      return () => { active = false; };
    }

    setLoadingAvailability(true);
    setAvailabilityError(null);
    const query = new URLSearchParams({
      venueId,
      partySize: String(partySize),
      reservationTime: new Date(reservationTime).toISOString(),
    });
    api.get<AvailableTable[]>(`/reservations/availability/tables?${query}`)
      .then(tables => {
        if (!active) return;
        setAvailableTables(tables);
        setSelectedTableId(current => tables.some(table => table.id === current) ? current : '');
      })
      .catch(err => {
        if (active) {
          setAvailableTables([]);
          setSelectedTableId('');
          setAvailabilityError(err instanceof Error ? err.message : 'Could not check table availability.');
        }
      })
      .finally(() => {
        if (active) setLoadingAvailability(false);
      });

    return () => { active = false; };
  }, [venueId, reservationTime, partySize]);

  useEffect(() => {
    let active = true;
    if (!venueId || !checkIn || !checkOut || checkOut <= checkIn || adults < 1) {
      setAvailableRooms([]);
      setSelectedRoomId('');
      setRoomAvailabilityError(null);
      return () => { active = false; };
    }

    setLoadingRoomAvailability(true);
    setRoomAvailabilityError(null);
    const query = new URLSearchParams({ venueId, checkIn, checkOut, adults: String(adults), children: String(children) });
    api.get<AvailableRoom[]>(`/hotel-reservations/availability?${query}`)
      .then(rooms => {
        if (!active) return;
        setAvailableRooms(rooms);
        setSelectedRoomId(current => rooms.some(room => room.roomId === current) ? current : '');
      })
      .catch(err => {
        if (active) {
          setAvailableRooms([]);
          setSelectedRoomId('');
          setRoomAvailabilityError(err instanceof Error ? err.message : 'Could not check room availability.');
        }
      })
      .finally(() => {
        if (active) setLoadingRoomAvailability(false);
      });

    return () => { active = false; };
  }, [venueId, checkIn, checkOut, adults, children]);

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!venueId || !reservationTime) return;
    if (!paymentSettings) {
      setError('Reservation payment requirements could not be loaded. Refresh and try again.');
      return;
    }
    if (paymentSettings?.tableDepositEnabled && (!selectedPackageId || !paymentForm.partnerCode)) {
      setError('Choose a package and payment provider to secure this reservation.');
      return;
    }

    setSubmitting(true);
    setError(null);
    setMessage(null);
    try {
      const result = await api.post<Omit<BookingPaymentResult, 'bookingType' | 'bookingId'> & { id: string }>('/reservations', {
        venueId,
        partySize,
        reservationTime: new Date(reservationTime).toISOString(),
        notes: notes.trim() || null,
        diningTableId: selectedTableId || null,
        servicePackageId: selectedPackageId || null,
        collection: paymentSettings?.tableDepositEnabled ? collectionDetails() : null,
      });
      setBookingPayment({
        ...result,
        bookingType: 'table',
        bookingId: result.id,
      });
      setMessage(result.paymentAttemptId
        ? 'Deposit collection started. The table is held while the provider confirms payment.'
        : 'Reservation request sent. The restaurant will confirm it shortly.');
      setReservationTime('');
      setPartySize(2);
      setNotes('');
      setSelectedTableId('');
      setSelectedPackageId('');
      setPaymentForm(current => ({ ...current, accountNumber: '', cvv: '' }));
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not request this reservation.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleRoomBooking(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const room = availableRooms.find(item => item.roomId === selectedRoomId);
    if (!venueId || !room) return;
    if (room.depositRequiredAmount > 0 && !paymentForm.partnerCode) {
      setError('Choose a payment provider to secure the room deposit.');
      return;
    }

    setBookingRoom(true);
    setError(null);
    setMessage(null);
    try {
      const result = await api.post<Omit<BookingPaymentResult, 'bookingType' | 'bookingId'> & { id: string }>('/hotel-reservations', {
        idempotencyKey: crypto.randomUUID(),
        venueId,
        roomId: room.roomId,
        checkIn,
        checkOut,
        adults,
        children,
        ratePlanId: room.ratePlanId,
        collection: room.depositRequiredAmount > 0 ? collectionDetails() : null,
      });
      setBookingPayment({
        ...result,
        bookingType: 'hotel',
        bookingId: result.id,
      });
      setMessage(result.paymentAttemptId
        ? `Deposit collection started for room ${room.roomNumber}. The room is held while payment is confirmed.`
        : `Room ${room.roomNumber} reservation request submitted.`);
      setPaymentForm(current => ({ ...current, accountNumber: '', cvv: '' }));
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not reserve this room.');
    } finally {
      setBookingRoom(false);
    }
  }

  async function handleMenuOrder(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const lines = Object.entries(menuQuantities)
      .filter(([, quantity]) => quantity > 0)
      .map(([menuItemId, quantity]) => ({ menuItemId, quantity, notes: null }));
    if (!venueId || lines.length === 0) return;

    setOrdering(true);
    setError(null);
    setMessage(null);
    try {
      const result = await api.post<{ orderId: string }>('/orders', {
        venueId,
        fulfillmentType: 'Pickup',
        lines,
        deliveryAddress: null,
      });
      setMenuQuantities({});
      setMessage(`Pickup order ${result.orderId} has been placed.`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not place this menu order.');
    } finally {
      setOrdering(false);
    }
  }

  async function handleCancel(id: string) {
    setCancellingId(id);
    setError(null);
    setMessage(null);
    try {
      await api.post(`/reservations/${id}/cancel`);
      setMessage('Reservation cancelled.');
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not cancel this reservation.');
    } finally {
      setCancellingId(null);
    }
  }

  return (
    <div className="max-w-5xl mx-auto px-4 sm:px-6 py-6">
      <header className="flex flex-wrap items-center justify-between gap-3 mb-8">
        <div>
          <h1 className="text-2xl font-semibold">Plan your visit</h1>
          <p className="text-sm text-gray-600 mt-1">Check live table availability, request a reservation, or order from the current menu.</p>
        </div>
        <nav className="flex gap-4 text-sm">
          <Link to="/" className="text-brand-600">Back to menu</Link>
          <Link to="/orders" className="text-brand-600">My orders</Link>
        </nav>
      </header>

      {error && <p role="alert" className="mb-5">{error}</p>}
      {message && <p role="status" className="shop-message mb-5">{message}</p>}
      {bookingPayment?.paymentAttemptId && (
        <section role="status" className="mb-6 space-y-3 rounded-xl border border-blue-200 bg-blue-50 p-4 text-sm text-blue-900">
          <div className="flex flex-wrap justify-between gap-2">
            <p className="font-semibold">Deposit payment: {bookingPayment.status}</p>
            <p>{bookingPayment.currency} {bookingPayment.depositAmount.toFixed(2)}</p>
          </div>
          <p>{bookingPayment.status.toLowerCase() === 'pending'
            ? 'Your reservation is temporarily held while the provider confirms payment.'
            : bookingPayment.status.toLowerCase() === 'succeeded'
              ? 'Payment confirmed. Your booking is secured.'
              : 'Payment was not completed. Check the booking status or submit a new request.'}</p>
          {bookingPayment.clientSecret && <a href={bookingPayment.clientSecret} target="_blank" rel="noreferrer" className="inline-flex font-medium underline underline-offset-2">Continue to secure provider checkout</a>}
          {bookingPayment.redirectHtml && <iframe title="Secure payment verification" sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation" srcDoc={bookingPayment.redirectHtml} className="h-72 w-full rounded-md border bg-white" />}
        </section>
      )}

      <div className="grid gap-8 lg:grid-cols-[minmax(0,0.9fr)_minmax(0,1.1fr)]">
        <section>
          <h2 className="text-lg font-semibold mb-4">Request a reservation</h2>
          <form onSubmit={handleSubmit} className="border rounded-xl bg-white p-5 space-y-4">
            <label className="block text-sm font-medium">
              Venue
              <select
                required
                value={venueId}
                onChange={event => setVenueId(event.target.value)}
                className="mt-1 block w-full border px-3 py-2"
                disabled={loading || venues.length === 0}
              >
                {venues.length === 0 && <option value="">No venues available</option>}
                {venues.map(venue => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
              </select>
            </label>

            <label className="block text-sm font-medium">
              Date and time
              <input
                required
                type="datetime-local"
                min={localDateTimeValue(new Date())}
                value={reservationTime}
                onChange={event => setReservationTime(event.target.value)}
                className="mt-1 block w-full border px-3 py-2"
              />
            </label>

            <label className="block text-sm font-medium">
              Party size
              <input
                required
                type="number"
                min={1}
                max={20}
                value={partySize}
                onChange={event => setPartySize(Number(event.target.value))}
                className="mt-1 block w-full border px-3 py-2"
              />
            </label>

            <label className="block text-sm font-medium">
              Table <span className="font-normal text-gray-500">(optional)</span>
              <select
                value={selectedTableId}
                onChange={event => setSelectedTableId(event.target.value)}
                className="mt-1 block w-full border px-3 py-2"
                disabled={!reservationTime || loadingAvailability}
              >
                <option value="">
                  {loadingAvailability ? 'Checking availability…' : 'Let the venue assign a table'}
                </option>
                {availableTables.map(table => (
                  <option key={table.id} value={table.id}>
                    {table.label} · up to {table.seatCapacity} guests
                  </option>
                ))}
              </select>
              {availabilityError && <span role="alert" className="mt-1 block text-sm text-red-700">{availabilityError}</span>}
              {!availabilityError && reservationTime && !loadingAvailability && availableTables.length === 0 && (
                <span className="mt-1 block text-sm text-gray-500">No specific tables are available for this party and time. You can still request venue-assigned seating.</span>
              )}
            </label>

            {paymentSettings?.tableDepositEnabled && (
              <section className="rounded-lg border border-amber-200 bg-amber-50/60 p-4 space-y-3">
                <div>
                  <h3 className="font-semibold">Secure your table reservation</h3>
                  <p className="mt-1 text-sm text-gray-600">Select a service package and pay its required deposit. The venue confirms your reservation after successful payment.</p>
                </div>
                <label className="block text-sm font-medium">
                  Service package
                  <select required value={selectedPackageId} onChange={event => setSelectedPackageId(event.target.value)}
                    className="mt-1 block w-full border px-3 py-2">
                    <option value="">Choose a package</option>
                    {reservationPackages.map(item => (
                      <option key={item.id} value={item.id}>
                        {item.name} · {new Intl.NumberFormat(undefined, { style: 'currency', currency: item.currencyCode }).format(item.price)}
                        {item.pricingBasis === 'PerGuest' ? ' per guest' : ' per booking'}
                      </option>
                    ))}
                  </select>
                </label>
                {selectedPackage && (
                  <div className="text-sm text-gray-700">
                    <p>{selectedPackage.description || 'Package'}{selectedPackage.items.length > 0 ? ` · Includes ${selectedPackage.items.map(item => item.name).join(', ')}` : ''}</p>
                    <p className="mt-1 font-medium">
                      Deposit due now: {new Intl.NumberFormat(undefined, { style: 'currency', currency: selectedPackage.currencyCode }).format(Math.min(selectedPackageTotal, depositEstimate))}
                    </p>
                  </div>
                )}
                <p className="text-xs text-gray-600">
                  No-show fee: {paymentSettings.tableNoShowFeeCalculationType === 'Percentage'
                    ? `${paymentSettings.tableNoShowFeeValue}% of the deposit`
                    : `up to ${new Intl.NumberFormat(undefined, { style: 'currency', currency: selectedPackage?.currencyCode ?? 'USD' }).format(paymentSettings.tableNoShowFeeValue)}`}
                  . Payment hold: {paymentSettings.paymentHoldMinutes} minutes.
                </p>
                {renderCollectionFields()}
              </section>
            )}

            <label className="block text-sm font-medium">
              Notes <span className="font-normal text-gray-500">(optional)</span>
              <textarea
                maxLength={500}
                rows={3}
                value={notes}
                onChange={event => setNotes(event.target.value)}
                className="mt-1 block w-full border px-3 py-2"
                placeholder="Accessibility needs or other requests"
              />
            </label>

            <button
              type="submit"
              disabled={loading || loadingPaymentSettings || submitting ||
                !!bookingPayment?.paymentAttemptId && bookingPayment.status.toLowerCase() === 'pending' ||
                venues.length === 0 || !venueId || !paymentSettings ||
                paymentSettings?.tableDepositEnabled === true && (!selectedPackageId || loadingPaymentOptions || !!paymentOptionsError || !paymentForm.partnerCode)}
              className="bg-brand-600 text-white px-4 py-2 font-medium disabled:opacity-50"
            >
              {submitting ? 'Sending request…' : paymentSettings?.tableDepositEnabled ? 'Pay deposit & request reservation' : 'Request reservation'}
            </button>
            <p className="text-xs text-gray-500">Your booking is secured when the provider confirms payment; the venue may then confirm the reservation.</p>
          </form>
        </section>

        <section>
          <h2 className="text-lg font-semibold mb-4">Book a room</h2>
          <form onSubmit={handleRoomBooking} className="border rounded-xl bg-white p-5 space-y-4">
            <label className="block text-sm font-medium">
              Venue
              <select
                required
                value={venueId}
                onChange={event => setVenueId(event.target.value)}
                className="mt-1 block w-full border px-3 py-2"
                disabled={loading || venues.length === 0}
              >
                {venues.length === 0 && <option value="">No venues available</option>}
                {venues.map(venue => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
              </select>
            </label>
            <div className="grid grid-cols-2 gap-3">
              <label className="block text-sm font-medium">
                Check-in
                <input type="date" required min={localDateValue(new Date())} value={checkIn}
                  onChange={event => setCheckIn(event.target.value)} className="mt-1 block w-full border px-3 py-2" />
              </label>
              <label className="block text-sm font-medium">
                Check-out
                <input type="date" required min={checkIn} value={checkOut}
                  onChange={event => setCheckOut(event.target.value)} className="mt-1 block w-full border px-3 py-2" />
              </label>
            </div>
            <div className="grid grid-cols-2 gap-3">
              <label className="block text-sm font-medium">
                Adults
                <input type="number" min={1} max={20} value={adults}
                  onChange={event => setAdults(Number(event.target.value))} className="mt-1 block w-full border px-3 py-2" />
              </label>
              <label className="block text-sm font-medium">
                Children
                <input type="number" min={0} max={20} value={children}
                  onChange={event => setChildren(Number(event.target.value))} className="mt-1 block w-full border px-3 py-2" />
              </label>
            </div>
            <label className="block text-sm font-medium">
              Available room
              <select required value={selectedRoomId} onChange={event => setSelectedRoomId(event.target.value)}
                className="mt-1 block w-full border px-3 py-2" disabled={loadingRoomAvailability || availableRooms.length === 0}>
                <option value="">{loadingRoomAvailability ? 'Checking availability…' : 'Select an available room'}</option>
                {availableRooms.map(room => (
                  <option key={room.roomId} value={room.roomId}>
                    {room.roomTypeName} · Room {room.roomNumber} · {new Intl.NumberFormat(undefined, { style: 'currency', currency: room.currencyCode }).format(room.nightlyRate)}/night
                  </option>
                ))}
              </select>
              {roomAvailabilityError && <span role="alert" className="mt-1 block text-sm text-red-700">{roomAvailabilityError}</span>}
              {!roomAvailabilityError && !loadingRoomAvailability && venueId && availableRooms.length === 0 && (
                <span className="mt-1 block text-sm text-gray-500">No physical rooms are available for these dates and guest counts.</span>
              )}
            </label>
            {selectedRoomId && availableRooms.find(room => room.roomId === selectedRoomId)?.stayTotal != null && (
              <p className="text-sm text-gray-700">
                Stay total: {new Intl.NumberFormat(undefined, {
                  style: 'currency',
                  currency: availableRooms.find(room => room.roomId === selectedRoomId)!.currencyCode,
                }).format(availableRooms.find(room => room.roomId === selectedRoomId)!.stayTotal!)}
              </p>
            )}
            {selectedRoom && selectedRoom.depositRequiredAmount > 0 && (
              <div className="rounded-lg border border-amber-200 bg-amber-50/60 p-4 space-y-3">
                <div>
                  <h3 className="font-semibold">Secure your room reservation</h3>
                  <p className="mt-1 text-sm text-gray-600">
                    Deposit due now: {new Intl.NumberFormat(undefined, { style: 'currency', currency: selectedRoom.currencyCode }).format(selectedRoom.depositRequiredAmount)}
                    {selectedRoom.depositDueDate ? ` by ${new Date(selectedRoom.depositDueDate).toLocaleDateString()}` : ''}
                  </p>
                </div>
                {renderCollectionFields()}
              </div>
            )}
            <button type="submit" disabled={bookingRoom || loadingRoomAvailability || !selectedRoomId ||
              !!selectedRoom?.depositRequiredAmount && (loadingPaymentOptions || !!paymentOptionsError || !paymentForm.partnerCode) ||
              !!bookingPayment?.paymentAttemptId && bookingPayment.status.toLowerCase() === 'pending'}
              className="bg-brand-600 text-white px-4 py-2 font-medium disabled:opacity-50">
              {bookingRoom ? 'Requesting room…' : selectedRoom?.depositRequiredAmount ? 'Pay deposit & reserve room' : 'Request room reservation'}
            </button>
            <p className="text-xs text-gray-500">Room requests are recorded separately from table reservations and meal orders.</p>
          </form>
        </section>

        <section className="lg:col-span-2" aria-busy={loadingMenu}>
          <div className="flex flex-wrap items-end justify-between gap-3 mb-4">
            <div>
              <h2 className="text-lg font-semibold">Current menu</h2>
              <p className="text-sm text-gray-600 mt-1">Available meals and drinks are loaded from this venue’s live menu. Pickup orders are separate from reservations.</p>
            </div>
          </div>
          {menuError && <p role="alert" className="mb-3 text-sm text-red-700">{menuError}</p>}
          {loadingMenu ? (
            <p className="text-sm text-gray-500">Loading available menu items…</p>
          ) : menuItems.length === 0 ? (
            <p className="border rounded-xl bg-white p-5 text-sm text-gray-600">No meals or drinks are currently available at this venue.</p>
          ) : (
            <form onSubmit={handleMenuOrder} className="border rounded-xl bg-white divide-y">
              {menuItems.map(item => (
                <div key={item.id} className="flex flex-wrap items-center justify-between gap-4 p-4">
                  <div className="min-w-0 flex-1">
                    <h3 className="font-medium">{item.name}</h3>
                    {item.description && <p className="mt-1 text-sm text-gray-600">{item.description}</p>}
                    <p className="mt-1 text-sm text-gray-700">
                      {item.category ? `${item.category} · ` : ''}
                      {new Intl.NumberFormat(undefined, { style: 'currency', currency: item.currencyCode }).format(item.price)}
                    </p>
                  </div>
                  <label className="flex items-center gap-2 text-sm">
                    <span>Quantity</span>
                    <input
                      type="number"
                      min={0}
                      max={20}
                      value={menuQuantities[item.id] ?? 0}
                      onChange={event => setMenuQuantities(current => ({
                        ...current,
                        [item.id]: Math.max(0, Math.min(20, Number(event.target.value))),
                      }))}
                      className="w-20 border px-2 py-1"
                      aria-label={`Quantity of ${item.name}`}
                    />
                  </label>
                </div>
              ))}
              <div className="flex flex-wrap items-center justify-between gap-3 p-4">
                <p className="text-xs text-gray-500">Orders use the tenant’s configured collection gateway at checkout.</p>
                <button
                  type="submit"
                  disabled={ordering || !Object.values(menuQuantities).some(quantity => quantity > 0)}
                  className="bg-brand-600 text-white px-4 py-2 font-medium disabled:opacity-50"
                >
                  {ordering ? 'Placing order…' : 'Place pickup order'}
                </button>
              </div>
            </form>
          )}
        </section>

        <section aria-busy={loading}>
          <h2 className="text-lg font-semibold mb-4">My reservations</h2>
          {loading ? (
            <div className="space-y-3" aria-label="Loading reservations">
              <div className="h-24 rounded-xl bg-gray-100 animate-pulse" />
              <div className="h-24 rounded-xl bg-gray-100 animate-pulse" />
            </div>
          ) : reservations.length === 0 ? (
            <p className="border rounded-xl bg-white p-5 text-sm text-gray-600">
              No reservations yet. Choose a venue and send your first request.
            </p>
          ) : (
            <ul className="divide-y border-y">
              {reservations.map(reservation => {
                const canCancel = reservation.status === 'Requested' || reservation.status === 'Confirmed';
                return (
                  <li key={reservation.id} className="py-4">
                    <div className="flex flex-wrap items-start justify-between gap-3">
                      <div>
                        <h3 className="font-medium">{reservation.venueName}</h3>
                        <p className="text-sm text-gray-600 mt-1">
                          {new Date(reservation.reservationTime).toLocaleString()} · {reservation.partySize} {reservation.partySize === 1 ? 'guest' : 'guests'}
                        </p>
                        {reservation.diningTableLabel && <p className="text-sm text-gray-600 mt-1">Table {reservation.diningTableLabel}</p>}
                        {reservation.notes && <p className="text-sm text-gray-500 mt-1">{reservation.notes}</p>}
                      </div>
                      <div className="flex items-center gap-3">
                        <span className={`text-xs font-medium ${reservation.status === 'Confirmed' ? 'text-green-700' : 'text-gray-600'}`}>
                          {STATUS_LABEL[reservation.status] ?? reservation.status}
                        </span>
                        {canCancel && (
                          <button
                            type="button"
                            onClick={() => void handleCancel(reservation.id)}
                            disabled={cancellingId === reservation.id}
                            aria-label={`Cancel reservation at ${reservation.venueName}`}
                            className="text-sm text-red-700 underline underline-offset-2 disabled:opacity-50"
                          >
                            {cancellingId === reservation.id ? 'Cancelling…' : 'Cancel'}
                          </button>
                        )}
                      </div>
                    </div>
                  </li>
                );
              })}
            </ul>
          )}
        </section>

        <section className="lg:col-span-2" aria-busy={loading}>
          <h2 className="text-lg font-semibold mb-4">My room reservations</h2>
          {hotelReservationsError && (
            <p role="alert" className="mb-3 text-sm text-red-700">{hotelReservationsError}</p>
          )}
          {hotelReservations.length === 0 ? (
            <p className="border rounded-xl bg-white p-5 text-sm text-gray-600">No room reservations yet.</p>
          ) : (
            <ul className="divide-y border-y">
              {hotelReservations.map(reservation => (
                <li key={reservation.id} className="py-4 flex flex-wrap justify-between gap-3">
                  <div>
                    <h3 className="font-medium">{reservation.roomTypeName ?? 'Hotel room'}{reservation.roomNumber ? ` · Room ${reservation.roomNumber}` : ''}</h3>
                    <p className="mt-1 text-sm text-gray-600">
                      {reservation.checkIn} to {reservation.checkOut} · {reservation.adults} adults
                      {reservation.children > 0 ? `, ${reservation.children} children` : ''}
                    </p>
                  </div>
                  <div className="text-right text-sm">
                    <p className="font-medium">{reservation.status}</p>
                    <p className="mt-1 text-gray-600">
                      Deposit {new Intl.NumberFormat(undefined, { style: 'currency', currency: reservation.currencyCode }).format(reservation.depositRequiredAmount)}
                    </p>
                    <p className="text-gray-600">
                      Paid {new Intl.NumberFormat(undefined, { style: 'currency', currency: reservation.currencyCode }).format(reservation.depositCollectedAmount)}
                      {' · '}Balance {new Intl.NumberFormat(undefined, { style: 'currency', currency: reservation.currencyCode }).format(reservation.balance)}
                    </p>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </div>
  );
}
