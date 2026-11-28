import { useState } from 'react';
import { confirmAction, ErrorBanner, LoadingSpinner, VenueSelector } from '../../components/shared';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import {
  storefrontChannelSyncApi,
  type StorefrontChannelInboundOrderDto,
  type StorefrontChannelProviderDto,
  type StorefrontChannelReviewDto,
} from '../../lib/services';

type ChannelProductSnapshot = {
  name?: string;
  category?: string | null;
  price?: number;
  isAvailable?: boolean;
};

function readSnapshot(json: string): ChannelProductSnapshot | null {
  try {
    const snapshot: unknown = JSON.parse(json);
    if (typeof snapshot !== 'object' || snapshot === null) return null;
    return snapshot as ChannelProductSnapshot;
  } catch {
    return null;
  }
}

export function StorefrontChannelsPanel() {
  const { user } = useAuth();
  const [venueId, setVenueId] = useState('');
  const [credentials, setCredentials] = useState<Record<string, { accountId: string; accessToken: string }>>({});
  const [busyKey, setBusyKey] = useState('');
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');
  const [webhookSetup, setWebhookSetup] = useState<{ provider: string; path: string; secret: string } | null>(null);
  const { data: channels, loading, error, refresh } = useApi(
    () => storefrontChannelSyncApi.channels(venueId),
    [venueId],
    !!venueId,
  );
  const {
    data: reviews,
    loading: reviewsLoading,
    error: reviewsError,
    refresh: refreshReviews,
  } = useApi(
    () => storefrontChannelSyncApi.reviews(venueId),
    [venueId],
    !!venueId,
  );
  const {
    data: inboundOrders,
    loading: inboundOrdersLoading,
    error: inboundOrdersError,
    refresh: refreshInboundOrders,
  } = useApi(
    () => storefrontChannelSyncApi.inboundOrders(venueId),
    [venueId],
    !!venueId,
  );

  const refreshAll = async () => {
    await Promise.all([refresh(), refreshReviews(), refreshInboundOrders()]);
  };

  const connect = async (provider: StorefrontChannelProviderDto) => {
    const form = credentials[provider.provider];
    const accountId = form?.accountId.trim() || provider.connection?.externalAccountId || '';
    if (!venueId || !accountId || (!provider.connection && !form?.accessToken.trim())) {
      setActionError('Choose a venue and enter the channel account ID and access token.');
      return;
    }

    setBusyKey(provider.provider);
    setActionError('');
    setMessage('');
    try {
      await storefrontChannelSyncApi.configure({
        venueId,
        provider: provider.provider,
        externalAccountId: accountId,
        accessToken: form?.accessToken.trim() ?? '',
      });
      setCredentials(current => ({
        ...current,
        [provider.provider]: { accountId: '', accessToken: '' },
      }));
      setMessage(provider.connection
        ? `${provider.name} credentials updated. The endpoint will be verified on the next approved sync.`
        : `${provider.name} configuration saved. Existing active menu items are now awaiting review; the endpoint will be verified on first approval.`);
      await refreshAll();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : `Could not connect ${provider.name}.`);
    } finally {
      setBusyKey('');
    }
  };

  const disconnect = async (provider: StorefrontChannelProviderDto) => {
    if (!provider.connection || !await confirmAction(`Disconnect ${provider.name}? Pending reviews will be removed and the stored token erased. Existing listings remain on the external channel; local product mappings are retained for reconnecting the same account.`)) return;
    setBusyKey(provider.provider);
    setActionError('');
    setMessage('');
    try {
      await storefrontChannelSyncApi.disconnect(provider.connection.id);
      setMessage(`${provider.name} disconnected.`);
      await refreshAll();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : `Could not disconnect ${provider.name}.`);
    } finally {
      setBusyKey('');
    }
  };

  const generateWebhookSecret = async (provider: StorefrontChannelProviderDto) => {
    if (!provider.connection) return;
    setBusyKey(provider.provider);
    setActionError('');
    setWebhookSetup(null);
    try {
      const result = await storefrontChannelSyncApi.rotateWebhookSecret(provider.connection.id);
      setWebhookSetup({ provider: provider.name, path: result.webhookPath, secret: result.webhookSecret });
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not generate the webhook secret.');
    } finally {
      setBusyKey('');
    }
  };

  const retryInboundOrder = async (order: StorefrontChannelInboundOrderDto) => {
    setBusyKey(order.id);
    setActionError('');
    try {
      await storefrontChannelSyncApi.retryInboundOrder(order.id);
      setMessage(`Order ${order.externalOrderId} queued for import.`);
      await refreshInboundOrders();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not retry the channel order.');
      await refreshInboundOrders();
    } finally {
      setBusyKey('');
    }
  };

  const actOnReview = async (review: StorefrontChannelReviewDto, action: 'approve' | 'reject' | 'retry') => {
    setBusyKey(review.id);
    setActionError('');
    setMessage('');
    try {
      if (action === 'approve') await storefrontChannelSyncApi.approve(review.id);
      else if (action === 'retry') await storefrontChannelSyncApi.retry(review.id);
      else await storefrontChannelSyncApi.reject(review.id);
      setMessage(action === 'reject'
        ? 'Change rejected.'
        : 'Change queued. Channel sync will run in the background.');
      await refreshReviews();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Channel update failed.');
      await refreshReviews();
    } finally {
      setBusyKey('');
    }
  };

  if (!venueId) {
    return (
      <section className="space-y-5">
        <div>
          <h3 className="text-lg font-semibold text-gray-900">Storefront sales channels</h3>
          <p className="mt-1 text-sm text-gray-600">Connect approved channels and review catalog changes before they are published.</p>
        </div>
        <div className="card p-5">
          <label className="block text-sm font-medium text-gray-700">Venue</label>
          <VenueSelector value={venueId} onChange={setVenueId} />
          <p className="mt-2 text-xs text-gray-500">Channel connections and review queues are managed per venue.</p>
        </div>
      </section>
    );
  }

  if (loading) return <LoadingSpinner message="Loading sales channels..." />;

  return (
    <section className="space-y-5">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h3 className="text-lg font-semibold text-gray-900">Storefront sales channels</h3>
          <p className="mt-1 text-sm text-gray-600">Menu changes are queued for review. Only approved changes are sent to a connected channel.</p>
        </div>
        <div className="min-w-56">
          <label className="block text-xs font-medium text-gray-600">Venue</label>
          <VenueSelector value={venueId} onChange={setVenueId} />
        </div>
      </div>

      {error && <ErrorBanner error={error} onRetry={refresh} />}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}

      <div className="grid gap-4 lg:grid-cols-2">
        {(channels ?? []).map(provider => {
          const form = credentials[provider.provider] ?? { accountId: '', accessToken: '' };
          const isOwner = user?.role === 'Owner';
          return (
            <article key={provider.provider} className="card space-y-4 p-5">
              <div className="flex items-start justify-between gap-3">
                <div>
                  <h4 className="font-semibold text-gray-900">{provider.name}</h4>
                  <p className="mt-1 text-xs text-gray-500">
                    {provider.connection
                      ? `Configured for account ${provider.connection.externalAccountId}`
                      : provider.endpointConfigured ? 'Ready to configure' : 'Provider endpoint setup required'}
                  </p>
                </div>
                <span className={`rounded-full px-2.5 py-1 text-xs font-medium ${provider.connection ? 'bg-blue-50 text-blue-700' : 'bg-gray-100 text-gray-600'}`}>
                  {provider.connection ? 'Configured' : provider.endpointConfigured ? 'Not configured' : 'Setup required'}
                </span>
              </div>

              {!provider.endpointConfigured && (
                <p className="rounded-md bg-amber-50 p-3 text-xs text-amber-900">
                  {provider.configurationMessage} Configure the provider endpoint in server configuration before connecting a tenant account.
                </p>
              )}

              {provider.connection && (
                <div className="flex items-center justify-between gap-3 rounded-md bg-gray-50 p-3 text-xs text-gray-600">
                  <span>Access token is encrypted and never displayed.</span>
                  {isOwner && (
                    <div className="flex gap-2">
                      <button type="button" className="btn-secondary" disabled={busyKey === provider.provider} onClick={() => void generateWebhookSecret(provider)}>
                        Generate order webhook secret
                      </button>
                      <button type="button" className="btn-secondary" disabled={busyKey === provider.provider} onClick={() => void disconnect(provider)}>
                        Disconnect
                      </button>
                    </div>
                  )}
                </div>
              )}

              {provider.endpointConfigured && isOwner && (
                <div className="space-y-3">
                  <label className="block text-sm font-medium text-gray-700">
                    Channel account / shop ID
                    <input
                      className="input-field mt-1"
                      maxLength={200}
                      disabled={!!provider.connection}
                      value={form.accountId || provider.connection?.externalAccountId || ''}
                      onChange={event => setCredentials(current => ({
                        ...current,
                        [provider.provider]: { ...form, accountId: event.target.value },
                      }))}
                    />
                  </label>
                  <label className="block text-sm font-medium text-gray-700">
                    Access token
                    <input
                      className="input-field mt-1"
                      type="password"
                      autoComplete="new-password"
                      maxLength={8192}
                      value={form.accessToken}
                      placeholder={provider.connection ? 'Leave blank to keep the current token' : ''}
                      onChange={event => setCredentials(current => ({
                        ...current,
                        [provider.provider]: { ...form, accessToken: event.target.value },
                      }))}
                    />
                  </label>
                  <button type="button" className="btn-primary" disabled={busyKey === provider.provider} onClick={() => void connect(provider)}>
                    {busyKey === provider.provider ? 'Saving…' : provider.connection ? 'Update credentials' : 'Save channel setup'}
                  </button>
                </div>
              )}
              {!isOwner && !provider.connection && (
                <p className="text-xs text-gray-500">An Owner must configure channel credentials.</p>
              )}
            </article>
          );
        })}
      </div>

      {webhookSetup && (
        <div className="rounded-lg border border-amber-300 bg-amber-50 p-4 text-sm text-amber-950">
          <p className="font-semibold">{webhookSetup.provider} normalized-order webhook</p>
          <p className="mt-1">Copy this secret now; it is shown only once. Send it in the <code>X-Storefront-Webhook-Secret</code> header.</p>
          <p className="mt-2 break-all"><span className="font-medium">Path:</span> <code>{webhookSetup.path}</code></p>
          <p className="mt-1 break-all"><span className="font-medium">Secret:</span> <code>{webhookSetup.secret}</code></p>
          <p className="mt-2 text-xs">This endpoint accepts the normalized order format. A provider-specific webhook adapter must verify and translate native provider payloads before they are connected.</p>
        </div>
      )}

      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4">
          <h4 className="font-semibold text-gray-900">Catalog changes for review</h4>
          <p className="mt-1 text-xs text-gray-500">New and updated menu items, prices, availability, and photos appear here before channel sync.</p>
        </div>
        {reviewsError ? <ErrorBanner error={reviewsError} onRetry={refreshReviews} />
          : reviewsLoading ? <LoadingSpinner message="Loading review queue..." />
            : !reviews?.length ? <p className="p-5 text-sm text-gray-500">No catalog changes for this venue.</p>
              : (
                <div className="divide-y divide-gray-100">
                  {reviews.map(review => {
                    const snapshot = readSnapshot(review.snapshotJson);
                    return (
                      <div key={review.id} className="flex flex-wrap items-center justify-between gap-4 p-5">
                        <div className="min-w-56 flex-1">
                          <div className="flex flex-wrap items-center gap-2">
                            <span className="font-medium text-gray-900">{snapshot?.name ?? 'Menu item'}</span>
                            <span className="rounded bg-gray-100 px-2 py-0.5 text-xs text-gray-600">{review.providerName}</span>
                            <span className="rounded bg-blue-50 px-2 py-0.5 text-xs text-blue-700">{review.operation === 'delete' ? 'Remove' : review.status.replace('_', ' ')}</span>
                          </div>
                          <p className="mt-1 text-sm text-gray-600">
                            {snapshot?.category || 'Uncategorized'} · {typeof snapshot?.price === 'number' ? snapshot.price.toFixed(2) : 'Price unavailable'}
                            {snapshot?.isAvailable === false ? ' · Unavailable' : ''}
                          </p>
                          {review.lastError && <p role="alert" className="mt-1 text-xs text-red-700">{review.lastError}</p>}
                        </div>
                        <div className="flex gap-2">
                          {review.status === 'pending_review' && (
                            <>
                              <button type="button" className="btn-secondary" disabled={busyKey === review.id} onClick={() => void actOnReview(review, 'reject')}>Reject</button>
                              <button type="button" className="btn-primary" disabled={busyKey === review.id} onClick={() => void actOnReview(review, 'approve')}>{busyKey === review.id ? 'Syncing…' : 'Approve & sync'}</button>
                            </>
                          )}
                          {review.status === 'failed' && (
                            <button type="button" className="btn-primary" disabled={busyKey === review.id} onClick={() => void actOnReview(review, 'retry')}>{busyKey === review.id ? 'Retrying…' : 'Retry sync'}</button>
                          )}
                          {review.status === 'synced' && <span className="text-xs text-green-700">Synced {review.syncedAt ? new Date(review.syncedAt).toLocaleString() : ''}</span>}
                          {review.status === 'syncing' && <span className="text-xs text-amber-700">Sync in progress</span>}
                          {review.status === 'queued' && <span className="text-xs text-amber-700">Queued for background sync</span>}
                          {review.status === 'rejected' && <span className="text-xs text-gray-500">Rejected</span>}
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}
      </div>

      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4">
          <h4 className="font-semibold text-gray-900">Incoming channel orders</h4>
          <p className="mt-1 text-xs text-gray-500">Accepted normalized orders are imported through the local order and inventory transaction.</p>
        </div>
        {inboundOrdersError ? <ErrorBanner error={inboundOrdersError} onRetry={refreshInboundOrders} />
          : inboundOrdersLoading ? <LoadingSpinner message="Loading incoming orders..." />
            : !inboundOrders?.length ? <p className="p-5 text-sm text-gray-500">No incoming channel orders.</p>
              : (
                <div className="divide-y divide-gray-100">
                  {inboundOrders.map(order => (
                    <div key={order.id} className="flex flex-wrap items-center justify-between gap-4 p-5">
                      <div className="min-w-56 flex-1">
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="font-medium text-gray-900">Order {order.externalOrderId}</span>
                          <span className="rounded bg-gray-100 px-2 py-0.5 text-xs text-gray-600">{order.provider}</span>
                          <span className={`rounded px-2 py-0.5 text-xs ${order.status === 'imported' ? 'bg-green-50 text-green-700' : order.status === 'failed' ? 'bg-red-50 text-red-700' : 'bg-amber-50 text-amber-700'}`}>{order.status}</span>
                        </div>
                        {order.localOrderId && <p className="mt-1 text-xs text-gray-500">Local order: {order.localOrderId}</p>}
                        {order.lastError && <p role="alert" className="mt-1 text-xs text-red-700">{order.lastError}</p>}
                      </div>
                      {order.status === 'failed' && (
                        <button type="button" className="btn-primary" disabled={busyKey === order.id} onClick={() => void retryInboundOrder(order)}>
                          {busyKey === order.id ? 'Queuing…' : 'Retry import'}
                        </button>
                      )}
                    </div>
                  ))}
                </div>
              )}
      </div>
    </section>
  );
}
