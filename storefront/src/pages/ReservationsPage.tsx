import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface Venue {
  id: string;
  name: string;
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
}

const STATUS_LABEL: Record<string, string> = {
  Requested: 'Awaiting confirmation',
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

export function ReservationsPage() {
  const [venues, setVenues] = useState<Venue[]>([]);
  const [reservations, setReservations] = useState<Reservation[]>([]);
  const [venueId, setVenueId] = useState('');
  const [reservationTime, setReservationTime] = useState('');
  const [partySize, setPartySize] = useState(2);
  const [notes, setNotes] = useState('');
  const [loading, setLoading] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const [cancellingId, setCancellingId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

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
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load reservations.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!venueId || !reservationTime) return;

    setSubmitting(true);
    setError(null);
    setMessage(null);
    try {
      await api.post('/reservations', {
        venueId,
        partySize,
        reservationTime: new Date(reservationTime).toISOString(),
        notes: notes.trim() || null,
      });
      setMessage('Reservation request sent. The restaurant will confirm it shortly.');
      setReservationTime('');
      setPartySize(2);
      setNotes('');
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not request this reservation.');
    } finally {
      setSubmitting(false);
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
          <h1 className="text-2xl font-semibold">Reserve a table</h1>
          <p className="text-sm text-gray-600 mt-1">Send a request and track the restaurant’s confirmation.</p>
        </div>
        <nav className="flex gap-4 text-sm">
          <Link to="/" className="text-brand-600">Back to menu</Link>
          <Link to="/orders" className="text-brand-600">My orders</Link>
        </nav>
      </header>

      {error && <p role="alert" className="mb-5">{error}</p>}
      {message && <p role="status" className="shop-message mb-5">{message}</p>}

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
              disabled={loading || submitting || venues.length === 0 || !venueId}
              className="bg-brand-600 text-white px-4 py-2 font-medium disabled:opacity-50"
            >
              {submitting ? 'Sending request…' : 'Request reservation'}
            </button>
            <p className="text-xs text-gray-500">Your booking is pending until the restaurant confirms it.</p>
          </form>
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
      </div>
    </div>
  );
}
