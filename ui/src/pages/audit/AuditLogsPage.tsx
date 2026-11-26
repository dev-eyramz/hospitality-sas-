import { useState } from 'react';
import { Search } from 'lucide-react';
import { useAuth } from '../../hooks/useAuth';
import { useApi } from '../../hooks/useApi';
import { auditLogsApi, type AuditLogEntryDto } from '../../lib/services';
import { EmptyState, ErrorBanner, LoadingSpinner } from '../../components/shared';

const pageSize = 25;

function prettyJson(value: string | null) {
  if (!value) return '—';
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
}

function localDateTimeToIso(value: string) {
  return value ? new Date(value).toISOString() : undefined;
}

export function AuditLogsPage() {
  const { user } = useAuth();
  if (user?.role !== 'Owner' && user?.role !== 'Manager') {
    return (
      <div className="card p-6">
        <h2 className="text-lg font-semibold">Access restricted</h2>
        <p className="mt-1 text-sm text-gray-600">Audit logs are available to owners and managers.</p>
      </div>
    );
  }

  return <AuditLogsViewer />;
}

function AuditLogsViewer() {
  const [filters, setFilters] = useState({ tableName: '', rowId: '', actorUserId: '', from: '', to: '' });
  const [activeFilters, setActiveFilters] = useState(filters);
  const [page, setPage] = useState(1);
  const { data, loading, error, refresh } = useApi(
    () => auditLogsApi.list({
      tableName: activeFilters.tableName.trim() || undefined,
      rowId: activeFilters.rowId.trim() || undefined,
      actorUserId: activeFilters.actorUserId.trim() || undefined,
      from: localDateTimeToIso(activeFilters.from),
      to: localDateTimeToIso(activeFilters.to),
      page,
      pageSize,
    }),
    [activeFilters, page],
  );

  const applyFilters = () => {
    setPage(1);
    setActiveFilters({ ...filters });
  };

  if (loading && !data) return <LoadingSpinner message="Loading audit log..." />;
  if (error && !data) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      {error && <ErrorBanner error={error} onRetry={refresh} />}

      <section className="card p-5 space-y-4">
        <div>
          <h2 className="text-lg font-semibold">Audit log</h2>
          <p className="text-sm text-gray-500">Review tenant-scoped record changes and their before/after values.</p>
        </div>
        <form
          className="grid gap-3 md:grid-cols-3"
          onSubmit={event => { event.preventDefault(); applyFilters(); }}
        >
          <label className="text-sm text-gray-700">
            Table
            <input value={filters.tableName} onChange={event => setFilters({ ...filters, tableName: event.target.value })}
              placeholder="e.g. hotel_reservations" className="input-field mt-1" />
          </label>
          <label className="text-sm text-gray-700">
            Record ID
            <input value={filters.rowId} onChange={event => setFilters({ ...filters, rowId: event.target.value })}
              placeholder="UUID" className="input-field mt-1" />
          </label>
          <label className="text-sm text-gray-700">
            Actor user ID
            <input value={filters.actorUserId} onChange={event => setFilters({ ...filters, actorUserId: event.target.value })}
              placeholder="UUID" className="input-field mt-1" />
          </label>
          <label className="text-sm text-gray-700">
            From
            <input type="datetime-local" value={filters.from} onChange={event => setFilters({ ...filters, from: event.target.value })}
              className="input-field mt-1" />
          </label>
          <label className="text-sm text-gray-700">
            To (exclusive)
            <input type="datetime-local" value={filters.to} onChange={event => setFilters({ ...filters, to: event.target.value })}
              className="input-field mt-1" />
          </label>
          <div className="flex items-end gap-2">
            <button type="submit" className="btn-primary flex items-center gap-2"><Search size={16} /> Apply filters</button>
            <button type="button" className="btn-secondary" onClick={() => {
              const clearedFilters = { tableName: '', rowId: '', actorUserId: '', from: '', to: '' };
              setFilters(clearedFilters);
              setActiveFilters(clearedFilters);
              setPage(1);
            }}>Clear</button>
          </div>
        </form>
      </section>

      {loading && data && <div className="text-sm text-gray-500">Refreshing audit records…</div>}
      {!data || data.items.length === 0 ? (
        <EmptyState title="No audit records" description="No changes match the selected filters." />
      ) : (
        <>
          <div className="space-y-3">
            {data.items.map((entry: AuditLogEntryDto) => (
              <article key={entry.id} className="card p-4">
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div>
                    <div className="flex items-center gap-2">
                      <span className={`badge ${entry.operation === 'DELETE' ? 'bg-red-100 text-red-700' : entry.operation === 'INSERT' ? 'bg-green-100 text-green-700' : 'bg-blue-100 text-blue-700'}`}>
                        {entry.operation}
                      </span>
                      <h3 className="font-semibold text-gray-900">{entry.tableName}</h3>
                    </div>
                    <p className="mt-2 break-all text-xs text-gray-500">
                      Record: {entry.rowId ?? '—'} · Actor: {entry.actorUserId ?? 'System'} · IP: {entry.actorIp ?? '—'}
                    </p>
                  </div>
                  <time className="text-sm text-gray-500" dateTime={entry.occurredAt}>
                    {new Date(entry.occurredAt).toLocaleString()}
                  </time>
                </div>
                <details className="mt-3 border-t border-gray-100 pt-3">
                  <summary className="cursor-pointer text-sm font-medium text-brand-700">View before and after</summary>
                  <div className="mt-3 grid gap-3 lg:grid-cols-2">
                    <div>
                      <h4 className="mb-1 text-xs font-semibold uppercase text-gray-500">Before</h4>
                      <pre className="max-h-80 overflow-auto rounded-sm bg-gray-50 p-3 text-xs">{prettyJson(entry.oldData)}</pre>
                    </div>
                    <div>
                      <h4 className="mb-1 text-xs font-semibold uppercase text-gray-500">After</h4>
                      <pre className="max-h-80 overflow-auto rounded-sm bg-gray-50 p-3 text-xs">{prettyJson(entry.newData)}</pre>
                    </div>
                  </div>
                  <p className="mt-2 break-all text-xs text-gray-500">
                    Correlation: {entry.correlationId ?? '—'} · Request: {entry.requestId ?? '—'}
                  </p>
                </details>
              </article>
            ))}
          </div>
          <div className="flex items-center justify-between">
            <p className="text-sm text-gray-500">
              {data.totalCount} record{data.totalCount === 1 ? '' : 's'} · Page {data.page} of {data.totalPages}
            </p>
            <div className="flex gap-2">
              <button className="btn-secondary" disabled={data.page <= 1} onClick={() => setPage(current => current - 1)}>Previous</button>
              <button className="btn-secondary" disabled={data.page >= data.totalPages} onClick={() => setPage(current => current + 1)}>Next</button>
            </div>
          </div>
        </>
      )}
    </div>
  );
}
