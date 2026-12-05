import { confirmAction } from '../../components/shared';
import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { apiKeysApi, financeApi, notificationTemplatesApi, paymentsApi, tenantPaymentAccountsApi, venuesApi, webhooksApi } from '../../lib/services';
import type {
  ApiKeyDto,
  FinanceAccountDto,
  NotificationTemplateDto,
  TenantPaymentAccountDto,
  TenantPaymentBeneficiaryDto,
  TenantPaymentPayoutDto,
  TenantPaymentSettlementDto,
  TenantPaymentTransferDto,
  VenueDto,
  WebhookDeliveryAttemptDto,
  WebhookSubscriptionDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';
import { ModuleAccessNotice, ModuleGate } from '../../components/entitlements/ModuleGate';
import { StorefrontChannelsPanel } from './StorefrontChannelsPanel';

type IntegrationTab = 'api-keys' | 'webhooks' | 'templates' | 'sales-channels';
type ApiRole = 'Owner' | 'Manager' | 'Staff';
type NotificationChannel = 'Email' | 'Push' | 'InApp';

const formatDate = (value: string | null) => value ? new Date(value).toLocaleString() : '—';
const inputClass = 'input-field';
const buttonClass = 'btn-primary disabled:opacity-50';
const secondaryButtonClass = 'btn-secondary disabled:opacity-50';

function IntegrationError({ error, onRetry }: { error: string; onRetry?: () => void }) {
  const moduleAccessMatch = error.match(/^Module not included in your subscription(?: \[([^\]]+)\])?$/);
  if (moduleAccessMatch)
    return <ModuleAccessNotice moduleKey={moduleAccessMatch[1] ?? 'integrations_api_webhooks'} />;
  if (onRetry) return <ErrorBanner error={error} onRetry={onRetry} />;
  return <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</p>;
}

export function IntegrationsPage() {
  const { user } = useAuth();
  const [tab, setTab] = useState<IntegrationTab>(user?.role === 'Owner' ? 'api-keys' : 'webhooks');

  if (!user || (user.role !== 'Owner' && user.role !== 'Manager')) {
    return <div className="card p-6 text-sm text-gray-600">Owner or Manager access is required to manage integrations.</div>;
  }

  const tabs: { id: IntegrationTab; label: string }[] = [
    ...(user.role === 'Owner' ? [{ id: 'api-keys' as const, label: 'API keys' }] : []),
    { id: 'webhooks', label: 'Webhooks' },
    { id: 'templates', label: 'Notification templates' },
    { id: 'sales-channels', label: 'Sales channels' },
  ];

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-2xl font-bold text-gray-900">Integrations &amp; operations</h2>
        <p className="mt-1 text-sm text-gray-600">Manage service credentials, event delivery, customer messages, collections, payouts, and reconciliation.</p>
      </header>

      <div className="workspace-tabs" role="tablist" aria-label="Integration settings">
        {tabs.map((item, index) => (
          <button
            key={item.id}
            id={`integration-tab-${item.id}`}
            type="button"
            role="tab"
            aria-selected={tab === item.id}
            aria-controls="integration-tabpanel"
            tabIndex={tab === item.id ? 0 : -1}
            onClick={() => setTab(item.id)}
            onKeyDown={event => {
              const nextIndex = event.key === 'ArrowRight' ? (index + 1) % tabs.length
                : event.key === 'ArrowLeft' ? (index - 1 + tabs.length) % tabs.length
                  : event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : -1;
              if (nextIndex < 0) return;
              event.preventDefault();
              const nextTab = tabs[nextIndex];
              if (!nextTab) return;
              setTab(nextTab.id);
              document.getElementById(`integration-tab-${nextTab.id}`)?.focus();
            }}
            className="workspace-tab"
          >
            {item.label}
          </button>
        ))}
      </div>

      <div id="integration-tabpanel" role="tabpanel" aria-labelledby={`integration-tab-${tab}`} tabIndex={0} className="min-w-0">
        {tab === 'api-keys' && user.role === 'Owner' && <ModuleGate moduleKey="integrations_api_webhooks"><ApiKeysPanel /></ModuleGate>}
        {tab === 'webhooks' && <ModuleGate moduleKey="integrations_api_webhooks"><WebhooksPanel /></ModuleGate>}
        {tab === 'templates' && <ModuleGate moduleKey="notifications_templates"><NotificationTemplatesPanel /></ModuleGate>}
        {tab === 'sales-channels' && <ModuleGate moduleKey="storefront_online_ordering"><ModuleGate moduleKey="storefront_channel_sync"><StorefrontChannelsPanel /></ModuleGate></ModuleGate>}
      </div>
    </div>
  );
}

export function TenantTransactionsPage() {
  return <PaymentAccountsPanel />;
}

