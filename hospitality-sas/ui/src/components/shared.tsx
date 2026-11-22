import { useState, useEffect } from 'react';
import { Loader2, AlertCircle, Inbox, RefreshCw } from 'lucide-react';
import { venuesApi, type VenueDto } from '../lib/services';

/** Centered loading spinner with optional message */
export function LoadingSpinner({ message }: { message?: string }) {
  return (
    <div className="flex flex-col items-center justify-center py-16">
      <Loader2 className="animate-spin text-brand-600" size={32} />
      {message && <p className="mt-3 text-sm text-gray-500">{message}</p>}
    </div>
  );
}

/** Dismissable error banner with retry */
export function ErrorBanner({ error, onRetry }: { error: string; onRetry?: () => void }) {
  return (
    <div className="bg-red-50 border border-red-200 rounded-lg p-4 flex items-start gap-3">
      <AlertCircle size={18} className="text-red-500 mt-0.5 shrink-0" />
      <div className="flex-1">
        <p className="text-sm font-medium text-red-800">{error}</p>
      </div>
      {onRetry && (
        <button onClick={onRetry} className="flex items-center gap-1 text-sm text-red-600 hover:text-red-800">
          <RefreshCw size={14} /> Retry
        </button>
      )}
    </div>
  );
}

/** Empty state placeholder with icon and message */
export function EmptyState({ icon, title, description }: { icon?: React.ReactNode; title: string; description?: string }) {
  return (
    <div className="flex flex-col items-center justify-center py-16 text-center">
      {icon || <Inbox size={40} className="text-gray-300" />}
      <p className="mt-3 text-sm font-medium text-gray-900">{title}</p>
      {description && <p className="mt-1 text-sm text-gray-500">{description}</p>}
    </div>
  );
}

/**
 * Venue selector dropdown — fetches venues from the API and calls
 * `onChange` with the selected venueId. Loads the first venue by default.
 */
export function VenueSelector({ onChange, className }: { onChange: (venueId: string) => void; className?: string }) {
  const [venues, setVenues] = useState<VenueDto[]>([]);
  const [selected, setSelected] = useState<string>('');
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    venuesApi.list()
      .then(v => {
        setVenues(v);
        if (v.length > 0) {
          setSelected(v[0]!.id);
          onChange(v[0]!.id);
        }
      })
      .catch(() => { /* handled by parent error state */ })
      .finally(() => setLoading(false));
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (loading) return <LoadingSpinner message="Loading venues..." />;
  if (venues.length === 0) return <ErrorBanner error="No venues found. Create a venue first." />;

  return (
    <select
      value={selected}
      onChange={e => { setSelected(e.target.value); onChange(e.target.value); }}
      className={`input-field w-auto ${className || ''}`}
    >
      {venues.map(v => (
        <option key={v.id} value={v.id}>{v.name}</option>
      ))}
    </select>
  );
}
