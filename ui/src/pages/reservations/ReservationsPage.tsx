import { useEffect, useMemo, useState } from 'react';
import { Plus, Users, Eye, Edit2, Armchair } from 'lucide-react';
import {
  reservationsApi, diningTablesApi, menuItemsApi,
  venuesApi,
  type BookingPaymentSettingsDto, type BookingPaymentStartDto, type ReservationServicePackageDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { useAuth } from '../../hooks/useAuth';

const statusBadge: Record<string, string> = {
  PaymentPending: 'bg-amber-100 text-amber-800',
  Requested: 'bg-gray-100 text-gray-800', Confirmed: 'bg-blue-100 text-blue-800',
  Seated: 'bg-green-100 text-green-800', Completed: 'bg-gray-100 text-gray-700',
  Cancelled: 'bg-red-100 text-red-700', NoShow: 'bg-amber-100 text-amber-800',
};

function localDateTimeValue(value: string) {
  const date = new Date(value);
  date.setMinutes(date.getMinutes() - date.getTimezoneOffset());
  return date.toISOString().slice(0, 16);
}

export function ReservationsPage() {
  const { user } = useAuth();
  const canManageAvailabilitySettings = user?.role === 'Owner' || user?.role === 'Manager';
  const [venueId, setVenueId] = useState('');
  const { data: reservations, loading, error, refresh } = useApi(
    () => venueId ? reservationsApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );
  const { data: tables } = useApi(
    () => venueId ? diningTablesApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );
  const { data: menuItems } = useApi(
    () => venueId ? menuItemsApi.list({ venueId }) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const { data: venue } = useApi(
    () => venueId ? venuesApi.get(venueId) : Promise.resolve(null),
    [venueId],
    !!venueId,
  );
  const { data: packages, loading: packagesLoading, error: packagesError, refresh: refreshPackages } = useApi(
    () => venueId ? reservationsApi.listPackages(venueId) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const { data: paymentSettings, loading: paymentSettingsLoading, error: paymentSettingsError, refresh: refreshPaymentSettings } = useApi(
    () => reservationsApi.getPaymentSettings(),
  );
  const { data: paymentOptions, loading: paymentOptionsLoading, error: paymentOptionsError } = useApi(
    () => reservationsApi.paymentOptions(),
    [],
    paymentSettings?.tableDepositEnabled === true,
  );
  const { data: availabilitySettings, refresh: refreshAvailabilitySettings } = useApi(
    () => venueId ? reservationsApi.getAvailabilitySettings(venueId) : Promise.resolve(null),
    [venueId],
    !!venueId,
  );
  const [showCreate, setShowCreate] = useState(false);
  const [form, setForm] = useState({ customerName: '', customerPhone: '', partySize: '2', reservationTime: '', notes: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [warningMsg, setWarningMsg] = useState<string | null>(null);
  const [detailId, setDetailId] = useState<string | null>(null);
  const { data: detail, loading: detailLoading } = useApi(
    () => detailId ? reservationsApi.get(detailId) : Promise.resolve(null),
    [detailId]
  );
  const { data: paymentAttempts, loading: paymentAttemptsLoading, refresh: refreshPaymentAttempts } = useApi(
    () => detailId ? reservationsApi.paymentAttempts(detailId) : Promise.resolve([]),
    [detailId],
    !!detailId,
  );
  const [editRes, setEditRes] = useState<{ id: string; customerName: string; customerPhone: string; partySize: number; reservationTime: string; notes: string } | null>(null);
  const [editForm, setEditForm] = useState({ customerName: '', customerPhone: '', partySize: '', reservationTime: '', notes: '' });
  const [saving, setSaving] = useState(false);
  const [seatRes, setSeatRes] = useState<{ id: string; customerName: string } | null>(null);
  const [seatTableId, setSeatTableId] = useState('');
  const [availabilityForm, setAvailabilityForm] = useState({ date: new Date().toISOString().split('T')[0] || '', partySize: '2', windowStart: '11:00', windowEnd: '21:00', durationMinutes: '120' });
  const [availabilitySettingsForm, setAvailabilitySettingsForm] = useState({ reservationDurationMinutes: 120, availabilityIntervalMinutes: 30 });
  const [savingAvailabilitySettings, setSavingAvailabilitySettings] = useState(false);
  const [availabilitySlots, setAvailabilitySlots] = useState<{ slotTime: string; remainingCapacity: number; fitsRequestedParty: boolean }[]>([]);
  const [checkingAvailability, setCheckingAvailability] = useState(false);
  const [paymentSettingsForm, setPaymentSettingsForm] = useState<BookingPaymentSettingsDto>({
    tableDepositEnabled: false,
    tableDepositCalculationType: 'Percentage',
    tableDepositValue: 50,
    tableNoShowFeeCalculationType: 'Percentage',
    tableNoShowFeeValue: 0,
    paymentHoldMinutes: 15,
  });
  const [savingPaymentSettings, setSavingPaymentSettings] = useState(false);
  const [packageForm, setPackageForm] = useState({
    name: '', description: '', price: '0', pricingBasis: 'PerGuest' as 'PerGuest' | 'PerBooking',
    currencyCode: '', isActive: true,
  });
  const [packageItemForm, setPackageItemForm] = useState<Record<string, {
    included: boolean; quantity: string; quantityBasis: 'PerGuest' | 'PerBooking';
  }>>({});
  const [editingPackageId, setEditingPackageId] = useState<string | null>(null);
  const [packageFormSelection, setPackageFormSelection] = useState('');
  const [showPackageForm, setShowPackageForm] = useState(false);
  const [savingPackage, setSavingPackage] = useState(false);
  const [collectionForm, setCollectionForm] = useState({
    channel: 'mobile_money' as 'mobile_money' | 'card',
    partnerCode: '', accountNumber: '', accountName: '', email: '',
    expiryDateMonth: '', expiryDateYear: '', cvv: '',
  });
  const [collectionResult, setCollectionResult] = useState<BookingPaymentStartDto | null>(null);
  const selectedPackage = (packages ?? []).find(item => item.id === packageFormSelection);
  const selectedPackageTotal = selectedPackage
    ? selectedPackage.price * (selectedPackage.pricingBasis === 'PerGuest' ? (Number(form.partySize) || 1) : 1)
    : 0;
  const estimatedDeposit = paymentSettingsForm.tableDepositCalculationType === 'Percentage'
    ? selectedPackageTotal * paymentSettingsForm.tableDepositValue / 100
    : paymentSettingsForm.tableDepositValue;
  const matchingPartners = useMemo(() => paymentOptions?.partners.filter(partner => {
    const type = partner.accountType.toLowerCase();
    return collectionForm.channel === 'card' ? type.includes('card') : type.includes('momo') || type.includes('mobile');
  }) ?? [], [collectionForm.channel, paymentOptions?.partners]);

  useEffect(() => {
    if (paymentSettings) setPaymentSettingsForm(paymentSettings);
  }, [paymentSettings]);

  useEffect(() => {
    if (venue?.currencyCode && !packageForm.currencyCode)
      setPackageForm(current => ({ ...current, currencyCode: venue.currencyCode ?? '' }));
  }, [venue?.currencyCode, packageForm.currencyCode]);

  useEffect(() => {
    if (!venueId || !packages) return;
    setPackageItemForm(current => {
      const next = { ...current };
      for (const item of menuItems ?? []) {
        next[item.id] ??= { included: false, quantity: '1', quantityBasis: 'PerGuest' };
      }
      return next;
    });
  }, [venueId, packages, menuItems]);

  useEffect(() => {
    if (matchingPartners.some(partner => partner.code === collectionForm.partnerCode)) return;
    setCollectionForm(current => ({ ...current, partnerCode: matchingPartners[0]?.code ?? '' }));
  }, [collectionForm.partnerCode, matchingPartners]);

  useEffect(() => {
    const attemptId = collectionResult?.paymentAttemptId;
    if (!attemptId || collectionResult.status.toLowerCase() !== 'pending') return;
    const timer = window.setInterval(() => {
      void reservationsApi.refreshPaymentAttempt(attemptId).then(result => {
        setCollectionResult(current => current ? { ...current, status: result.status } : current);
        if (result.status.toLowerCase() !== 'pending') {
          void refresh();
          void refreshPaymentAttempts();
          setSuccessMsg(result.status.toLowerCase() === 'succeeded'
            ? 'Deposit received and reservation confirmed.'
            : `Booking payment status: ${result.status}.`);
          setTimeout(() => setSuccessMsg(null), 5000);
        }
      }).catch(err => setFormError(err instanceof Error ? err.message : 'Could not refresh the booking payment.'));
    }, 5000);
    return () => window.clearInterval(timer);
  }, [collectionResult?.paymentAttemptId, collectionResult?.status, refresh, refreshPaymentAttempts]);

  useEffect(() => {
    if (availabilitySettings) {
      setAvailabilitySettingsForm(availabilitySettings);
      setAvailabilityForm(current => ({
        ...current,
        durationMinutes: String(availabilitySettings.reservationDurationMinutes),
      }));
    }
  }, [availabilitySettings]);

  const saveAvailabilitySettings = async () => {
    if (!venueId) return;
    setSavingAvailabilitySettings(true);
    setFormError(null);
    try {
      await reservationsApi.updateAvailabilitySettings(venueId, availabilitySettingsForm);
      await refreshAvailabilitySettings();
      setSuccessMsg('Availability settings saved.');
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save availability settings.');
    } finally {
      setSavingAvailabilitySettings(false);
    }
  };

  const savePaymentSettings = async () => {
    setSavingPaymentSettings(true);
    setFormError(null);
    try {
      await reservationsApi.updatePaymentSettings(paymentSettingsForm);
      await refreshPaymentSettings();
      setSuccessMsg('Booking payment settings saved.');
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save booking payment settings.');
    } finally {
      setSavingPaymentSettings(false);
    }
  };

  const resetPackageForm = () => {
    setEditingPackageId(null);
    setShowPackageForm(false);
    setPackageForm({
      name: '', description: '', price: '0', pricingBasis: 'PerGuest',
      currencyCode: venue?.currencyCode ?? '', isActive: true,
    });
    setPackageItemForm(Object.fromEntries((menuItems ?? []).map(item => [
      item.id, { included: false, quantity: '1', quantityBasis: 'PerGuest' as const },
    ])));
  };

  const editPackage = (item: ReservationServicePackageDto) => {
    setEditingPackageId(item.id);
    setShowPackageForm(true);
    setPackageForm({
      name: item.name, description: item.description ?? '', price: String(item.price),
      pricingBasis: item.pricingBasis, currencyCode: item.currencyCode, isActive: item.isActive,
    });
    setPackageItemForm(Object.fromEntries((menuItems ?? []).map(menuItem => {
      const includedItem = item.items.find(packageItem => packageItem.menuItemId === menuItem.id);
      return [menuItem.id, {
        included: !!includedItem,
        quantity: String(includedItem?.quantity ?? 1),
        quantityBasis: includedItem?.quantityBasis ?? 'PerGuest',
      }];
    })));
  };

  const savePackage = async () => {
    if (!venueId || !packageForm.name.trim()) return;
    setSavingPackage(true);
    setFormError(null);
    try {
      await reservationsApi.savePackage(venueId, {
        id: editingPackageId ?? undefined,
        venueId,
        name: packageForm.name.trim(),
        description: packageForm.description.trim() || null,
        price: Number(packageForm.price),
        pricingBasis: packageForm.pricingBasis,
        currencyCode: packageForm.currencyCode,
        isActive: packageForm.isActive,
        items: Object.entries(packageItemForm)
          .filter(([, value]) => value.included)
          .map(([menuItemId, value]) => ({
            menuItemId,
            quantity: parseInt(value.quantity, 10),
            quantityBasis: value.quantityBasis,
          })),
      });
      await refreshPackages();
      resetPackageForm();
      setSuccessMsg('Reservation package saved.');
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save reservation package.');
    } finally {
      setSavingPackage(false);
    }
  };

  const handleCreate = async () => {
    if (!venueId || !form.customerName.trim() || !form.reservationTime) return;
    if (paymentSettingsForm.tableDepositEnabled) {
      const hostedCard = collectionForm.channel === 'card'
        && paymentOptions?.supportsHostedCardCheckout === true
        && collectionForm.partnerCode === '__hosted__';
      const validPartner = matchingPartners.some(partner => partner.code === collectionForm.partnerCode);
      if (!packageFormSelection || (!validPartner && !hostedCard)) {
        setFormError('Choose a reservation package and payment provider before collecting the deposit.');
        return;
      }
      if (collectionForm.channel === 'mobile_money' && !collectionForm.accountNumber.trim()) {
        setFormError('Enter the customer’s mobile number to request the deposit.');
        return;
      }
      if (collectionForm.channel === 'card' && (hostedCard
        ? !collectionForm.email.trim()
        : !collectionForm.accountNumber.trim() || !collectionForm.expiryDateMonth || !collectionForm.expiryDateYear || !collectionForm.cvv)) {
        setFormError(hostedCard ? 'Enter an email for secure card checkout.' : 'Enter the card number, expiry date, and security code.');
        return;
      }
    }
    setCreating(true);
    setFormError(null);
    setCollectionResult(null);
    try {
      const collection = paymentSettingsForm.tableDepositEnabled
        ? {
          channel: collectionForm.channel,
          partnerCode: collectionForm.partnerCode === '__hosted__' ? undefined : collectionForm.partnerCode || undefined,
          accountNumber: collectionForm.partnerCode === '__hosted__' ? undefined : collectionForm.accountNumber || undefined,
          accountName: collectionForm.accountName || undefined,
          email: collectionForm.email || undefined,
          expiryDateMonth: Number(collectionForm.expiryDateMonth) || 0,
          expiryDateYear: Number(collectionForm.expiryDateYear) || 0,
          cvv: collectionForm.cvv || undefined,
          narration: `Reservation deposit for ${form.customerName.trim()}`,
        }
        : undefined;
      const result = await reservationsApi.create({
        venueId, customerName: form.customerName, customerPhone: form.customerPhone || undefined,
        partySize: parseInt(form.partySize) || 2, reservationTime: new Date(form.reservationTime).toISOString(), notes: form.notes || undefined,
        servicePackageId: packageFormSelection || undefined,
        collection,
      });
      setCollectionForm(current => ({ ...current, accountNumber: '', cvv: '' }));
      setForm({ customerName: '', customerPhone: '', partySize: '2', reservationTime: '', notes: '' });
      if (result.paymentAttemptId) {
        setCollectionResult(result);
        if (result.status.toLowerCase() !== 'pending') {
          await refresh();
          setSuccessMsg(result.status.toLowerCase() === 'succeeded'
            ? 'Deposit received and reservation confirmed.'
            : `Booking payment status: ${result.status}.`);
          setTimeout(() => setSuccessMsg(null), 5000);
        }
      } else {
        setShowCreate(false);
        setSuccessMsg('Reservation created.');
        setTimeout(() => setSuccessMsg(null), 3000);
        refresh();
      }
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create reservation');
    } finally {
      setCreating(false);
    }
  };

  const handleAction = async (id: string, action: 'confirm' | 'complete' | 'noShow' | 'cancel') => {
    setFormError(null);
    try {
      if (action === 'confirm') await reservationsApi.confirm(id);
      else if (action === 'complete') await reservationsApi.complete(id);
      else if (action === 'noShow') {
        const result = await reservationsApi.noShow(id);
        if (result.refundWarning)
          setWarningMsg(`Reservation marked no-show. Refund requires manual follow-up: ${result.refundWarning}`);
        else
          setSuccessMsg('Reservation marked no-show.');
        setTimeout(() => { setSuccessMsg(null); setWarningMsg(null); }, 7000);
      }
      else if (action === 'cancel') await reservationsApi.cancel(id);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : `Failed to ${action.replace(/([A-Z])/g, ' $1').toLowerCase()} reservation.`);
    }
  };

  const handleUpdate = async () => {
    if (!editRes) return;
    setSaving(true);
    setFormError(null);
    try {
      await reservationsApi.update(editRes.id, {
        customerName: editForm.customerName || undefined,
        customerPhone: editForm.customerPhone || undefined,
        partySize: parseInt(editForm.partySize) || undefined,
        reservationTime: editForm.reservationTime ? new Date(editForm.reservationTime).toISOString() : undefined,
        notes: editForm.notes || undefined,
      });
      setEditRes(null);
      setSuccessMsg('Reservation updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update');
    } finally {
      setSaving(false);
    }
  };

  const handleSeat = async () => {
    if (!seatRes || !seatTableId) return;
    setSaving(true);
    setFormError(null);
    try {
      await reservationsApi.seat(seatRes.id, seatTableId);
      setSeatRes(null);
      setSeatTableId('');
      setSuccessMsg('Reservation seated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to seat reservation');
    } finally {
      setSaving(false);
    }
  };

  const handleCheckAvailability = async () => {
    if (!venueId || !availabilityForm.date) return;
    setCheckingAvailability(true);
    setFormError(null);
    try {
      const slots = await reservationsApi.availability({
        venueId,
        date: availabilityForm.date,
        partySize: parseInt(availabilityForm.partySize) || 2,
        windowStart: availabilityForm.windowStart || undefined,
        windowEnd: availabilityForm.windowEnd || undefined,
        durationMinutes: availabilityForm.durationMinutes ? parseInt(availabilityForm.durationMinutes) : undefined,
      });
      setAvailabilitySlots(slots);
      setSuccessMsg(`Availability checked: ${slots.filter(s => s.fitsRequestedParty).length} fitting slot(s) found.`);
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to check availability');
    } finally {
      setCheckingAvailability(false);
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {warningMsg && <div role="status" className="bg-amber-50 text-amber-900 text-sm p-3 rounded-lg">{warningMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading reservations..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      {!venueId && <p className="rounded-lg bg-blue-50 p-3 text-sm text-blue-800">Select a venue above to view its reservation packages and deposit settings.</p>}
      {venueId && (
        <div className="space-y-4">
        {canManageAvailabilitySettings && <section className="card p-4 space-y-4" aria-labelledby="booking-payment-heading">
          <div>
            <h2 id="booking-payment-heading" className="font-semibold text-gray-900">Reservation deposits</h2>
            <p className="mt-1 text-sm text-gray-500">Require a deposit to secure a table reservation. Payment uses this tenant's configured collection provider.</p>
          </div>
          {paymentSettingsLoading ? <p className="text-sm text-gray-500">Loading payment settings...</p>
            : paymentSettingsError ? <ErrorBanner error={paymentSettingsError} onRetry={refreshPaymentSettings} />
            : <>
              <label className="flex items-center gap-2 text-sm text-gray-700">
                <input type="checkbox" checked={paymentSettingsForm.tableDepositEnabled}
                  onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, tableDepositEnabled: event.target.checked })} />
                Require a deposit for table reservations
              </label>
              <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
                <label className="text-xs text-gray-600">Deposit calculation
                  <select value={paymentSettingsForm.tableDepositCalculationType}
                    onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, tableDepositCalculationType: event.target.value as 'Fixed' | 'Percentage' })}
                    className="input-field mt-1">
                    <option value="Percentage">Percentage of package total</option><option value="Fixed">Fixed amount</option>
                  </select>
                </label>
                <label className="text-xs text-gray-600">Deposit value
                  <input type="number" min="0.01" step="0.01" value={paymentSettingsForm.tableDepositValue}
                    onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, tableDepositValue: Number(event.target.value) })}
                    className="input-field mt-1" />
                </label>
                <label className="text-xs text-gray-600">No-show fee calculation
                  <select value={paymentSettingsForm.tableNoShowFeeCalculationType}
                    onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, tableNoShowFeeCalculationType: event.target.value as 'Fixed' | 'Percentage' })}
                    className="input-field mt-1">
                    <option value="Percentage">Percentage of deposit</option><option value="Fixed">Fixed amount</option>
                  </select>
                </label>
                <label className="text-xs text-gray-600">No-show fee value
                  <input type="number" min="0" step="0.01" value={paymentSettingsForm.tableNoShowFeeValue}
                    onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, tableNoShowFeeValue: Number(event.target.value) })}
                    className="input-field mt-1" />
                </label>
                <label className="text-xs text-gray-600">Payment hold (minutes)
                  <input type="number" min="1" max="1440" value={paymentSettingsForm.paymentHoldMinutes}
                    onChange={event => setPaymentSettingsForm({ ...paymentSettingsForm, paymentHoldMinutes: Number(event.target.value) })}
                    className="input-field mt-1" />
                </label>
              </div>
              <div className="flex justify-end">
                <button type="button" onClick={() => void savePaymentSettings()} disabled={savingPaymentSettings} className="btn-secondary">
                  {savingPaymentSettings ? 'Saving...' : 'Save deposit settings'}
                </button>
              </div>
            </>}
        </section>}
        <section className="card p-4 space-y-4" aria-labelledby="reservation-packages-heading">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div>
              <h2 id="reservation-packages-heading" className="font-semibold text-gray-900">Reservation service packages</h2>
              <p className="mt-1 text-sm text-gray-500">Set your own package price and choose which menu items it includes.</p>
            </div>
            {canManageAvailabilitySettings && (
              <button type="button" onClick={() => { resetPackageForm(); setShowPackageForm(true); }} className="btn-secondary">
                <Plus size={14} className="mr-1 inline" /> Add package
              </button>
            )}
          </div>
          {packagesLoading ? <p className="text-sm text-gray-500">Loading reservation packages...</p>
            : packagesError ? <ErrorBanner error={packagesError} onRetry={refreshPackages} />
            : (packages ?? []).length === 0 ? <p className="text-sm text-gray-500">No packages yet. Deposits require at least one active package.</p>
            : <div className="divide-y divide-gray-100">
              {(packages ?? []).map(item => (
                <div key={item.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                  <div>
                    <p className="font-medium text-sm text-gray-900">{item.name} {!item.isActive && <span className="text-xs text-gray-500">(inactive)</span>}</p>
                    <p className="text-xs text-gray-500">{item.currencyCode} {item.price.toFixed(2)} {item.pricingBasis === 'PerGuest' ? 'per guest' : 'per booking'} · {item.items.length} included item(s)</p>
                  </div>
                  {canManageAvailabilitySettings && <button type="button" onClick={() => editPackage(item)} className="btn-ghost text-sm">Edit</button>}
                </div>
              ))}
            </div>}
          {canManageAvailabilitySettings && showPackageForm && (
            <div className="border-t border-gray-200 pt-4 space-y-3">
              <h3 className="font-medium text-gray-900">{editingPackageId ? 'Edit package' : 'New package'}</h3>
              <div className="grid gap-3 sm:grid-cols-2">
                <label className="text-xs text-gray-600">Package name
                  <input value={packageForm.name} onChange={event => setPackageForm({ ...packageForm, name: event.target.value })} className="input-field mt-1" />
                </label>
                <label className="text-xs text-gray-600">Price
                  <input type="number" min="0" step="0.01" value={packageForm.price} onChange={event => setPackageForm({ ...packageForm, price: event.target.value })} className="input-field mt-1" />
                </label>
                <label className="text-xs text-gray-600">Price basis
                  <select value={packageForm.pricingBasis} onChange={event => setPackageForm({ ...packageForm, pricingBasis: event.target.value as 'PerGuest' | 'PerBooking' })} className="input-field mt-1">
                    <option value="PerGuest">Per guest</option><option value="PerBooking">Per booking</option>
                  </select>
                </label>
                <label className="text-xs text-gray-600">Currency
                  <input value={packageForm.currencyCode} maxLength={3}
                    onChange={event => setPackageForm({ ...packageForm, currencyCode: event.target.value.toUpperCase() })}
                    className="input-field mt-1" placeholder="e.g. GHS" />
                </label>
              </div>
              <label className="block text-xs text-gray-600">Description
                <textarea value={packageForm.description} onChange={event => setPackageForm({ ...packageForm, description: event.target.value })} className="input-field mt-1" rows={2} />
              </label>
              <label className="flex items-center gap-2 text-sm text-gray-700">
                <input type="checkbox" checked={packageForm.isActive} onChange={event => setPackageForm({ ...packageForm, isActive: event.target.checked })} />
                Available for new reservations
              </label>
              <div className="space-y-2">
                <p className="text-xs font-medium text-gray-700">Included menu items</p>
                {(menuItems ?? []).length === 0 ? <p className="text-sm text-gray-500">No menu items are available for this venue.</p>
                  : (menuItems ?? []).map(item => {
                    const itemForm = packageItemForm[item.id] ?? { included: false, quantity: '1', quantityBasis: 'PerGuest' as const };
                    return <div key={item.id} className="flex flex-wrap items-center gap-3 rounded-md border border-gray-200 p-2">
                      <label className="flex min-w-48 flex-1 items-center gap-2 text-sm">
                        <input type="checkbox" checked={itemForm.included} onChange={event => setPackageItemForm({
                          ...packageItemForm, [item.id]: { ...itemForm, included: event.target.checked },
                        })} />
                        {item.name}
                      </label>
                      {itemForm.included && <>
                        <label className="text-xs text-gray-600">Quantity
                          <input type="number" min="1" step="1" value={itemForm.quantity}
                            onChange={event => setPackageItemForm({ ...packageItemForm, [item.id]: { ...itemForm, quantity: event.target.value } })}
                            className="input-field mt-1 w-24" />
                        </label>
                        <label className="text-xs text-gray-600">Quantity basis
                          <select value={itemForm.quantityBasis}
                            onChange={event => setPackageItemForm({ ...packageItemForm, [item.id]: { ...itemForm, quantityBasis: event.target.value as 'PerGuest' | 'PerBooking' } })}
                            className="input-field mt-1">
                            <option value="PerGuest">Per guest</option><option value="PerBooking">Per booking</option>
                          </select>
                        </label>
                      </>}
                    </div>;
                  })}
              </div>
              <div className="flex justify-end gap-2">
                <button type="button" onClick={resetPackageForm} className="btn-secondary">Cancel</button>
                <button type="button" onClick={() => void savePackage()} disabled={savingPackage || !packageForm.name.trim() || !packageForm.currencyCode} className="btn-primary">
                  {savingPackage ? 'Saving...' : 'Save package'}
                </button>
              </div>
            </div>
          )}
        </section>
        {canManageAvailabilitySettings && <section className="card p-4 space-y-3" aria-labelledby="availability-settings-heading">
          <div>
            <h2 id="availability-settings-heading" className="font-semibold text-gray-900">Availability defaults</h2>
            <p className="mt-1 text-sm text-gray-500">Set the usual table-turn duration and how often reservation slots are offered for this venue.</p>
          </div>
          <div className="flex flex-wrap items-end gap-3">
            <label className="w-44 text-xs text-gray-600">Reservation duration (minutes)
              <input type="number" min="15" max="1440" step="15"
                value={availabilitySettingsForm.reservationDurationMinutes}
                onChange={event => setAvailabilitySettingsForm({
                  ...availabilitySettingsForm, reservationDurationMinutes: Number(event.target.value),
                })}
                className="input-field mt-1" />
            </label>
            <label className="w-44 text-xs text-gray-600">Availability interval (minutes)
              <input type="number" min="5" max="240" step="5"
                value={availabilitySettingsForm.availabilityIntervalMinutes}
                onChange={event => setAvailabilitySettingsForm({
                  ...availabilitySettingsForm, availabilityIntervalMinutes: Number(event.target.value),
                })}
                className="input-field mt-1" />
            </label>
            <button type="button" onClick={() => void saveAvailabilitySettings()}
              disabled={savingAvailabilitySettings} className="btn-secondary">
              {savingAvailabilitySettings ? 'Saving...' : 'Save defaults'}
            </button>
          </div>
        </section>}
        <div className="card p-4 space-y-3">
          <div className="flex flex-wrap items-end gap-3">
            <div className="min-w-[180px]"><label className="block text-xs text-gray-500 mb-1">Availability date</label><input type="date" value={availabilityForm.date} onChange={e => setAvailabilityForm({ ...availabilityForm, date: e.target.value })} className="input-field" /></div>
            <div className="w-24"><label className="block text-xs text-gray-500 mb-1">Party</label><input type="number" min="1" value={availabilityForm.partySize} onChange={e => setAvailabilityForm({ ...availabilityForm, partySize: e.target.value })} className="input-field" /></div>
            <div className="w-32"><label className="block text-xs text-gray-500 mb-1">Window start</label><input type="time" value={availabilityForm.windowStart} onChange={e => setAvailabilityForm({ ...availabilityForm, windowStart: e.target.value })} className="input-field" /></div>
            <div className="w-32"><label className="block text-xs text-gray-500 mb-1">Window end</label><input type="time" value={availabilityForm.windowEnd} onChange={e => setAvailabilityForm({ ...availabilityForm, windowEnd: e.target.value })} className="input-field" /></div>
            <div className="w-28"><label className="block text-xs text-gray-500 mb-1">Duration (min)</label><input type="number" min="15" step="15" value={availabilityForm.durationMinutes} onChange={e => setAvailabilityForm({ ...availabilityForm, durationMinutes: e.target.value })} className="input-field" /></div>
            <button onClick={handleCheckAvailability} disabled={checkingAvailability || !availabilityForm.date} className="btn-secondary">{checkingAvailability ? 'Checking...' : 'Check Availability'}</button>
          </div>
          {availabilitySlots.length > 0 && (
            <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-4 gap-2 text-xs max-h-48 overflow-auto">
              {availabilitySlots.map((slot, idx) => (
                <div key={`${slot.slotTime}-${idx}`} className={`rounded-sm border p-2 ${slot.fitsRequestedParty ? 'border-green-200 bg-green-50' : 'border-gray-200 bg-gray-50'}`}>
                  <div className="font-medium">{new Date(slot.slotTime).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', timeZone: 'UTC' })}</div>
                  <div className="text-gray-600">Capacity left: {slot.remainingCapacity}</div>
                  <div className={slot.fitsRequestedParty ? 'text-green-700' : 'text-gray-500'}>{slot.fitsRequestedParty ? 'Fits party' : 'Too small'}</div>
                </div>
              ))}
            </div>
          )}
        </div>
        </div>
      )}

      <div className="flex justify-between items-center">
        <h3 className="text-lg font-semibold">Reservations</h3>
        {venueId && <button onClick={() => { setShowCreate(true); setCollectionResult(null); setFormError(null); setPackageFormSelection(''); }} className="btn-primary"><Plus size={16} className="mr-2" /> New Reservation</button>}
      </div>

      {(reservations ?? []).length === 0 ? (
        <EmptyState title="No reservations" description="Reservations will appear here when customers book" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Customer</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Party</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Time</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Phone</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {(reservations ?? []).map(r => (
                <tr key={r.id} className="hover:bg-gray-50">
                  <td className="px-6 py-4 font-medium">{r.customerName}</td>
                  <td className="px-6 py-4 text-sm"><Users size={14} className="inline mr-1" />{r.partySize}</td>
                  <td className="px-6 py-4 text-sm">{new Date(r.reservationTime).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[r.status] ?? 'bg-gray-100 text-gray-700'}`}>{r.status}</span></td>
                  <td className="px-6 py-4 text-sm text-gray-500">{r.customerPhone || '—'}</td>
                  <td className="px-6 py-4 flex gap-1">
                    <button onClick={() => setDetailId(r.id)} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Eye size={10} /></button>
                    {!['Completed', 'Cancelled', 'NoShow'].includes(r.status) && (
                      <button onClick={() => { setEditRes({ id: r.id, customerName: r.customerName, customerPhone: r.customerPhone ?? '', partySize: r.partySize, reservationTime: r.reservationTime, notes: r.notes ?? '' }); setEditForm({ customerName: r.customerName, customerPhone: r.customerPhone ?? '', partySize: String(r.partySize), reservationTime: localDateTimeValue(r.reservationTime), notes: r.notes ?? '' }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Edit2 size={10} /> Edit</button>
                    )}
                    {r.status === 'Requested' && <button onClick={() => handleAction(r.id, 'confirm')} className="btn-primary text-xs py-1.5">Confirm</button>}
                    {r.status === 'Confirmed' && <button onClick={() => { setFormError(null); setSeatRes({ id: r.id, customerName: r.customerName }); setSeatTableId(''); }} className="btn-primary text-xs py-1.5 flex items-center gap-1"><Armchair size={12} /> Seat</button>}
                    {r.status === 'Seated' && <button onClick={() => handleAction(r.id, 'complete')} className="btn-primary text-xs py-1.5">Complete</button>}
                    {r.status === 'Confirmed' && <button onClick={() => handleAction(r.id, 'noShow')} className="btn-ghost text-xs py-1.5 text-amber-600">No-Show</button>}
                    {!['Completed', 'Cancelled', 'NoShow'].includes(r.status) && <button onClick={() => handleAction(r.id, 'cancel')} className="btn-ghost text-xs py-1.5 text-red-600">Cancel</button>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      </>}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Reservation">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name *</label><input value={form.customerName} onChange={e => setForm({ ...form, customerName: e.target.value })} className="input-field" placeholder="John Smith" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone</label><input value={form.customerPhone} onChange={e => setForm({ ...form, customerPhone: e.target.value })} className="input-field" placeholder="+1 (555) 123-4567" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min="1" max="20" value={form.partySize} onChange={e => setForm({ ...form, partySize: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Date & Time *</label><input type="datetime-local" value={form.reservationTime} onChange={e => setForm({ ...form, reservationTime: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><textarea value={form.notes} onChange={e => setForm({ ...form, notes: e.target.value })} className="input-field" rows={2} placeholder="Allergies, special occasions, seating preferences..." /></div>
            {paymentSettingsForm.tableDepositEnabled && (
              <section className="rounded-lg border border-amber-200 bg-amber-50/60 p-4 space-y-3">
                <div>
                  <h3 className="font-medium text-gray-900">Secure reservation with a deposit</h3>
                  <p className="mt-1 text-sm text-gray-600">Choose a package and collect its required deposit through your configured payment provider.</p>
                </div>
                {paymentSettingsLoading ? <p className="text-sm text-gray-500">Checking deposit settings...</p>
                  : <>
                    <label className="block text-sm text-gray-700">Service package *
                      <select value={packageFormSelection} onChange={event => setPackageFormSelection(event.target.value)} className="input-field mt-1">
                        <option value="">Choose a package</option>
                        {(packages ?? []).filter(item => item.isActive).map(item => (
                          <option key={item.id} value={item.id}>{item.name} — {item.currencyCode} {item.price.toFixed(2)} {item.pricingBasis === 'PerGuest' ? 'per guest' : 'per booking'}</option>
                        ))}
                      </select>
                    </label>
                    {selectedPackage && (
                      <div className="text-sm text-gray-700">
                        <p>{selectedPackage.description || 'Package includes'}{selectedPackage.items.length ? `: ${selectedPackage.items.map(item => item.name).join(', ')}` : '.'}</p>
                        <p className="mt-1 font-medium">
                          Estimated deposit: {selectedPackage.currencyCode} {Math.min(selectedPackageTotal, Math.max(0, estimatedDeposit)).toFixed(2)}
                        </p>
                      </div>
                    )}
                    {paymentOptionsError && <ErrorBanner error={paymentOptionsError} />}
                    {paymentOptionsLoading && <p className="text-sm text-gray-500">Loading collection providers...</p>}
                    {!paymentOptionsLoading && !paymentOptionsError && (
                      <>
                        <div className="grid gap-3 sm:grid-cols-2">
                          <label className="text-sm text-gray-700">Payment method
                            <select value={collectionForm.channel} onChange={event => setCollectionForm({
                              ...collectionForm, channel: event.target.value as 'mobile_money' | 'card', partnerCode: '', accountNumber: '',
                            })} className="input-field mt-1">
                              <option value="mobile_money">Mobile money</option><option value="card">Card</option>
                            </select>
                          </label>
                          <label className="text-sm text-gray-700">Payment provider *
                            <select value={collectionForm.partnerCode} onChange={event => setCollectionForm({ ...collectionForm, partnerCode: event.target.value })} className="input-field mt-1">
                              <option value="">Choose provider</option>
                              {matchingPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
                              {collectionForm.channel === 'card' && paymentOptions?.supportsHostedCardCheckout
                                && <option value="__hosted__">Secure hosted card checkout</option>}
                            </select>
                          </label>
                        </div>
                        {collectionForm.channel === 'mobile_money' ? (
                          <div className="grid gap-3 sm:grid-cols-2">
                            <label className="text-sm text-gray-700">Payer mobile number *
                              <input autoComplete="tel" value={collectionForm.accountNumber} onChange={event => setCollectionForm({ ...collectionForm, accountNumber: event.target.value })} className="input-field mt-1" placeholder="024 000 0000" />
                            </label>
                            <label className="text-sm text-gray-700">Account holder name
                              <input autoComplete="name" value={collectionForm.accountName} onChange={event => setCollectionForm({ ...collectionForm, accountName: event.target.value })} className="input-field mt-1" />
                            </label>
                          </div>
                        ) : collectionForm.partnerCode === '__hosted__' ? (
                          <label className="text-sm text-gray-700">Email for secure checkout *
                            <input type="email" autoComplete="email" value={collectionForm.email} onChange={event => setCollectionForm({ ...collectionForm, email: event.target.value })} className="input-field mt-1" />
                          </label>
                        ) : (
                          <div className="grid gap-3 sm:grid-cols-2">
                            <label className="text-sm text-gray-700">Cardholder name
                              <input autoComplete="cc-name" value={collectionForm.accountName} onChange={event => setCollectionForm({ ...collectionForm, accountName: event.target.value })} className="input-field mt-1" />
                            </label>
                            <label className="text-sm text-gray-700">Email
                              <input type="email" autoComplete="email" value={collectionForm.email} onChange={event => setCollectionForm({ ...collectionForm, email: event.target.value })} className="input-field mt-1" />
                            </label>
                            <label className="text-sm text-gray-700">Card number
                              <input inputMode="numeric" autoComplete="cc-number" value={collectionForm.accountNumber} onChange={event => setCollectionForm({ ...collectionForm, accountNumber: event.target.value })} className="input-field mt-1" />
                            </label>
                            <div className="grid grid-cols-3 gap-2">
                              <label className="text-sm text-gray-700">Month
                                <input inputMode="numeric" autoComplete="cc-exp-month" value={collectionForm.expiryDateMonth} onChange={event => setCollectionForm({ ...collectionForm, expiryDateMonth: event.target.value })} className="input-field mt-1" placeholder="MM" />
                              </label>
                              <label className="text-sm text-gray-700">Year
                                <input inputMode="numeric" autoComplete="cc-exp-year" value={collectionForm.expiryDateYear} onChange={event => setCollectionForm({ ...collectionForm, expiryDateYear: event.target.value })} className="input-field mt-1" placeholder="YYYY" />
                              </label>
                              <label className="text-sm text-gray-700">CVV
                                <input inputMode="numeric" autoComplete="cc-csc" value={collectionForm.cvv} onChange={event => setCollectionForm({ ...collectionForm, cvv: event.target.value })} className="input-field mt-1" />
                              </label>
                            </div>
                          </div>
                        )}
                        {matchingPartners.length === 0 && !(collectionForm.channel === 'card' && paymentOptions?.supportsHostedCardCheckout)
                          && <p role="alert" className="text-sm text-red-700">No provider is configured for this payment method.</p>}
                      </>
                    )}
                  </>}
              </section>
            )}
            {collectionResult && (
              <div role="status" className="space-y-2 rounded-lg border border-blue-200 bg-blue-50 p-3 text-sm text-blue-900">
                <p className="font-medium">Payment status: {collectionResult.status}</p>
                <p>{collectionResult.currency} {collectionResult.depositAmount.toFixed(2)} deposit · {collectionResult.status.toLowerCase() === 'pending' ? 'Reservation is held until payment is confirmed.' : 'The reservation status will update when the provider confirms payment.'}</p>
                {collectionResult.clientSecret && <a href={collectionResult.clientSecret} target="_blank" rel="noreferrer" className="inline-flex font-medium underline underline-offset-2">Continue to secure payment</a>}
                {collectionResult.redirectHtml && <iframe title="Secure payment verification" sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation" srcDoc={collectionResult.redirectHtml} className="h-72 w-full rounded-md border bg-white" />}
              </div>
            )}
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => { setShowCreate(false); setCollectionResult(null); }} className="btn-secondary">Close</button>
              {!collectionResult && <button onClick={handleCreate} disabled={creating || paymentSettingsLoading || !form.customerName.trim() || !form.reservationTime || (paymentSettingsForm.tableDepositEnabled && !packageFormSelection)} className="btn-primary">{creating ? 'Creating...' : paymentSettingsForm.tableDepositEnabled ? 'Create & collect deposit' : 'Create Reservation'}</button>}
            </div>
          </div>
        </Modal>
      )}

      {detailId && (
        <Modal onClose={() => setDetailId(null)} title="Reservation Detail">
          {detailLoading ? <LoadingSpinner message="Loading..." /> : detail ? (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-4">
                <div><p className="text-xs text-gray-500 mb-1">Customer</p><p className="text-sm font-medium">{detail.customerName}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Phone</p><p className="text-sm">{detail.customerPhone || '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Party Size</p><p className="text-sm">{detail.partySize}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Status</p><span className={`badge ${statusBadge[detail.status] ?? 'bg-gray-100 text-gray-700'}`}>{detail.status}</span></div>
                <div><p className="text-xs text-gray-500 mb-1">Reservation Time</p><p className="text-sm">{new Date(detail.reservationTime).toLocaleString()}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Table</p><p className="text-sm">{detail.diningTableId ? detail.diningTableId.slice(0, 8) : '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Created</p><p className="text-sm">{new Date(detail.createdAt).toLocaleString()}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Seated</p><p className="text-sm">{detail.seatedAt ? new Date(detail.seatedAt).toLocaleString() : '—'}</p></div>
              </div>
              {detail.notes && <div><p className="text-xs text-gray-500 mb-1">Notes</p><p className="text-sm bg-gray-50 p-3 rounded-lg">{detail.notes}</p></div>}
              <section className="border-t border-gray-200 pt-4">
                <h3 className="font-medium text-sm text-gray-900">Deposit and refund history</h3>
                {paymentAttemptsLoading ? <p className="mt-2 text-sm text-gray-500">Loading payment history...</p>
                  : (paymentAttempts ?? []).length === 0 ? <p className="mt-2 text-sm text-gray-500">No deposit payments have been initiated.</p>
                  : <div className="mt-2 divide-y divide-gray-100">
                    {(paymentAttempts ?? []).map(attempt => (
                      <div key={attempt.id} className="py-3 text-sm">
                        <div className="flex flex-wrap justify-between gap-2">
                          <span className="font-medium">{attempt.provider} · {attempt.channel}</span>
                          <span className="text-gray-700">{attempt.currencyCode} {attempt.amount.toFixed(2)} · {attempt.status}</span>
                        </div>
                        {attempt.failureReason && <p className="mt-1 text-xs text-red-700">{attempt.failureReason}</p>}
                        {(attempt.noShowFeeAmount > 0 || attempt.refundAmount > 0) && (
                          <p className="mt-1 text-xs text-gray-600">
                            No-show fee {attempt.currencyCode} {attempt.noShowFeeAmount.toFixed(2)} · refund {attempt.currencyCode} {attempt.refundAmount.toFixed(2)}
                          </p>
                        )}
                        {attempt.refundFailureReason && <p role="status" className="mt-1 text-xs text-amber-800">Manual refund required: {attempt.refundFailureReason}</p>}
                        {attempt.refundedAt && <p className="mt-1 text-xs text-gray-500">Refunded {new Date(attempt.refundedAt).toLocaleString()}</p>}
                        {attempt.status === 'Pending' && <p className="mt-1 text-xs text-gray-500">Payment hold expires {new Date(attempt.holdExpiresAt).toLocaleString()}</p>}
                      </div>
                    ))}
                  </div>}
              </section>
              <div className="flex justify-end pt-2"><button onClick={() => setDetailId(null)} className="btn-secondary">Close</button></div>
            </div>
          ) : (
            <EmptyState title="Not found" description="Reservation details could not be loaded" />
          )}
        </Modal>
      )}

      {seatRes && (
        <Modal onClose={() => setSeatRes(null)} title={`Seat ${seatRes.customerName}`}>
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Dining table</label>
              <select value={seatTableId} onChange={e => setSeatTableId(e.target.value)} className="input-field">
                <option value="">Select a table...</option>
                {(tables ?? []).filter(t => t.status === 'Available').map(t => <option key={t.id} value={t.id}>{t.label} (capacity {t.seatCapacity})</option>)}
                {(tables ?? []).filter(t => t.status !== 'Available').map(t => <option key={t.id} value={t.id}>{t.label} ({t.status}, capacity {t.seatCapacity})</option>)}
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setSeatRes(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleSeat} disabled={saving || !seatTableId} className="btn-primary">{saving ? 'Seating...' : 'Seat Reservation'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editRes && (
        <Modal onClose={() => setEditRes(null)} title="Edit Reservation">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name</label><input value={editForm.customerName} onChange={e => setEditForm({ ...editForm, customerName: e.target.value })} className="input-field" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone</label><input value={editForm.customerPhone} onChange={e => setEditForm({ ...editForm, customerPhone: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min="1" max="20" value={editForm.partySize} onChange={e => setEditForm({ ...editForm, partySize: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Date & Time</label><input type="datetime-local" value={editForm.reservationTime} onChange={e => setEditForm({ ...editForm, reservationTime: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><textarea value={editForm.notes} onChange={e => setEditForm({ ...editForm, notes: e.target.value })} className="input-field" rows={2} /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditRes(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleUpdate} disabled={saving} className="btn-primary">{saving ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
