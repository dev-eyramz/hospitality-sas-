import { confirmAction } from '../../components/shared';
import { useEffect, useState } from 'react';
import { UsersRound, Phone, Clock, Bell, UserCheck, XCircle, Plus, Edit2, Trash2, Eye, ListFilter } from 'lucide-react';
import {
  waitlistApi, diningTablesApi, ordersApi, reservationsApi, hotelPmsApi, mealBookingsApi,
  type WaitlistEntryDto, type OrderSummary, type ReservationDto, type HotelReservationDto, type TenantMealBookingDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import type { ReactNode } from 'react';

const statusBadge: Record<string, string> = {
  Waiting: 'bg-amber-100 text-amber-800', Notified: 'bg-blue-100 text-blue-800', Seated: 'bg-green-100 text-green-800',
  Cancelled: 'bg-red-100 text-red-700', Expired: 'bg-gray-100 text-gray-700',
};

const processStatusColors: Record<string, string> = {
  Placed: 'bg-amber-100 text-amber-800',
  Requested: 'bg-amber-100 text-amber-800',
  PENDING: 'bg-amber-100 text-amber-800',
  Confirmed: 'bg-blue-100 text-blue-800',
  CONFIRMED: 'bg-blue-100 text-blue-800',
  Reserved: 'bg-blue-100 text-blue-800',
  Preparing: 'bg-indigo-100 text-indigo-800',
  PREPARING: 'bg-indigo-100 text-indigo-800',
  Ready: 'bg-green-100 text-green-800',
  READY: 'bg-green-100 text-green-800',
  Seated: 'bg-green-100 text-green-800',
  CheckedIn: 'bg-green-100 text-green-800',
  OutForDelivery: 'bg-violet-100 text-violet-800',
  Completed: 'bg-gray-100 text-gray-700',
  SERVED: 'bg-gray-100 text-gray-700',
  CheckedOut: 'bg-gray-100 text-gray-700',
  Cancelled: 'bg-red-100 text-red-700',
  CANCELLED: 'bg-red-100 text-red-700',
  NoShow: 'bg-red-100 text-red-700',
  NO_SHOW: 'bg-red-100 text-red-700',
};

function processStatusBadge(status: string) {
  return `badge ${processStatusColors[status] ?? 'bg-gray-100 text-gray-700'}`;
}

function SourceSection({
  title, loading, error, empty, children,
}: {
  title: string;
  loading: boolean;
  error: string | null;
  empty: boolean;
  children: ReactNode;
}) {
  return (
    <section className="space-y-2">
      <h4 className="font-semibold text-gray-900">{title}</h4>
      {loading && <p className="text-sm text-gray-500">Loading...</p>}
      {error && <p role="alert" className="text-sm text-red-600">Could not load this section: {error}</p>}
      {!loading && !error && empty && <p className="text-sm text-gray-500">No records for today.</p>}
      {!loading && !error && !empty && children}
    </section>
  );
}

function localDateString(date: Date) {
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

export function WaitlistPage() {
  const [venueId, setVenueId] = useState('');
  const [showAll, setShowAll] = useState(false);
  const todayDate = new Date();
  const today = localDateString(todayDate);
  const tomorrowDate = new Date(todayDate.getFullYear(), todayDate.getMonth(), todayDate.getDate() + 1);
  const tomorrow = localDateString(tomorrowDate);
  const { data: entries, loading, error, refresh, refreshInBackground: refreshEntriesInBackground } = useApi(
    () => waitlistApi.list(venueId, !showAll),
    [venueId, showAll],
    !!venueId
  );
  const {
    data: orders, loading: ordersLoading, error: ordersError, refreshInBackground: refreshOrdersInBackground,
  } = useApi(() => ordersApi.listForDate(venueId, today), [venueId, today], !!venueId);
  const {
    data: reservations, loading: reservationsLoading, error: reservationsError, refreshInBackground: refreshReservationsInBackground,
  } = useApi(() => reservationsApi.listForDate(venueId, today), [venueId, today], !!venueId);
  const {
    data: hotelReservationsPage, loading: hotelLoading, error: hotelError, refreshInBackground: refreshHotelReservationsInBackground,
  } = useApi(
    () => hotelPmsApi.reservations(venueId, { from: today, to: tomorrow }),
    [venueId, today, tomorrow],
    !!venueId
  );
  const {
    data: mealBookings, loading: mealBookingsLoading, error: mealBookingsError, refreshInBackground: refreshMealBookingsInBackground,
  } = useApi(() => mealBookingsApi.listForDate(today), [today], !!venueId);
  const { data: tables, refreshInBackground: refreshTablesInBackground } = useApi(
    () => diningTablesApi.list(venueId),
    [venueId],
    !!venueId
  );
  useEffect(() => {
    if (!venueId) return;
    let active = true;
    let timer: number;
    const poll = async () => {
      await Promise.all([
        refreshEntriesInBackground(),
        refreshOrdersInBackground(),
        refreshReservationsInBackground(),
        refreshHotelReservationsInBackground(),
        refreshMealBookingsInBackground(),
        refreshTablesInBackground(),
      ]);
      if (active) timer = window.setTimeout(() => void poll(), 30_000);
    };
    timer = window.setTimeout(() => void poll(), 30_000);
    return () => {
      active = false;
      window.clearTimeout(timer);
    };
  }, [
    venueId,
    refreshEntriesInBackground,
    refreshOrdersInBackground,
    refreshReservationsInBackground,
    refreshHotelReservationsInBackground,
    refreshMealBookingsInBackground,
    refreshTablesInBackground,
  ]);
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );
  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ customerName: '', customerPhone: '', partySize: '2', quotedWait: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [seatTarget, setSeatTarget] = useState<{ id: string; customerName: string } | null>(null);
  const [seatTableId, setSeatTableId] = useState('');
  const [editEntry, setEditEntry] = useState<WaitlistEntryDto | null>(null);
  const [editForm, setEditForm] = useState({ customerName: '', customerPhone: '', partySize: '2', quotedWait: '' });
  const [detailEntry, setDetailEntry] = useState<any | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  const handleAction = async (action: () => Promise<unknown>) => {
    try { await action(); refresh(); } catch (err) { setFormError(err instanceof Error ? err.message : 'Action failed'); }
  };

  const handleJoin = async () => {
    if (!form.customerName.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await waitlistApi.join({
        venueId,
        customerName: form.customerName,
        customerPhone: form.customerPhone || undefined,
        partySize: parseInt(form.partySize) || 2,
        quotedWaitMinutes: form.quotedWait ? parseInt(form.quotedWait) : undefined,
      });
      setShowModal(false);
      setForm({ customerName: '', customerPhone: '', partySize: '2', quotedWait: '' });
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to add to waitlist');
    } finally {
      setCreating(false);
    }
  };

  const handleSeat = async () => {
    if (!seatTarget || !seatTableId) return;
    setCreating(true);
    setFormError(null);
    try {
      await waitlistApi.seat(seatTarget.id, seatTableId);
      setSeatTarget(null);
      setSeatTableId('');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to seat guest');
    } finally {
      setCreating(false);
    }
  };

  const openEdit = (entry: WaitlistEntryDto) => {
    setFormError(null);
    setEditEntry(entry);
    setEditForm({
      customerName: entry.customerName,
      customerPhone: entry.customerPhone ?? '',
      partySize: String(entry.partySize),
      quotedWait: entry.quotedWaitMinutes != null ? String(entry.quotedWaitMinutes) : '',
    });
  };

  const handleEdit = async () => {
    if (!editEntry) return;
    setCreating(true);
    setFormError(null);
    try {
      await waitlistApi.update(editEntry.id, {
        customerName: editForm.customerName || undefined,
        customerPhone: editForm.customerPhone || undefined,
        partySize: editForm.partySize ? parseInt(editForm.partySize) : undefined,
        quotedWaitMinutes: editForm.quotedWait ? parseInt(editForm.quotedWait) : undefined,
      });
      setEditEntry(null);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update waitlist entry');
    } finally {
      setCreating(false);
    }
  };

  const handleDelete = async (entry: WaitlistEntryDto) => {
    if (!await confirmAction(`Delete waitlist entry for ${entry.customerName}?`)) return;
    await handleAction(() => waitlistApi.delete(entry.id));
  };

  const openDetail = async (entry: WaitlistEntryDto) => {
    setDetailLoading(true);
    setFormError(null);
    try {
      const detail = await waitlistApi.get(entry.id);
      setDetailEntry(detail);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to load waitlist entry details');
    } finally {
      setDetailLoading(false);
    }
  };

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading waitlist..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const allEntries = entries ?? [];
  const active = allEntries.filter(e => e.status === 'Waiting' || e.status === 'Notified');
  const waiting = allEntries.filter(e => e.status === 'Waiting').length;
  const notified = allEntries.filter(e => e.status === 'Notified').length;
  const seated = allEntries.filter(e => e.status === 'Seated').length;
  const availableTables = (tables ?? []).filter(t => t.status === 'Available');
  const visibleEntries = showAll ? allEntries : active;
  const todayOrders = orders ?? [];
  const todayReservations = reservations ?? [];
  const todayHotelReservations = hotelReservationsPage?.items ?? [];
  const mealBookingRows = mealBookings ?? [];

  return (
    <div className="space-y-6">
      {venueSelector}

      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Waiting</p><p className="text-2xl font-bold text-amber-600 mt-1">{waiting}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Notified</p><p className="text-2xl font-bold text-blue-600 mt-1">{notified}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Seated</p><p className="text-2xl font-bold text-green-600 mt-1">{seated}</p></div>
      </div>

      <section className="space-y-4">
        <div>
          <h3 className="text-lg font-semibold">Today at this venue</h3>
          <p className="text-sm text-gray-500 mt-1">Statuses refresh automatically every 30 seconds from each workflow.</p>
        </div>
        <div className="grid gap-6 xl:grid-cols-2">
          <SourceSection title="Today's orders" loading={ordersLoading} error={ordersError} empty={todayOrders.length === 0}>
            <div className="divide-y rounded-lg border border-gray-200 bg-white">
              {todayOrders.map((order: OrderSummary) => (
                <div key={order.id} className="flex items-center justify-between gap-3 p-3">
                  <div className="min-w-0">
                    <p className="font-medium text-gray-900">{order.customerName || 'Guest'} · Order #{order.orderNumber}</p>
                    <p className="text-sm text-gray-500">
                      {order.fulfillmentType} · {order.customerPhone || 'No phone'} · {new Date(order.placedAt).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}
                    </p>
                  </div>
                  <span className={processStatusBadge(order.status)}>{order.status}</span>
                </div>
              ))}
            </div>
          </SourceSection>

          <SourceSection title="Today's table reservations" loading={reservationsLoading} error={reservationsError} empty={todayReservations.length === 0}>
            <div className="divide-y rounded-lg border border-gray-200 bg-white">
              {todayReservations.map((reservation: ReservationDto) => (
                <div key={reservation.id} className="flex items-center justify-between gap-3 p-3">
                  <div className="min-w-0">
                    <p className="font-medium text-gray-900">{reservation.customerName} · Party of {reservation.partySize}</p>
                    <p className="text-sm text-gray-500">
                      {reservation.customerPhone || 'No phone'} · {new Date(reservation.reservationTime).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}
                    </p>
                  </div>
                  <span className={processStatusBadge(reservation.status)}>{reservation.status}</span>
                </div>
              ))}
            </div>
          </SourceSection>

          <SourceSection title="Hotel bookings covering today" loading={hotelLoading} error={hotelError} empty={todayHotelReservations.length === 0}>
            <div className="divide-y rounded-lg border border-gray-200 bg-white">
              {todayHotelReservations.map((reservation: HotelReservationDto) => (
                <div key={reservation.id} className="flex items-center justify-between gap-3 p-3">
                  <div className="min-w-0">
                    <p className="font-medium text-gray-900">
                      {[reservation.guestFirstName, reservation.guestLastName].filter(Boolean).join(' ') || 'Hotel guest'}
                    </p>
                    <p className="text-sm text-gray-500">
                      {reservation.roomTypeName || 'Room'}{reservation.roomNumber ? ` · ${reservation.roomNumber}` : ''} · {reservation.checkIn} to {reservation.checkOut}
                    </p>
                  </div>
                  <span className={processStatusBadge(reservation.status)}>{reservation.status}</span>
                </div>
              ))}
            </div>
          </SourceSection>

          <SourceSection title="Today's contract meal bookings (tenant-wide)" loading={mealBookingsLoading} error={mealBookingsError} empty={mealBookingRows.length === 0}>
            <div className="divide-y rounded-lg border border-gray-200 bg-white">
              {mealBookingRows.map((booking: TenantMealBookingDto) => (
                <div key={booking.id} className="flex items-center justify-between gap-3 p-3">
                  <div className="min-w-0">
                    <p className="font-medium text-gray-900">{booking.memberName} · {booking.contractEntityName}</p>
                    <p className="text-sm text-gray-500">
                      {booking.mealType} · {booking.menuItemName} × {booking.quantity} · {booking.memberPhone || 'No phone'}
                    </p>
                  </div>
                  <span className={processStatusBadge(booking.status)}>{booking.status}</span>
                </div>
              ))}
            </div>
          </SourceSection>
        </div>
      </section>

      <div className="flex justify-between items-center flex-wrap gap-3">
        <h3 className="text-lg font-semibold">{showAll ? 'All Waitlist Entries' : 'Active Waitlist'}</h3>
        <div className="flex gap-2">
          <button onClick={() => setShowAll(v => !v)} className="btn-secondary text-sm flex items-center gap-1.5"><ListFilter size={14} /> {showAll ? 'Active only' : 'Show all/history'}</button>
          <button onClick={() => { setFormError(null); setShowModal(true); }} className="btn-primary"><Plus size={18} className="mr-2" /> Add to Waitlist</button>
        </div>
      </div>

      {visibleEntries.length === 0 ? (
        <EmptyState title={showAll ? 'No waitlist entries' : 'No active waitlist entries'} description={showAll ? 'Waitlist history will appear here.' : 'Add guests to the waitlist to get started'} />
      ) : (
        <div className="grid gap-4">
          {visibleEntries.map(entry => (
            <div key={entry.id} className="card p-5 flex items-center justify-between gap-4 flex-wrap">
              <div className="flex items-center gap-4 min-w-0">
                <div className="w-10 h-10 bg-amber-50 rounded-full flex items-center justify-center text-sm font-medium text-amber-700 shrink-0">
                  {entry.customerName.split(' ').map(n => n[0]).join('')}
                </div>
                <div className="min-w-0">
                  <p className="font-medium text-gray-900">{entry.customerName}</p>
                  <div className="flex items-center gap-3 text-sm text-gray-500 mt-0.5 flex-wrap">
                    <span className="flex items-center gap-1"><UsersRound size={12} /> Party of {entry.partySize}</span>
                    {entry.quotedWaitMinutes != null && <span className="flex items-center gap-1"><Clock size={12} /> ~{entry.quotedWaitMinutes} min wait</span>}
                    {entry.customerPhone && <span className="flex items-center gap-1"><Phone size={12} /> {entry.customerPhone}</span>}
                  </div>
                  <p className="text-xs text-gray-400 mt-0.5">Joined {new Date(entry.joinedAt).toLocaleString()}</p>
                </div>
              </div>
              <div className="flex items-center gap-2 flex-wrap">
                <span className={`badge ${statusBadge[entry.status]}`}>{entry.status}</span>
                <button onClick={() => void openDetail(entry)} className="btn-ghost text-xs py-1.5"><Eye size={12} className="mr-1" /> Details</button>
                {(entry.status === 'Waiting' || entry.status === 'Notified') && (
                  <button onClick={() => openEdit(entry)} className="btn-ghost text-xs py-1.5"><Edit2 size={12} className="mr-1" /> Edit</button>
                )}
                {entry.status === 'Waiting' && (
                  <button onClick={() => handleAction(() => waitlistApi.notify(entry.id))} className="btn-primary text-xs py-1.5"><Bell size={12} className="mr-1" /> Notify</button>
                )}
                {entry.status === 'Notified' && (
                  <button onClick={() => { setFormError(null); setSeatTarget({ id: entry.id, customerName: entry.customerName }); setSeatTableId(''); }} className="btn-primary text-xs py-1.5"><UserCheck size={12} className="mr-1" /> Seat</button>
                )}
                {(entry.status === 'Waiting' || entry.status === 'Notified') && (
                  <button onClick={() => handleAction(() => waitlistApi.cancel(entry.id))} className="btn-ghost text-xs py-1.5 text-red-600"><XCircle size={12} className="mr-1" /> Cancel</button>
                )}
                <button onClick={() => void handleDelete(entry)} className="btn-ghost text-xs py-1.5 text-red-600"><Trash2 size={12} /></button>
              </div>
            </div>
          ))}
        </div>
      )}

      {seatTarget && (
        <Modal onClose={() => setSeatTarget(null)} title={`Seat ${seatTarget.customerName}`}>
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Dining table</label>
              <select value={seatTableId} onChange={e => setSeatTableId(e.target.value)} className="input-field">
                <option value="">Select an available table...</option>
                {availableTables.map(t => <option key={t.id} value={t.id}>{t.label} (capacity {t.seatCapacity})</option>)}
                {(tables ?? []).filter(t => t.status !== 'Available').map(t => <option key={t.id} value={t.id}>{t.label} ({t.status}, capacity {t.seatCapacity})</option>)}
              </select>
              {availableTables.length === 0 && <p className="text-xs text-amber-700 mt-1">No tables are currently marked Available; you can still select another table if appropriate.</p>}
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setSeatTarget(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleSeat} disabled={creating || !seatTableId} className="btn-primary">{creating ? 'Seating...' : 'Seat Guest'}</button>
            </div>
          </div>
        </Modal>
      )}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add to Waitlist">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name</label><input value={form.customerName} onChange={e => setForm({ ...form, customerName: e.target.value })} className="input-field" placeholder="e.g. John Smith" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone (optional)</label><input value={form.customerPhone} onChange={e => setForm({ ...form, customerPhone: e.target.value })} className="input-field" placeholder="555-0100" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min={1} value={form.partySize} onChange={e => setForm({ ...form, partySize: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Est. Wait (min)</label><input type="number" min={0} value={form.quotedWait} onChange={e => setForm({ ...form, quotedWait: e.target.value })} className="input-field" placeholder="20" /></div>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleJoin} disabled={creating} className="btn-primary">{creating ? 'Adding...' : 'Add to Waitlist'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editEntry && (
        <Modal onClose={() => setEditEntry(null)} title="Edit Waitlist Entry">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name</label><input value={editForm.customerName} onChange={e => setEditForm({ ...editForm, customerName: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone</label><input value={editForm.customerPhone} onChange={e => setEditForm({ ...editForm, customerPhone: e.target.value })} className="input-field" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min={1} value={editForm.partySize} onChange={e => setEditForm({ ...editForm, partySize: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Est. Wait (min)</label><input type="number" min={0} value={editForm.quotedWait} onChange={e => setEditForm({ ...editForm, quotedWait: e.target.value })} className="input-field" /></div>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditEntry(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleEdit} disabled={creating} className="btn-primary">{creating ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}

      {(detailEntry || detailLoading) && (
        <Modal onClose={() => { if (!detailLoading) setDetailEntry(null); }} title="Waitlist Entry Details">
          {detailLoading ? <LoadingSpinner message="Loading details..." /> : detailEntry && (
            <div className="space-y-2 text-sm">
              <p><span className="font-medium text-gray-700">Customer:</span> {detailEntry.customerName}</p>
              <p><span className="font-medium text-gray-700">Phone:</span> {detailEntry.customerPhone || '—'}</p>
              <p><span className="font-medium text-gray-700">Party size:</span> {detailEntry.partySize}</p>
              <p><span className="font-medium text-gray-700">Quoted wait:</span> {detailEntry.quotedWaitMinutes != null ? `${detailEntry.quotedWaitMinutes} min` : '—'}</p>
              <p><span className="font-medium text-gray-700">Status:</span> <span className={`badge ${statusBadge[detailEntry.status] || 'bg-gray-100 text-gray-700'}`}>{detailEntry.status}</span></p>
              <p><span className="font-medium text-gray-700">Joined:</span> {detailEntry.joinedAt ? new Date(detailEntry.joinedAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Notified:</span> {detailEntry.notifiedAt ? new Date(detailEntry.notifiedAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Seated:</span> {detailEntry.seatedAt ? new Date(detailEntry.seatedAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Dining table:</span> {detailEntry.diningTableId || '—'}</p>
              <div className="flex justify-end pt-3"><button onClick={() => setDetailEntry(null)} className="btn-secondary">Close</button></div>
            </div>
          )}
        </Modal>
      )}
    </div>
  );
}