function ApiKeysPanel() {
  const { data: keys, loading, error, refresh } = useApi(() => apiKeysApi.list());
  const [name, setName] = useState('');
  const [role, setRole] = useState<ApiRole>('Staff');
  const [expiresAt, setExpiresAt] = useState('');
  const [createdKey, setCreatedKey] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [actionError, setActionError] = useState('');

  const createKey = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setMessage('');
    setActionError('');
    try {
      const result = await apiKeysApi.create({
        name: name.trim(),
        role,
        expiresAt: expiresAt ? new Date(expiresAt).toISOString() : null,
      });
      setCreatedKey(result.key);
      setName('');
      setExpiresAt('');
      setMessage('Key created. Copy it now; it will not be shown again.');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not create API key.');
    } finally {
      setBusy(false);
    }
  };

  const revoke = async (key: ApiKeyDto) => {
    if (!await confirmAction(`Revoke "${key.name}"? Applications using it will lose access immediately.`)) return;
    setBusy(true);
    setActionError('');
    try {
      await apiKeysApi.revoke(key.id);
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not revoke API key.');
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading API keys..." />;

  return (
    <section className="space-y-5">
      {error && <IntegrationError error={error} onRetry={refresh} />}
      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        API keys authenticate with the role selected below. Owner keys grant full tenant access. Store keys in a secure secret manager and never paste them into source code.
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <IntegrationError error={actionError} />}
      {createdKey && (
        <div className="card space-y-3 border-2 border-green-300 p-4">
          <div className="flex items-start justify-between gap-4">
            <div>
              <h3 className="font-semibold text-gray-900">Copy your new API key</h3>
              <p className="text-sm text-gray-600">This one-time value cannot be retrieved after you leave this screen.</p>
            </div>
            <button type="button" className="btn-ghost" onClick={() => setCreatedKey(null)}>Dismiss</button>
          </div>
          <input aria-label="New API key" readOnly value={createdKey} className={`${inputClass} font-mono`} onFocus={event => event.currentTarget.select()} />
        </div>
      )}

      <form onSubmit={createKey} className="card grid gap-4 p-5 md:grid-cols-4 md:items-end">
        <label className="text-sm font-medium text-gray-700">
          Key name
          <input className={`${inputClass} mt-1`} required maxLength={100} value={name} onChange={event => setName(event.target.value)} placeholder="Night audit integration" />
        </label>
        <label className="text-sm font-medium text-gray-700">
          Access role
          <select className={`${inputClass} mt-1`} value={role} onChange={event => setRole(event.target.value as ApiRole)}>
            <option value="Staff">Staff</option>
            <option value="Manager">Manager</option>
            <option value="Owner">Owner</option>
          </select>
        </label>
        <label className="text-sm font-medium text-gray-700">
          Expiration (optional)
          <input type="datetime-local" className={`${inputClass} mt-1`} value={expiresAt} onChange={event => setExpiresAt(event.target.value)} />
        </label>
        <button className={buttonClass} disabled={busy || !name.trim()}>{busy ? 'Creating…' : 'Create API key'}</button>
      </form>

      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">Issued keys</h3></div>
        {!keys?.length ? <p className="p-5 text-sm text-gray-500">No API keys have been issued.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Name</th><th className="px-5 py-3">Role</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Last used</th><th className="px-5 py-3">Expires</th><th className="px-5 py-3">Action</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {keys.map(key => (
                  <tr key={key.id}>
                    <td className="px-5 py-3 font-medium text-gray-900">{key.name}</td>
                    <td className="px-5 py-3">{key.role}</td>
                    <td className="px-5 py-3">{key.isActive ? 'Active' : 'Revoked'}</td>
                    <td className="px-5 py-3">{formatDate(key.lastUsedAt)}</td>
                    <td className="px-5 py-3">{formatDate(key.expiresAt)}</td>
                    <td className="px-5 py-3">{key.isActive && <button type="button" className="text-red-700 hover:underline" disabled={busy} onClick={() => revoke(key)}>Revoke</button>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </section>
  );
}

function WebhooksPanel() {
  const { data: webhooks, loading, error, refresh } = useApi(() => webhooksApi.list());
  const [url, setUrl] = useState('');
  const [eventTypes, setEventTypes] = useState('');
  const [createdSecret, setCreatedSecret] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState('');
  const [deliveryPageNumber, setDeliveryPageNumber] = useState(1);
  const [expandedDeliveryId, setExpandedDeliveryId] = useState('');
  const [busyId, setBusyId] = useState('');
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');
  const {
    data: deliveryPage,
    loading: deliveriesLoading,
    error: deliveriesError,
    refresh: refreshDeliveries,
  } = useApi(
    () => selectedId
      ? webhooksApi.deliveries(selectedId, deliveryPageNumber)
      : Promise.resolve({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 }),
    [selectedId, deliveryPageNumber],
    !!selectedId,
  );

  const createWebhook = async (event: FormEvent) => {
    event.preventDefault();
    setActionError('');
    setMessage('');
    try {
      const result = await webhooksApi.create({ url: url.trim(), eventTypes: eventTypes.trim() });
      setCreatedSecret(result.secret);
      setUrl('');
      setEventTypes('');
      setMessage('Webhook created. Copy the signing secret now; it is shown only once.');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not create webhook.');
    }
  };

  const toggleWebhook = async (webhook: WebhookSubscriptionDto) => {
    setBusyId(webhook.id);
    setActionError('');
    try {
      await webhooksApi.update(webhook.id, { isActive: !webhook.isActive });
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not update webhook.');
    } finally {
      setBusyId('');
    }
  };

  const deleteWebhook = async (webhook: WebhookSubscriptionDto) => {
    if (!await confirmAction(`Delete the webhook for ${webhook.url}? Delivery history will also be removed.`)) return;
    setBusyId(webhook.id);
    setActionError('');
    try {
      await webhooksApi.delete(webhook.id);
      if (selectedId === webhook.id) setSelectedId('');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not delete webhook.');
    } finally {
      setBusyId('');
    }
  };

  if (loading) return <LoadingSpinner message="Loading webhooks..." />;

  return (
    <section className="space-y-5">
      {error && <IntegrationError error={error} onRetry={refresh} />}
      <p className="text-sm text-gray-600">Register an HTTPS endpoint to receive hospitality events. Use <code>*</code> for all events or provide comma-separated event names. Delivery attempts are visible below.</p>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <IntegrationError error={actionError} />}
      {createdSecret && (
        <div className="card space-y-3 border-2 border-green-300 p-4">
          <div className="flex items-start justify-between gap-4">
            <div><h3 className="font-semibold">Copy the webhook signing secret</h3><p className="text-sm text-gray-600">The secret is not returned again after this screen is dismissed.</p></div>
            <button type="button" className="btn-ghost" onClick={() => setCreatedSecret(null)}>Dismiss</button>
          </div>
          <input aria-label="Webhook signing secret" readOnly value={createdSecret} className={`${inputClass} font-mono`} onFocus={event => event.currentTarget.select()} />
        </div>
      )}
      <form onSubmit={createWebhook} className="card grid gap-4 p-5 md:grid-cols-3 md:items-end">
        <label className="text-sm font-medium text-gray-700">
          Endpoint URL
          <input type="url" required className={`${inputClass} mt-1`} value={url} onChange={event => setUrl(event.target.value)} placeholder="https://example.com/webhooks/hospitality" />
        </label>
        <label className="text-sm font-medium text-gray-700">
          Event types
          <input required className={`${inputClass} mt-1`} value={eventTypes} onChange={event => setEventTypes(event.target.value)} placeholder="* or comma-separated event names" />
        </label>
        <button className={buttonClass} disabled={!url.trim() || !eventTypes.trim()}>Add webhook</button>
      </form>

      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">Webhook subscriptions</h3></div>
        {!webhooks?.length ? <p className="p-5 text-sm text-gray-500">No webhook endpoints configured.</p> : (
          <div className="divide-y divide-gray-100">
            {webhooks.map(webhook => (
              <div key={webhook.id} className="flex flex-wrap items-center gap-3 p-4">
                <div className="min-w-0 flex-1">
                  <p className="break-all font-medium text-gray-900">{webhook.url}</p>
                  <p className="mt-1 text-xs text-gray-500">Events: {webhook.eventTypes} · Updated {formatDate(webhook.updatedAt)}</p>
                </div>
                <span className={`rounded-full px-2.5 py-1 text-xs font-medium ${webhook.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-600'}`}>{webhook.isActive ? 'Active' : 'Paused'}</span>
                <button type="button" className="text-sm text-brand-700 hover:underline" onClick={() => { setSelectedId(selectedId === webhook.id ? '' : webhook.id); setDeliveryPageNumber(1); }}>
                  {selectedId === webhook.id ? 'Hide deliveries' : 'View deliveries'}
                </button>
                <button type="button" className="text-sm text-gray-700 hover:underline" disabled={busyId === webhook.id} onClick={() => toggleWebhook(webhook)}>{webhook.isActive ? 'Pause' : 'Resume'}</button>
                <button type="button" className="text-sm text-red-700 hover:underline" disabled={busyId === webhook.id} onClick={() => deleteWebhook(webhook)}>Delete</button>
              </div>
            ))}
          </div>
        )}
      </div>

      {selectedId && (
        <div className="card overflow-hidden">
          <div className="flex items-center justify-between border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">Recent delivery attempts</h3><button type="button" className="text-sm text-brand-700 hover:underline" onClick={refreshDeliveries}>Refresh</button></div>
          {deliveriesLoading ? <LoadingSpinner message="Loading delivery history..." /> : deliveriesError ? <IntegrationError error={deliveriesError} onRetry={refreshDeliveries} /> : !deliveryPage?.items.length ? <p className="p-5 text-sm text-gray-500">No delivery attempts recorded.</p> : (
            <>
              <p className="px-5 pt-4 text-xs text-gray-500">Inspection-only: request/response snapshots are redacted and truncated. Signatures are never stored. Replay is not enabled.</p>
              <div className="overflow-x-auto">
                <table className="min-w-full text-left text-sm">
                  <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Event</th><th className="px-5 py-3">Result</th><th className="px-5 py-3">HTTP</th><th className="px-5 py-3">Duration</th><th className="px-5 py-3">Attempted</th><th className="px-5 py-3">Inspect</th></tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {deliveryPage.items.map((attempt: WebhookDeliveryAttemptDto) => (
                      <>
                        <tr key={attempt.id}>
                          <td className="px-5 py-3 font-mono text-xs">{attempt.eventType}</td>
                          <td className="px-5 py-3">{attempt.success ? 'Delivered' : 'Failed'}</td>
                          <td className="px-5 py-3">{attempt.responseStatusCode ?? '—'}</td>
                          <td className="px-5 py-3">{attempt.durationMs != null ? `${attempt.durationMs} ms` : '—'}</td>
                          <td className="px-5 py-3">{formatDate(attempt.attemptedAt)}</td>
                          <td className="px-5 py-3"><button type="button" className="text-sm text-brand-700 hover:underline" onClick={() => setExpandedDeliveryId(expandedDeliveryId === attempt.id ? '' : attempt.id)}>{expandedDeliveryId === attempt.id ? 'Hide' : 'Inspect'}</button></td>
                        </tr>
                        {expandedDeliveryId === attempt.id && (
                          <tr key={`${attempt.id}-detail`}>
                            <td colSpan={6} className="bg-gray-50 px-5 py-4">
                              <div className="grid gap-3 md:grid-cols-2">
                                <div><p className="text-xs font-semibold uppercase text-gray-500">Error</p><pre className="mt-1 whitespace-pre-wrap break-all rounded-sm bg-white p-3 text-xs text-red-700">{attempt.error || '—'}</pre></div>
                                <div><p className="text-xs font-semibold uppercase text-gray-500">Request headers (redacted)</p><pre className="mt-1 whitespace-pre-wrap break-all rounded-sm bg-white p-3 text-xs">{attempt.requestHeadersJson || '—'}</pre></div>
                                <div><p className="text-xs font-semibold uppercase text-gray-500">Request body snapshot</p><pre className="mt-1 max-h-48 overflow-auto whitespace-pre-wrap break-all rounded-sm bg-white p-3 text-xs">{attempt.requestBodySnippet || '—'}</pre></div>
                                <div><p className="text-xs font-semibold uppercase text-gray-500">Response body snippet</p><pre className="mt-1 max-h-48 overflow-auto whitespace-pre-wrap break-all rounded-sm bg-white p-3 text-xs">{attempt.responseBodySnippet || '—'}</pre></div>
                              </div>
                            </td>
                          </tr>
                        )}
                      </>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="flex items-center justify-between border-t border-gray-100 px-5 py-3 text-sm text-gray-500">
                <span>Page {deliveryPage.page} of {Math.max(deliveryPage.totalPages, 1)}</span>
                <div className="flex gap-2">
                  <button type="button" className={secondaryButtonClass} disabled={deliveryPage.page <= 1} onClick={() => setDeliveryPageNumber(value => value - 1)}>Previous</button>
                  <button type="button" className={secondaryButtonClass} disabled={deliveryPage.page >= deliveryPage.totalPages} onClick={() => setDeliveryPageNumber(value => value + 1)}>Next</button>
                </div>
              </div>
            </>
          )}
        </div>
      )}
    </section>
  );
}

function NotificationTemplatesPanel() {
  const { data: templates, loading, error, refresh } = useApi(() => notificationTemplatesApi.listEffective());
  const [selected, setSelected] = useState<NotificationTemplateDto | null>(null);
  const [form, setForm] = useState({
    templateKey: '',
    channel: 'Email' as NotificationChannel,
    locale: 'en',
    subjectTemplate: '',
    bodyTemplate: '',
    category: '',
  });
  const [sampleJson, setSampleJson] = useState('{"customerName":"Alex","orderNumber":"1001"}');
  const [preview, setPreview] = useState<{ subject: string | null; body: string } | null>(null);
  const [history, setHistory] = useState<NotificationTemplateDto[] | null>(null);
  const [testRecipient, setTestRecipient] = useState('');
  const [testResult, setTestResult] = useState<{ channel: string; recipient: string; delivered: boolean; warnings: string[] } | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [actionError, setActionError] = useState('');

  const edit = (template: NotificationTemplateDto) => {
    setSelected(template);
    setForm({
      templateKey: template.templateKey,
      channel: template.channel,
      locale: template.locale,
      subjectTemplate: template.subjectTemplate ?? '',
      bodyTemplate: template.bodyTemplate,
      category: template.category,
    });
    setPreview(null);
    setHistory(null);
    setTestRecipient('');
    setTestResult(null);
    setMessage('');
    setActionError('');
  };

  const startNew = () => {
    setSelected(null);
    setForm({ templateKey: '', channel: 'Email', locale: 'en', subjectTemplate: '', bodyTemplate: '', category: '' });
    setPreview(null);
    setHistory(null);
    setTestRecipient('');
    setTestResult(null);
    setMessage('');
    setActionError('');
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await notificationTemplatesApi.save({
        ...form,
        templateKey: form.templateKey.trim(),
        locale: form.locale.trim(),
        category: form.category.trim(),
        subjectTemplate: form.channel === 'Email' ? form.subjectTemplate : undefined,
      });
      const versions = await notificationTemplatesApi.history(form.templateKey.trim(), form.channel, form.locale.trim());
      const savedVersion = versions.find(version => version.id === result.templateId) ?? null;
      if (savedVersion) setSelected(savedVersion);
      await refresh();
      setMessage(`Saved as a new template version (${result.templateId}).`);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not save notification template.');
    } finally {
      setBusy(false);
    }
  };

  const runPreview = async () => {
    if (!selected) {
      setActionError('Save the template first, then select its current version to preview.');
      return;
    }
    setBusy(true);
    setActionError('');
    setTestResult(null);
    try {
      const sampleData = JSON.parse(sampleJson) as Record<string, string>;
      if (!sampleData || Array.isArray(sampleData) || typeof sampleData !== 'object'
        || Object.values(sampleData).some(value => typeof value !== 'string')) {
        throw new Error('Sample data must be a JSON object with string values.');
      }
      setPreview(await notificationTemplatesApi.preview(selected.id, sampleData));
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not preview template.');
    } finally {
      setBusy(false);
    }
  };

  const sendTest = async () => {
    if (!selected) {
      setActionError('Save the template first, then select its current version to send a test.');
      return;
    }
    setBusy(true);
    setActionError('');
    setMessage('');
    setTestResult(null);
    try {
      const sampleData = JSON.parse(sampleJson) as Record<string, string>;
      if (!sampleData || Array.isArray(sampleData) || typeof sampleData !== 'object'
        || Object.values(sampleData).some(value => typeof value !== 'string')) {
        throw new Error('Sample data must be a JSON object with string values.');
      }
      const recipient = testRecipient.trim();
      const result = await notificationTemplatesApi.sendTest(selected.id, sampleData, recipient || undefined);
      setTestResult({
        channel: result.channel,
        recipient: result.recipient,
        delivered: result.delivered,
        warnings: result.warnings ?? [],
      });
      setMessage(result.message ?? `Test ${result.channel} notification sent${result.recipient ? ` to ${result.recipient}` : ''}.`);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not send test notification.');
    } finally {
      setBusy(false);
    }
  };

  const loadHistory = async () => {
    if (!selected) return;
    setBusy(true);
    setActionError('');
    try {
      setHistory(await notificationTemplatesApi.history(selected.templateKey, selected.channel, selected.locale));
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not load template history.');
    } finally {
      setBusy(false);
    }
  };

  const removeOverride = async () => {
    if (!selected || !selected.isTenantOverride) return;
    if (!await confirmAction(`Remove the tenant override for ${selected.templateKey}? The platform default will be used.`)) return;
    setBusy(true);
    setActionError('');
    try {
      await notificationTemplatesApi.removeOverride(selected.templateKey, selected.channel, selected.locale);
      setSelected(null);
      setHistory(null);
      setPreview(null);
      setMessage('Tenant override removed. The platform default is active again.');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not remove template override.');
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading notification templates..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="grid gap-5 xl:grid-cols-[minmax(0,1.1fr)_minmax(360px,0.9fr)]">
      <section className="card overflow-hidden">
        <div className="flex items-center justify-between border-b border-gray-200 px-5 py-4">
          <div>
            <h3 className="font-semibold">Effective templates</h3>
            <p className="text-xs text-gray-500">Tenant overrides supersede platform defaults. Owner/Manager can preview, send test, version, and override templates; platform defaults remain read-only.</p>
          </div>
          <button type="button" className={secondaryButtonClass} onClick={startNew}>New override</button>
        </div>
        {!templates?.length ? <p className="p-5 text-sm text-gray-500">No templates are available.</p> : (
          <div className="divide-y divide-gray-100">
            {templates.map(template => (
              <button
                type="button"
                key={template.id}
                onClick={() => edit(template)}
                className={`block w-full px-5 py-4 text-left hover:bg-gray-50 ${selected?.id === template.id ? 'bg-brand-50' : ''}`}
              >
                <span className="flex flex-wrap items-center justify-between gap-2">
                  <span className="font-medium text-gray-900">{template.templateKey}</span>
                  <span className={`rounded-full px-2 py-0.5 text-xs ${template.isTenantOverride ? 'bg-indigo-100 text-indigo-700' : 'bg-gray-100 text-gray-600'}`}>{template.isTenantOverride ? 'Tenant override' : 'Platform default'}</span>
                </span>
                <span className="mt-1 block text-xs text-gray-500">{template.channel} · {template.locale} · v{template.version} · {template.category}</span>
              </button>
            ))}
          </div>
        )}
      </section>

      <section className="card p-5">
        <h3 className="font-semibold">{selected ? `Edit ${selected.templateKey}` : 'Create a tenant override'}</h3>
        <p className="mb-4 mt-1 text-xs text-gray-500">Saving creates an immutable new version; platform defaults remain read-only.</p>
        {message && <p role="status" className="mb-3 rounded-sm bg-green-50 p-2 text-sm text-green-800">{message}</p>}
        {actionError && <p role="alert" className="mb-3 rounded-sm bg-red-50 p-2 text-sm text-red-700">{actionError}</p>}
        <form className="space-y-3" onSubmit={save}>
          <label className="block text-sm font-medium text-gray-700">Template key<input className={`${inputClass} mt-1`} required maxLength={100} value={form.templateKey} onChange={event => setForm(current => ({ ...current, templateKey: event.target.value }))} /></label>
          <div className="grid grid-cols-2 gap-3">
            <label className="block text-sm font-medium text-gray-700">Channel<select className={`${inputClass} mt-1`} value={form.channel} onChange={event => setForm(current => ({ ...current, channel: event.target.value as NotificationChannel }))}><option>Email</option><option>Push</option><option>InApp</option></select></label>
            <label className="block text-sm font-medium text-gray-700">Locale<input className={`${inputClass} mt-1`} required maxLength={16} value={form.locale} onChange={event => setForm(current => ({ ...current, locale: event.target.value }))} /></label>
          </div>
          <label className="block text-sm font-medium text-gray-700">Category<input className={`${inputClass} mt-1`} required maxLength={100} value={form.category} onChange={event => setForm(current => ({ ...current, category: event.target.value }))} /></label>
          {form.channel === 'Email' && <label className="block text-sm font-medium text-gray-700">Subject template<input className={`${inputClass} mt-1`} required maxLength={500} value={form.subjectTemplate} onChange={event => setForm(current => ({ ...current, subjectTemplate: event.target.value }))} /></label>}
          <label className="block text-sm font-medium text-gray-700">Message template<textarea className={`${inputClass} mt-1 font-mono text-xs`} required rows={7} maxLength={10000} value={form.bodyTemplate} onChange={event => setForm(current => ({ ...current, bodyTemplate: event.target.value }))} /></label>
          {selected?.tokens.length ? <p className="text-xs text-gray-500">Available tokens: {selected.tokens.map(token => `{{${token}}}`).join(', ')}</p> : null}
          <div className="flex flex-wrap gap-2">
            <button className={buttonClass} disabled={busy || !form.templateKey.trim() || !form.bodyTemplate.trim()}>{busy ? 'Saving…' : 'Save new version'}</button>
            {selected && <button type="button" className={secondaryButtonClass} disabled={busy} onClick={runPreview}>Preview</button>}
            {selected && <button type="button" className={secondaryButtonClass} disabled={busy} onClick={sendTest}>Send test</button>}
            {selected && <button type="button" className={secondaryButtonClass} disabled={busy} onClick={loadHistory}>Version history</button>}
            {selected?.isTenantOverride && <button type="button" className="rounded-lg px-3 py-2 text-sm font-medium text-red-700 hover:bg-red-50 disabled:opacity-50" disabled={busy} onClick={removeOverride}>Revert to default</button>}
          </div>
        </form>
        {selected && (
          <div className="mt-5 space-y-3">
            <label className="block text-sm font-medium text-gray-700">
              Preview/sample data (JSON string values)
              <textarea className={`${inputClass} mt-1 font-mono text-xs`} rows={3} value={sampleJson} onChange={event => setSampleJson(event.target.value)} />
            </label>
            <label className="block text-sm font-medium text-gray-700">
              Test recipient
              <input
                className={`${inputClass} mt-1`}
                value={testRecipient}
                onChange={event => setTestRecipient(event.target.value)}
                placeholder={selected.channel === 'Email' ? 'recipient@example.com' : selected.channel === 'Push' ? 'User ID (optional, defaults to you)' : 'User ID (optional, defaults to you)'}
              />
              <span className="mt-1 block text-xs text-gray-500">
                {selected.channel === 'Email'
                  ? 'Required: recipient email address. Uses the configured tenant email sender.'
                  : selected.channel === 'Push'
                    ? 'Push recipient must be a valid user ID in this tenant; leave blank to target your own active device tokens.'
                    : 'In-app recipient must be a valid user ID in this tenant; leave blank to create the notification for yourself.'}
              </span>
            </label>
          </div>
        )}
        {preview && <div className="mt-4 rounded-lg border border-blue-200 bg-blue-50 p-4"><h4 className="font-semibold text-blue-900">Rendered preview</h4>{preview.subject && <p className="mt-2 text-sm font-medium">{preview.subject}</p>}<p className="mt-2 whitespace-pre-wrap text-sm">{preview.body}</p></div>}
        {testResult && (
          <div className="mt-4 rounded-lg border border-emerald-200 bg-emerald-50 p-4">
            <h4 className="font-semibold text-emerald-900">Test delivery result</h4>
            <p className="mt-1 text-sm text-emerald-900">Channel: {testResult.channel} · Recipient: {testResult.recipient || '—'} · Delivered: {testResult.delivered ? 'Yes' : 'No'}</p>
            {testResult.warnings?.length ? <ul className="mt-2 list-disc pl-5 text-sm text-emerald-900">{testResult.warnings.map((warning, index) => <li key={index}>{warning}</li>)}</ul> : null}
          </div>
        )}
        {history && <div className="mt-4 space-y-2 border-t border-gray-200 pt-4"><h4 className="font-semibold">Tenant version history</h4>{history.length ? history.map(version => <div key={version.id} className="flex justify-between gap-3 text-xs text-gray-600"><span>v{version.version}{version.isCurrent ? ' · current' : ''}</span><span>{formatDate(version.updatedAt)}</span></div>) : <p className="text-sm text-gray-500">No tenant override history exists.</p>}</div>}
      </section>
    </div>
  );
}

function PaymentAccountsPanel() {
  const { data: account, loading, error, refresh } = useApi(() => tenantPaymentAccountsApi.get());
  const { data: collections, loading: collectionsLoading, error: collectionsError, refresh: refreshCollections } =
    useApi(() => paymentsApi.list());
  const { data: transfers, loading: transfersLoading, error: transfersError, refresh: refreshTransfers } =
    useApi(() => tenantPaymentAccountsApi.transfers());
  const { data: partners, loading: partnersLoading } =
    useApi(() => tenantPaymentAccountsApi.payoutPartners());
  const { data: beneficiaries, loading: beneficiariesLoading, error: beneficiariesError, refresh: refreshBeneficiaries } =
    useApi(() => tenantPaymentAccountsApi.beneficiaries());
  const { data: payouts, loading: payoutsLoading, error: payoutsError, refresh: refreshPayouts } =
    useApi(() => tenantPaymentAccountsApi.payouts());
  const { data: settlements, loading: settlementsLoading, error: settlementsError, refresh: refreshSettlements } =
    useApi(() => tenantPaymentAccountsApi.settlements());
  const { data: venues, loading: venuesLoading, error: venuesError } =
    useApi(() => venuesApi.list());
  const { data: accountingMapping, error: accountingMappingError, refresh: refreshAccountingMapping } =
    useApi(() => tenantPaymentAccountsApi.accountingMapping());
  const { data: mealAccountingMapping, error: mealAccountingMappingError, refresh: refreshMealAccountingMapping } =
    useApi(() => tenantPaymentAccountsApi.mealBookingAccountingMapping());
  const { data: financeAccounts, loading: financeAccountsLoading } =
    useApi(() => financeApi.accounts());
  const shownAccount: TenantPaymentAccountDto | null = account ?? null;
  const [amount, setAmount] = useState('');
  const [payoutAmount, setPayoutAmount] = useState('');
  const [payoutNarration, setPayoutNarration] = useState('');
  const [payoutIdempotencyKey, setPayoutIdempotencyKey] = useState('');
  const [payoutVenueId, setPayoutVenueId] = useState('');
  const [beneficiaryId, setBeneficiaryId] = useState('');
  const [editingBeneficiaryId, setEditingBeneficiaryId] = useState<string | null>(null);
  const [beneficiaryCategory, setBeneficiaryCategory] = useState('supplier');
  const [customBeneficiaryCategory, setCustomBeneficiaryCategory] = useState('');
  const [beneficiaryLabel, setBeneficiaryLabel] = useState('');
  const [beneficiaryAccountType, setBeneficiaryAccountType] = useState<'bank' | 'momo'>('momo');
  const [beneficiaryPartnerCode, setBeneficiaryPartnerCode] = useState('');
  const [beneficiaryAccountName, setBeneficiaryAccountName] = useState('');
  const [beneficiaryAccountNumber, setBeneficiaryAccountNumber] = useState('');
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');
  const [mappingForm, setMappingForm] = useState({
    collectionAssetAccountId: '',
    collectionCounterAccountId: '',
    payoutAssetAccountId: '',
    payoutCounterAccountId: '',
    refundAccountId: '',
    providerFeeExpenseAccountId: '',
    salesRevenueAccountId: '',
    salesTaxLiabilityAccountId: '',
    tipsPayableAccountId: '',
    salesDiscountAccountId: '',
    inventoryAssetAccountId: '',
    costOfGoodsSoldAccountId: '',
    cashTenderAccountId: '',
    bankTenderAccountId: '',
    reservationDepositLiabilityAccountId: '',
    giftCardLiabilityAccountId: '',
  });
  const [mealMappingForm, setMealMappingForm] = useState({
    collectionAccountId: '',
    prepaidLiabilityAccountId: '',
    receivableAccountId: '',
    mealRevenueAccountId: '',
  });
  const [mappingBusy, setMappingBusy] = useState(false);
  const nonSalaryBeneficiaries = beneficiaries?.filter(item => item.category.toLowerCase() !== 'salary') ?? [];
  const activeBeneficiaries = nonSalaryBeneficiaries.filter(item => item.isActive);
  const manualPayoutAvailable = activeBeneficiaries.length > 0;

  useEffect(() => {
    if (!accountingMapping) return;
    setMappingForm({
      collectionAssetAccountId: accountingMapping.collectionAssetAccountId,
      collectionCounterAccountId: accountingMapping.collectionCounterAccountId,
      payoutAssetAccountId: accountingMapping.payoutAssetAccountId,
      payoutCounterAccountId: accountingMapping.payoutCounterAccountId,
      refundAccountId: accountingMapping.refundAccountId,
      providerFeeExpenseAccountId: accountingMapping.providerFeeExpenseAccountId,
      salesRevenueAccountId: accountingMapping.salesRevenueAccountId ?? '',
      salesTaxLiabilityAccountId: accountingMapping.salesTaxLiabilityAccountId ?? '',
      tipsPayableAccountId: accountingMapping.tipsPayableAccountId ?? '',
      salesDiscountAccountId: accountingMapping.salesDiscountAccountId ?? '',
      inventoryAssetAccountId: accountingMapping.inventoryAssetAccountId ?? '',
      costOfGoodsSoldAccountId: accountingMapping.costOfGoodsSoldAccountId ?? '',
      cashTenderAccountId: accountingMapping.cashTenderAccountId ?? '',
      bankTenderAccountId: accountingMapping.bankTenderAccountId ?? '',
      reservationDepositLiabilityAccountId: accountingMapping.reservationDepositLiabilityAccountId ?? '',
      giftCardLiabilityAccountId: accountingMapping.giftCardLiabilityAccountId ?? '',
    });
  }, [accountingMapping]);

  useEffect(() => {
    if (!mealAccountingMapping) return;
    setMealMappingForm({
      collectionAccountId: mealAccountingMapping.collectionAccountId ?? '',
      prepaidLiabilityAccountId: mealAccountingMapping.prepaidLiabilityAccountId ?? '',
      receivableAccountId: mealAccountingMapping.receivableAccountId ?? '',
      mealRevenueAccountId: mealAccountingMapping.mealRevenueAccountId ?? '',
    });
  }, [mealAccountingMapping]);

  useEffect(() => {
    const firstBeneficiary = activeBeneficiaries[0];
    if (!beneficiaryId && firstBeneficiary)
      setBeneficiaryId(firstBeneficiary.id);
  }, [activeBeneficiaries, beneficiaryId]);

  useEffect(() => {
    const timer = window.setInterval(() => {
      void Promise.all([
        refreshCollections(),
        refreshPayouts(),
        refreshTransfers(),
        refreshSettlements(),
        refresh(),
      ]);
    }, 25_000);
    return () => window.clearInterval(timer);
  }, [refresh, refreshCollections, refreshPayouts, refreshTransfers, refreshSettlements]);

  const availableBeneficiaryPartners = partners?.filter(partner =>
    partner.transType.toLowerCase() === (beneficiaryAccountType === 'bank' ? 'bank' : 'momo')) ?? [];
  const selectedBeneficiary = activeBeneficiaries.find(item => item.id === beneficiaryId) ?? null;
  const selectedPayoutVenueId = payoutVenueId || (venues?.length === 1 ? venues[0]?.id ?? '' : '');
  const mappingFields = [
    { key: 'collectionAssetAccountId', label: 'Collection clearing asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'collectionCounterAccountId', label: 'Collectibles / receivable counter-account', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' || ['Liability', 'Revenue'].includes(account.accountType) && account.normalBalance === 'Credit' },
    { key: 'payoutAssetAccountId', label: 'Payout clearing asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'payoutCounterAccountId', label: 'Payout / payable counter-account', accepts: (account: FinanceAccountDto) => account.accountType === 'Expense' && account.normalBalance === 'Debit' || account.accountType === 'Liability' && account.normalBalance === 'Credit' },
    { key: 'refundAccountId', label: 'Refund / contra-revenue account', accepts: (account: FinanceAccountDto) => account.accountType === 'Expense' && account.normalBalance === 'Debit' || account.accountType === 'Revenue' && account.normalBalance === 'Credit' },
    { key: 'providerFeeExpenseAccountId', label: 'Provider fee expense account', accepts: (account: FinanceAccountDto) => account.accountType === 'Expense' && account.normalBalance === 'Debit' },
    { key: 'salesRevenueAccountId', label: 'Order sales revenue', accepts: (account: FinanceAccountDto) => account.accountType === 'Revenue' && account.normalBalance === 'Credit' },
    { key: 'salesTaxLiabilityAccountId', label: 'Order sales tax payable', accepts: (account: FinanceAccountDto) => account.accountType === 'Liability' && account.normalBalance === 'Credit' },
    { key: 'tipsPayableAccountId', label: 'Tips payable', accepts: (account: FinanceAccountDto) => account.accountType === 'Liability' && account.normalBalance === 'Credit' },
    { key: 'salesDiscountAccountId', label: 'Order discounts (contra-revenue)', accepts: (account: FinanceAccountDto) => account.accountType === 'Revenue' && account.normalBalance === 'Credit' },
    { key: 'inventoryAssetAccountId', label: 'Inventory asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'costOfGoodsSoldAccountId', label: 'Cost of goods sold', accepts: (account: FinanceAccountDto) => account.accountType === 'Expense' && account.normalBalance === 'Debit' },
    { key: 'cashTenderAccountId', label: 'Cash tender asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'bankTenderAccountId', label: 'Bank transfer tender asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'reservationDepositLiabilityAccountId', label: 'Table reservation deposit liability', accepts: (account: FinanceAccountDto) => account.accountType === 'Liability' && account.normalBalance === 'Credit' },
    { key: 'giftCardLiabilityAccountId', label: 'Gift-card liability', accepts: (account: FinanceAccountDto) => account.accountType === 'Liability' && account.normalBalance === 'Credit' },
  ] as const;
  const mealMappingFields = [
    { key: 'collectionAccountId', label: 'Meal payment collection asset', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'prepaidLiabilityAccountId', label: 'Prepaid meal-credit liability', accepts: (account: FinanceAccountDto) => account.accountType === 'Liability' && account.normalBalance === 'Credit' },
    { key: 'receivableAccountId', label: 'Postpaid meal receivable', accepts: (account: FinanceAccountDto) => account.accountType === 'Asset' && account.normalBalance === 'Debit' },
    { key: 'mealRevenueAccountId', label: 'Meal service revenue', accepts: (account: FinanceAccountDto) => account.accountType === 'Revenue' && account.normalBalance === 'Credit' },
  ] as const;

  const sync = async () => {
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      await tenantPaymentAccountsApi.sync();
      setMessage('Balances synchronized from the payment provider.');
      await Promise.all([refresh(), refreshTransfers(), refreshPayouts(), refreshSettlements()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not synchronize provider balances.');
    } finally {
      setBusy(false);
    }
  };

  const transfer = async (event: FormEvent) => {
    event.preventDefault();
    const value = Number(amount);
    if (!Number.isFinite(value) || value <= 0) {
      setActionError('Enter an amount greater than zero.');
      return;
    }
    const currency = account?.collectionCurrency ?? '';
    if (!await confirmAction(`Transfer ${new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value)} from Collection to Payout? This submits a real provider transfer.`)) return;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantPaymentAccountsApi.transfer({
        amount: value,
        fromAccountType: 'collection',
        toAccountType: 'payout',
      });
      setAmount('');
      if (result.status.toLowerCase() === 'completed') {
        setMessage('Transfer completed.');
      } else {
        setActionError(`Transfer ${result.status}: ${result.failureReason || 'the provider did not complete the transfer.'}`);
      }
      await Promise.all([refresh(), refreshTransfers(), refreshSettlements()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not transfer funds.');
    } finally {
      setBusy(false);
    }
  };

  const resetBeneficiaryForm = () => {
    setEditingBeneficiaryId(null);
    setBeneficiaryCategory('supplier');
    setCustomBeneficiaryCategory('');
    setBeneficiaryLabel('');
    setBeneficiaryAccountType('momo');
    setBeneficiaryPartnerCode('');
    setBeneficiaryAccountName('');
    setBeneficiaryAccountNumber('');
  };

  const saveBeneficiary = async (event: FormEvent) => {
    event.preventDefault();
    const category = beneficiaryCategory === 'other'
      ? customBeneficiaryCategory.trim() || 'other'
      : beneficiaryCategory;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const request = {
        category,
        label: beneficiaryLabel.trim(),
        partnerCode: beneficiaryPartnerCode,
        accountType: beneficiaryAccountType,
        accountName: beneficiaryAccountName.trim(),
        accountNumber: beneficiaryAccountNumber.trim(),
        currency: account?.payoutCurrency ?? 'GHS',
      };
      const saved = editingBeneficiaryId
        ? await tenantPaymentAccountsApi.updateBeneficiary(editingBeneficiaryId, request)
        : await tenantPaymentAccountsApi.createBeneficiary(request);
      setBeneficiaryId(saved.id);
      resetBeneficiaryForm();
      setMessage(editingBeneficiaryId ? 'Beneficiary updated.' : 'Beneficiary saved. The full account number is not shown again.');
      await refreshBeneficiaries();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not save beneficiary.');
    } finally {
      setBusy(false);
    }
  };

  const editBeneficiary = (item: TenantPaymentBeneficiaryDto) => {
    const knownCategories = ['supplier', 'rider'];
    const category = item.category.toLowerCase();
    setEditingBeneficiaryId(item.id);
    setBeneficiaryCategory(knownCategories.includes(category) ? category : 'other');
    setCustomBeneficiaryCategory(knownCategories.includes(category) || category === 'other' ? '' : item.category);
    setBeneficiaryLabel(item.label);
    setBeneficiaryAccountType(item.accountType === 'bank' ? 'bank' : 'momo');
    setBeneficiaryPartnerCode(item.paypartnerCode);
    setBeneficiaryAccountName(item.accountName);
    setBeneficiaryAccountNumber('');
  };

  const toggleBeneficiary = async (item: TenantPaymentBeneficiaryDto) => {
    if (item.isActive && !await confirmAction(`Deactivate ${item.label}? Existing payout history will be retained.`)) return;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      await tenantPaymentAccountsApi.setBeneficiaryActive(item.id, !item.isActive);
      if (item.id === beneficiaryId && item.isActive)
        setBeneficiaryId(activeBeneficiaries.find(candidate => candidate.id !== item.id)?.id ?? '');
      setMessage(item.isActive ? 'Beneficiary deactivated.' : 'Beneficiary reactivated.');
      await refreshBeneficiaries();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not update beneficiary.');
    } finally {
      setBusy(false);
    }
  };

  const initiatePayout = async (event: FormEvent) => {
    event.preventDefault();
    const value = Number(payoutAmount);
    if (!Number.isFinite(value) || value <= 0) {
      setActionError('Enter a payout amount greater than zero.');
      return;
    }
    if (!selectedPayoutVenueId) {
      setActionError('Select a venue for this payout.');
      return;
    }
    if (activeBeneficiaries.length > 0 && !selectedBeneficiary) {
      setActionError('Select an active beneficiary for this payout.');
      return;
    }
    const currency = account?.payoutCurrency ?? '';
    const formattedAmount = new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value);
    const destination = selectedBeneficiary
      ? `${selectedBeneficiary.label}: ${selectedBeneficiary.accountName} (${selectedBeneficiary.accountNumberMasked})`
      : `${account?.payoutAccountName ?? 'saved payout destination'} (${account?.payoutAccountNumberMasked ?? 'account on file'})`;
    if (!await confirmAction(`Send ${formattedAmount} to ${destination}? This submits a real payout to the external bank or mobile-money account.`)) return;

    const idempotencyKey = payoutIdempotencyKey || crypto.randomUUID();
    setPayoutIdempotencyKey(idempotencyKey);
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const payout = await tenantPaymentAccountsApi.initiatePayout({
        idempotencyKey,
        amount: value,
        narration: payoutNarration.trim() || null,
        venueId: selectedPayoutVenueId,
        ...(selectedBeneficiary ? { beneficiaryId: selectedBeneficiary.id } : {}),
      });
      setPayoutAmount('');
      setPayoutNarration('');
      setPayoutIdempotencyKey('');
      setMessage(`Payout ${payout.status}. Provider reference: ${payout.eganowReferenceNo || payout.transactionId}.`);
      await Promise.all([refresh(), refreshPayouts(), refreshSettlements()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not initiate payout.');
    } finally {
      setBusy(false);
    }
  };

  const refreshPayout = async (payout: TenantPaymentPayoutDto) => {
    setBusy(true);
    setActionError('');
    try {
      const result = await tenantPaymentAccountsApi.refreshPayout(payout.id);
      setMessage(`Payout status: ${result.status}.`);
      await Promise.all([refreshPayouts(), refresh(), refreshSettlements()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not refresh payout status.');
    } finally {
      setBusy(false);
    }
  };

  const refreshCollection = async (paymentId: string) => {
    setBusy(true);
    setActionError('');
    try {
      const result = await paymentsApi.refresh(paymentId);
      setMessage(`Collection status: ${result.status}.`);
      await Promise.all([refreshCollections(), refresh(), refreshSettlements()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not refresh collection status.');
    } finally {
      setBusy(false);
    }
  };

  const saveAccountingMapping = async (event: FormEvent) => {
    event.preventDefault();
    setMappingBusy(true);
    setActionError('');
    setMessage('');
    try {
      await tenantPaymentAccountsApi.updateAccountingMapping(mappingForm);
      await tenantPaymentAccountsApi.updateMealBookingAccountingMapping(mealMappingForm);
      await Promise.all([refreshAccountingMapping(), refreshMealAccountingMapping()]);
      const result = await tenantPaymentAccountsApi.reconcileAccounting();
      setMessage(`${result.journalsCreated} journal${result.journalsCreated === 1 ? '' : 's'} created or posted.`);
      if (result.errors.length)
        setActionError(result.errors.join(' '));
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not save payment accounting mappings.');
    } finally {
      setMappingBusy(false);
    }
  };

  const accountError = error === 'No payment account configured. Sync balances first.';

  return (
    <section className="space-y-5">
      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        Customer collections use the tenant's configured business-wide payment API. Where supported, internal transfers move funds from Collection to Payout; external payouts debit Payout and send to the saved bank or mobile-money destination. Confirm each live money movement before submitting it.
        Supplier, salary, and other beneficiary payouts use the tenant's business-wide payment API by default. A Platform Admin can enable a dedicated payout API for a tenant.
        Provider/gateway credentials and platform payment configuration are managed by Platform Admins only.
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
      {venuesError && <ErrorBanner error={venuesError} />}
      {accountingMappingError && <ErrorBanner error={accountingMappingError} onRetry={refreshAccountingMapping} />}
      {mealAccountingMappingError && <ErrorBanner error={mealAccountingMappingError} onRetry={refreshMealAccountingMapping} />}
      {loading && !shownAccount ? <LoadingSpinner message="Loading payment account..." /> : error && !accountError ? <ErrorBanner error={error} onRetry={refresh} /> : (
        <>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div><h3 className="font-semibold text-gray-900">Collection and payout balances</h3><p className="text-sm text-gray-500">{shownAccount ? `${shownAccount.provider} · Last synced ${formatDate(shownAccount.lastSyncedAt)}` : 'No cached balances yet. Sync to fetch provider account balances.'}</p></div>
            <button type="button" className={secondaryButtonClass} disabled={busy} onClick={sync}>{busy ? 'Working…' : 'Sync balances'}</button>
          </div>
          {shownAccount && (
            <div className="grid gap-4 md:grid-cols-2">
              <BalanceCard title="Collection account" accountId={shownAccount.collectionAccountId} current={shownAccount.collectionBalance} available={shownAccount.collectionAvailableBalance} currency={shownAccount.collectionCurrency} />
              <BalanceCard title="Payout account" accountId={shownAccount.payoutAccountId} current={shownAccount.payoutBalance} available={shownAccount.payoutAvailableBalance} currency={shownAccount.payoutCurrency} />
            </div>
          )}
          <div className="card overflow-hidden">
            <div className="border-b border-gray-200 px-5 py-4">
              <h3 className="font-semibold">Collections</h3>
              <p className="mt-1 text-xs text-gray-500">Pending transactions are checked every 25 seconds and marked failed after 10 minutes if still unresolved. Use Check status to reconcile a late provider success.</p>
            </div>
            {collectionsError ? <ErrorBanner error={collectionsError} onRetry={refreshCollections} /> : collectionsLoading ? <LoadingSpinner message="Loading collections..." /> : !collections?.length ? <p className="p-5 text-sm text-gray-500">Customer collections appear here when an order is paid.</p> : (
              <div className="overflow-x-auto">
                <table className="min-w-full text-left text-sm">
                  <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Transaction</th><th className="px-5 py-3">Order</th><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Created</th><th className="px-5 py-3">Action</th></tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {collections.map(payment => (
                      <tr key={payment.id}>
                        <td className="px-5 py-3 font-mono text-xs">{payment.providerPaymentIntentId || payment.id}</td>
                        <td className="px-5 py-3 font-mono text-xs">{payment.orderId}</td>
                        <td className="px-5 py-3">{new Intl.NumberFormat(undefined, { style: 'currency', currency: payment.currency }).format(payment.amount)}</td>
                        <td className="px-5 py-3">{payment.status}{payment.failureReason ? `: ${payment.failureReason}` : ''}</td>
                        <td className="px-5 py-3">{formatDate(payment.createdAt)}</td>
                        <td className="px-5 py-3">{(payment.status === 'Pending' || payment.failureReason === 'Transaction timed out after 10 minutes; manual status reconciliation is available.') && <button type="button" className="text-indigo-700 hover:underline" disabled={busy} onClick={() => refreshCollection(payment.id)}>Check status</button>}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
          {shownAccount && (
            <form onSubmit={transfer} className="card flex flex-wrap items-end gap-4 p-5">
              <div className="flex-1"><h4 className="font-semibold">Move funds to payout</h4><p className="text-xs text-gray-500">Collection → Payout is required before external payouts.</p></div>
              <label className="text-sm font-medium text-gray-700">Amount ({shownAccount.collectionCurrency})<input type="number" min="0.01" step="0.01" required className={`${inputClass} mt-1`} value={amount} onChange={event => setAmount(event.target.value)} /></label>
              <button className={buttonClass} disabled={busy || !amount}>{busy ? 'Submitting…' : 'Transfer funds'}</button>
            </form>
          )}
        </>
      )}
      <form onSubmit={saveAccountingMapping} className="card space-y-4 p-5">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="font-semibold text-gray-900">Accounting mappings</h3>
            <p className="mt-1 text-sm text-gray-600">Set provider clearing, sales, tax, tips, discounts, inventory, tender, reservation-deposit, gift-card, and meal-service accounts here. Verified payment journal posting follows the tenant policy in Finance settings.</p>
            <p className="mt-1 text-xs text-gray-500">The provider fee account is reserved for fee amounts returned by Eganow; fees are not estimated.</p>
          </div>
          <button type="submit" className={buttonClass} disabled={mappingBusy || financeAccountsLoading || mappingFields.some(field => !mappingForm[field.key]) || mealMappingFields.some(field => !mealMappingForm[field.key])}>
            {mappingBusy ? 'Saving…' : 'Save mappings'}
          </button>
        </div>
        {financeAccountsLoading ? <LoadingSpinner message="Loading chart of accounts..." /> : (
          <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
            {mappingFields.map(field => {
              const options = (financeAccounts ?? []).filter(account =>
                account.isActive && account.venueId === null && field.accepts(account));
              return (
                <label key={field.key} className="text-sm font-medium text-gray-700">
                  {field.label}
                  <select
                    className={`${inputClass} mt-1`}
                    required
                    value={mappingForm[field.key]}
                    onChange={event => setMappingForm(current => ({ ...current, [field.key]: event.target.value }))}
                  >
                    <option value="">Select a Finance account</option>
                    {options.map(account => (
                      <option key={account.id} value={account.id}>{account.code} · {account.name}</option>
                    ))}
                  </select>
                </label>
              );
            })}
          </div>
        )}
        <div className="border-t border-gray-200 pt-4">
          <h4 className="font-medium text-gray-900">Group meal contract accounting</h4>
          <p className="mt-1 text-sm text-gray-600">Top-ups debit the collection asset and credit prepaid liability. Served meals recognize revenue against prepaid liability or receivables; paid postpaid invoices clear receivables.</p>
        </div>
        {financeAccountsLoading ? <LoadingSpinner message="Loading chart of accounts..." /> : (
          <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-4">
            {mealMappingFields.map(field => {
              const options = (financeAccounts ?? []).filter(account =>
                account.isActive && account.venueId === null && field.accepts(account));
              return (
                <label key={field.key} className="text-sm font-medium text-gray-700">
                  {field.label}
                  <select
                    className={`${inputClass} mt-1`}
                    required
                    value={mealMappingForm[field.key]}
                    onChange={event => setMealMappingForm(current => ({ ...current, [field.key]: event.target.value }))}
                  >
                    <option value="">Select a Finance account</option>
                    {options.map(account => (
                      <option key={account.id} value={account.id}>{account.code} · {account.name}</option>
                    ))}
                  </select>
                </label>
              );
            })}
          </div>
        )}
        <div className="flex flex-wrap items-center justify-between gap-3">
          <p className="text-xs text-gray-500">Current and available values are displayed only when Eganow supplies each value separately.</p>
          <button
            type="button"
            className={secondaryButtonClass}
            disabled={mappingBusy || !accountingMapping}
            onClick={async () => {
              setMappingBusy(true);
              setActionError('');
              try {
                const result = await tenantPaymentAccountsApi.reconcileAccounting();
                setMessage(`${result.journalsCreated} journal${result.journalsCreated === 1 ? '' : 's'} created or posted.`);
                if (result.errors.length) setActionError(result.errors.join(' '));
              } catch (err) {
                setActionError(err instanceof Error ? err.message : 'Could not reconcile transaction journals.');
              } finally {
                setMappingBusy(false);
              }
            }}
          >
            Reconcile accounting
          </button>
        </div>
        {accountingMapping && <p className="text-xs text-gray-500">Mappings last saved {formatDate(accountingMapping.updatedAt)}. Review transaction journals and any reconciliation errors in Finance.</p>}
        {mealAccountingMapping?.updatedAt && <p className="text-xs text-gray-500">Meal accounting mappings last saved {formatDate(mealAccountingMapping.updatedAt)}.</p>}
      </form>
      <section className="card space-y-4 p-5">
        <div>
          <h3 className="font-semibold text-gray-900">Third-party beneficiaries</h3>
          <p className="mt-1 text-sm text-gray-600">
            Maintain payout accounts for salaries, suppliers, delivery riders, and other payees. This directory is separate from the gateway credentials and the default destination used by automatic collection settlement.
          </p>
        </div>
        {beneficiariesError && <ErrorBanner error={beneficiariesError} onRetry={refreshBeneficiaries} />}
        <form onSubmit={saveBeneficiary} className="grid gap-4 md:grid-cols-2 xl:grid-cols-4">
          <label className="text-sm font-medium text-gray-700">
            Category
            <select className={`${inputClass} mt-1`} value={beneficiaryCategory} onChange={event => {
              setBeneficiaryCategory(event.target.value);
              if (event.target.value !== 'other') setCustomBeneficiaryCategory('');
            }}>
              <option value="supplier">Supplier</option>
              <option value="rider">Delivery rider</option>
              <option value="other">Other</option>
            </select>
          </label>
          {beneficiaryCategory === 'other' && (
            <label className="text-sm font-medium text-gray-700">
              Other category (optional)
              <input className={`${inputClass} mt-1`} maxLength={40} value={customBeneficiaryCategory} onChange={event => setCustomBeneficiaryCategory(event.target.value)} placeholder="e.g. contractor" />
            </label>
          )}
          <label className="text-sm font-medium text-gray-700">
            Payee label
            <input className={`${inputClass} mt-1`} required maxLength={120} value={beneficiaryLabel} onChange={event => setBeneficiaryLabel(event.target.value)} placeholder="e.g. Green Valley Produce" />
          </label>
          <label className="text-sm font-medium text-gray-700">
            Destination type
            <select className={`${inputClass} mt-1`} value={beneficiaryAccountType} onChange={event => {
              setBeneficiaryAccountType(event.target.value as 'bank' | 'momo');
              setBeneficiaryPartnerCode('');
            }}>
              <option value="momo">Mobile money</option>
              <option value="bank">Bank</option>
            </select>
          </label>
          <label className="text-sm font-medium text-gray-700">
            Network / bank
            <select className={`${inputClass} mt-1`} required value={beneficiaryPartnerCode} onChange={event => setBeneficiaryPartnerCode(event.target.value)}>
              <option value="">{partnersLoading ? 'Loading options…' : 'Select network or bank'}</option>
              {availableBeneficiaryPartners.map(partner => (
                <option key={partner.paypartnerCode} value={partner.paypartnerCode}>{partner.name || partner.paypartnerCode}</option>
              ))}
            </select>
          </label>
          <label className="text-sm font-medium text-gray-700">
            Account holder
            <input className={`${inputClass} mt-1`} required maxLength={120} value={beneficiaryAccountName} onChange={event => setBeneficiaryAccountName(event.target.value)} />
          </label>
          <label className="text-sm font-medium text-gray-700">
            Account number
            <input className={`${inputClass} mt-1`} required={!editingBeneficiaryId} autoComplete="off" maxLength={100} value={beneficiaryAccountNumber} onChange={event => setBeneficiaryAccountNumber(event.target.value)} placeholder={editingBeneficiaryId ? 'Leave blank to keep saved number' : 'Bank or mobile-money number'} />
          </label>
          <div className="flex items-end gap-2">
            <button type="submit" className={buttonClass} disabled={busy || partnersLoading || !beneficiaryLabel.trim() || !beneficiaryAccountName.trim() || !beneficiaryPartnerCode || (!editingBeneficiaryId && !beneficiaryAccountNumber.trim())}>
              {busy ? 'Saving…' : editingBeneficiaryId ? 'Update beneficiary' : 'Save beneficiary'}
            </button>
            {editingBeneficiaryId && <button type="button" className={secondaryButtonClass} disabled={busy} onClick={resetBeneficiaryForm}>Cancel</button>}
          </div>
        </form>
        {beneficiaries?.some(item => item.category.toLowerCase() === 'salary') && (
          <p className="text-sm text-gray-500">
            Salary beneficiaries are managed and paid from <Link className="text-brand-600 hover:underline" to="/payroll">Payroll</Link>.
          </p>
        )}
        {beneficiariesLoading ? <LoadingSpinner message="Loading beneficiaries..." /> : nonSalaryBeneficiaries.length ? (
          <div className="overflow-x-auto border-t border-gray-200 pt-3">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-3 py-2">Category</th><th className="px-3 py-2">Payee</th><th className="px-3 py-2">Destination</th><th className="px-3 py-2">Status</th><th className="px-3 py-2">Actions</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {nonSalaryBeneficiaries.map(item => (
                  <tr key={item.id}>
                    <td className="px-3 py-2 capitalize">{item.category}</td>
                    <td className="px-3 py-2">{item.label}<span className="block text-xs text-gray-500">{item.accountName}</span></td>
                    <td className="px-3 py-2">{item.accountType === 'momo' ? 'Mobile money' : 'Bank'} · {item.paypartnerCode} · {item.accountNumberMasked}</td>
                    <td className="px-3 py-2">{item.isActive ? 'Active' : 'Inactive'}</td>
                    <td className="px-3 py-2">
                      <button type="button" className="mr-3 text-indigo-700 hover:underline" disabled={busy} onClick={() => editBeneficiary(item)}>Edit</button>
                      <button type="button" className="text-indigo-700 hover:underline" disabled={busy} onClick={() => void toggleBeneficiary(item)}>{item.isActive ? 'Deactivate' : 'Reactivate'}</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : <p className="text-sm text-gray-500">No third-party beneficiaries saved.</p>}
      </section>
      <div className="card space-y-4 p-5">
        <div>
          <h3 className="font-semibold text-gray-900">Default collection-settlement destination</h3>
          <p className="mt-1 text-sm text-gray-500">
            {shownAccount?.payoutPartnerCode
              ? `Platform Admin manages the saved ${shownAccount.payoutAccountType} destination: ${shownAccount.payoutAccountName} · ${shownAccount.payoutAccountNumberMasked} · ${shownAccount.payoutPartnerCode}.`
              : 'Platform Admin must configure the default destination before automatic settlement can be enabled.'}
          </p>
          {shownAccount?.payoutPartnerCode && !shownAccount.settlementAdminApproved && (
            <p className="mt-2 text-sm text-amber-700">This saved destination is awaiting Platform Admin approval before automatic settlement can run.</p>
          )}
        </div>
        <p className="text-xs text-gray-500">
          Immediate settlement transfers each confirmed customer collection from Collection to Payout and sends it to the saved destination. Accumulate keeps funds in Collection until an authorized user manually transfers and pays out.
        </p>
      </div>
      {manualPayoutAvailable && (
        <form onSubmit={initiatePayout} className="card grid gap-4 p-5 md:grid-cols-5 md:items-end">
          <div className="md:col-span-1">
            <h3 className="font-semibold text-gray-900">Send external payout</h3>
            <p className="mt-1 text-xs text-gray-500">Send funds to a saved third-party beneficiary.</p>
          </div>
          {activeBeneficiaries.length > 0
            ? <label className="text-sm font-medium text-gray-700">
                Beneficiary
                <select className={`${inputClass} mt-1`} required value={beneficiaryId} onChange={event => setBeneficiaryId(event.target.value)}>
                  <option value="">Select a beneficiary</option>
                  {activeBeneficiaries.map(item => <option key={item.id} value={item.id}>{item.label} · {item.accountNumberMasked}</option>)}
                </select>
              </label>
            : <p className="text-sm text-gray-600">Destination: {account?.payoutAccountName} · {account?.payoutAccountNumberMasked}</p>}
          <label className="text-sm font-medium text-gray-700">
            Amount ({shownAccount?.payoutCurrency})
            <input type="number" min="0.01" step="0.01" required className={`${inputClass} mt-1`} value={payoutAmount} onChange={event => setPayoutAmount(event.target.value)} />
          </label>
          <label className="text-sm font-medium text-gray-700">
            Payout venue
            <select className={`${inputClass} mt-1`} required disabled={venuesLoading} value={selectedPayoutVenueId} onChange={event => setPayoutVenueId(event.target.value)}>
              <option value="">{venuesLoading ? 'Loading venues…' : 'Select venue'}</option>
              {venues?.map((venue: VenueDto) => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
            </select>
          </label>
          <label className="text-sm font-medium text-gray-700">
            Narration (optional)
            <input className={`${inputClass} mt-1`} maxLength={160} value={payoutNarration} onChange={event => setPayoutNarration(event.target.value)} />
          </label>
          <button className={buttonClass} disabled={busy || venuesLoading || !selectedPayoutVenueId || !selectedBeneficiary || !payoutAmount}>
            {busy ? 'Submitting…' : 'Review and pay out'}
          </button>
        </form>
      )}
      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">External payout history</h3><p className="mt-1 text-xs text-gray-500">Beneficiary account numbers are masked. Pending transactions can be checked with Eganow.</p></div>
        {payoutsError ? <ErrorBanner error={payoutsError} onRetry={refreshPayouts} /> : payoutsLoading ? <LoadingSpinner message="Loading payouts..." /> : !payouts?.length ? <p className="p-5 text-sm text-gray-500">No external payouts recorded.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Venue</th><th className="px-5 py-3">Destination</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Reference</th><th className="px-5 py-3">Initiated</th><th className="px-5 py-3">Action</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {payouts.map(payout => (
                  <tr key={payout.id}>
                    <td className="px-5 py-3">{new Intl.NumberFormat(undefined, { style: 'currency', currency: payout.currency }).format(payout.amount)}</td>
                    <td className="px-5 py-3">{venues?.find((venue: VenueDto) => venue.id === payout.venueId)?.name || '—'}</td>
                    <td className="px-5 py-3">{beneficiaries?.find(item => item.id === payout.beneficiaryId)?.label || payout.accountName} · {payout.accountNumberMasked}</td>
                    <td className="px-5 py-3">{payout.status}{payout.failureReason ? `: ${payout.failureReason}` : ''}</td>
                    <td className="px-5 py-3 font-mono text-xs">{payout.eganowReferenceNo || payout.transactionId}</td>
                    <td className="px-5 py-3">{formatDate(payout.createdAt)}</td>
                    <td className="px-5 py-3">{(payout.status === 'pending' || payout.failureReason === 'Transaction timed out after 10 minutes; manual status reconciliation is available.') && <button type="button" className="text-indigo-700 hover:underline" disabled={busy} onClick={() => refreshPayout(payout)}>Check status</button>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
      {shownAccount?.settlementMode === 'immediate' && (
        <div className="card overflow-hidden">
          <div className="border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">Automatic settlement history</h3><p className="mt-1 text-xs text-gray-500">Every successful customer collection is transferred to Payout and sent to the saved destination.</p></div>
          {settlementsError ? <ErrorBanner error={settlementsError} onRetry={refreshSettlements} /> : settlementsLoading ? <LoadingSpinner message="Loading settlements..." /> : !settlements?.length ? <p className="p-5 text-sm text-gray-500">No automatic settlements recorded.</p> : (
            <div className="overflow-x-auto">
              <table className="min-w-full text-left text-sm">
                <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Payment</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Transfer reference</th><th className="px-5 py-3">Updated</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {settlements.map((settlement: TenantPaymentSettlementDto) => (
                    <tr key={settlement.id}>
                      <td className="px-5 py-3">{new Intl.NumberFormat(undefined, { style: 'currency', currency: settlement.currency }).format(settlement.amount)}</td>
                      <td className="px-5 py-3 font-mono text-xs">{settlement.paymentId}</td>
                      <td className="px-5 py-3">{settlement.status}{settlement.failureReason ? `: ${settlement.failureReason}` : ''}</td>
                      <td className="px-5 py-3 font-mono text-xs">{settlement.transferReference || '—'}</td>
                      <td className="px-5 py-3">{formatDate(settlement.updatedAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
      <div className="card overflow-hidden">
        <div className="border-b border-gray-200 px-5 py-4"><h3 className="font-semibold">Internal transfer history</h3></div>
        {transfersError ? <ErrorBanner error={transfersError} onRetry={refreshTransfers} /> : transfersLoading ? <LoadingSpinner message="Loading transfers..." /> : !transfers?.length ? <p className="p-5 text-sm text-gray-500">No transfers recorded.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Direction</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Reference</th><th className="px-5 py-3">Initiated</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {transfers.map((transfer: TenantPaymentTransferDto) => (
                  <tr key={transfer.id}><td className="px-5 py-3">{new Intl.NumberFormat(undefined, { style: 'currency', currency: transfer.currency }).format(transfer.amount)}</td><td className="px-5 py-3">{transfer.fromAccountType} → {transfer.toAccountType}</td><td className="px-5 py-3">{transfer.status}{transfer.failureReason ? `: ${transfer.failureReason}` : ''}</td><td className="px-5 py-3 font-mono text-xs">{transfer.providerReference || '—'}</td><td className="px-5 py-3">{formatDate(transfer.createdAt)}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </section>
  );
}

function BalanceCard({ title, accountId, current, available, currency }: {
  title: string;
  accountId: string | null;
  current: number;
  available: number | null;
  currency: string;
}) {
  return (
    <div className="card p-5">
      <p className="text-sm font-medium text-gray-500">{title}</p>
      <dl className="mt-3 grid grid-cols-2 gap-3">
        <div><dt className="text-xs text-gray-500">Current</dt><dd className="text-xl font-semibold text-gray-900">{new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(current)}</dd></div>
        <div><dt className="text-xs text-gray-500">Available</dt><dd className="text-xl font-semibold text-gray-900">{available === null ? 'Not provided' : new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(available)}</dd></div>
      </dl>
      <p className="mt-1 break-all font-mono text-xs text-gray-500">{accountId || 'Account ID unavailable'}</p>
    </div>
  );
}
