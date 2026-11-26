import { confirmAction } from '../../components/shared';
import { useState, type FormEvent } from 'react';
import { apiKeysApi, notificationTemplatesApi, tenantPaymentAccountsApi, webhooksApi } from '../../lib/services';
import type {
  ApiKeyDto,
  NotificationTemplateDto,
  TenantPaymentAccountDto,
  TenantPaymentTransferDto,
  WebhookDeliveryAttemptDto,
  WebhookSubscriptionDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

type IntegrationTab = 'api-keys' | 'webhooks' | 'templates' | 'payments';
type ApiRole = 'Owner' | 'Manager' | 'Staff';
type NotificationChannel = 'Email' | 'Push' | 'InApp';

const formatDate = (value: string | null) => value ? new Date(value).toLocaleString() : '—';
const inputClass = 'input-field';
const buttonClass = 'btn-primary disabled:opacity-50';
const secondaryButtonClass = 'btn-secondary disabled:opacity-50';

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
    { id: 'payments', label: 'Payment accounts' },
  ];

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-2xl font-bold text-gray-900">Integrations &amp; operations</h2>
        <p className="mt-1 text-sm text-gray-600">Manage service credentials, event delivery, customer messages, and provider balances.</p>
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
        {tab === 'api-keys' && user.role === 'Owner' && <ApiKeysPanel />}
        {tab === 'webhooks' && <WebhooksPanel />}
        {tab === 'templates' && <NotificationTemplatesPanel />}
        {tab === 'payments' && <PaymentAccountsPanel />}
      </div>
    </div>
  );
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
      {error && <ErrorBanner error={error} onRetry={refresh} />}
      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        API keys authenticate with the role selected below. Owner keys grant full tenant access. Store keys in a secure secret manager and never paste them into source code.
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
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
      {error && <ErrorBanner error={error} onRetry={refresh} />}
      <p className="text-sm text-gray-600">Register an HTTPS endpoint to receive hospitality events. Use <code>*</code> for all events or provide comma-separated event names. Delivery attempts are visible below.</p>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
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
          {deliveriesLoading ? <LoadingSpinner message="Loading delivery history..." /> : deliveriesError ? <ErrorBanner error={deliveriesError} onRetry={refreshDeliveries} /> : !deliveryPage?.items.length ? <p className="p-5 text-sm text-gray-500">No delivery attempts recorded.</p> : (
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
  const { data: transfers, loading: transfersLoading, error: transfersError, refresh: refreshTransfers } =
    useApi(() => tenantPaymentAccountsApi.transfers());
  const [amount, setAmount] = useState('');
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');

  const sync = async () => {
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      await tenantPaymentAccountsApi.sync();
      setMessage('Balances synchronized from the payment provider.');
      await Promise.all([refresh(), refreshTransfers()]);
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
    if (!await confirmAction(`Transfer GHS ${value.toFixed(2)} from Collection to Payout? This submits a real provider transfer.`)) return;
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
      await Promise.all([refresh(), refreshTransfers()]);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not transfer funds.');
    } finally {
      setBusy(false);
    }
  };

  const accountError = error === 'No payment account configured. Sync balances first.';
  const shownAccount: TenantPaymentAccountDto | null = account;

  return (
    <section className="space-y-5">
      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        Balance sync contacts the configured payment provider. Transfers move real funds between provider accounts; confirm each transfer before submitting it.
        Provider/gateway credentials and platform payment configuration are managed by Platform Admins only.
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
      {loading && !shownAccount ? <LoadingSpinner message="Loading payment account..." /> : error && !accountError ? <ErrorBanner error={error} onRetry={refresh} /> : (
        <>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div><h3 className="font-semibold text-gray-900">Provider balances</h3><p className="text-sm text-gray-500">{shownAccount ? `${shownAccount.provider} · Last synced ${formatDate(shownAccount.lastSyncedAt)}` : 'No cached balances yet. Sync to fetch provider account balances.'}</p></div>
            <button type="button" className={secondaryButtonClass} disabled={busy} onClick={sync}>{busy ? 'Working…' : 'Sync balances'}</button>
          </div>
          {shownAccount && (
            <div className="grid gap-4 md:grid-cols-2">
              <BalanceCard title="Collection account" accountId={shownAccount.collectionAccountId} balance={shownAccount.collectionBalance} currency={shownAccount.collectionCurrency} />
              <BalanceCard title="Payout account" accountId={shownAccount.payoutAccountId} balance={shownAccount.payoutBalance} currency={shownAccount.payoutCurrency} />
            </div>
          )}
          {shownAccount && (
            <form onSubmit={transfer} className="card flex flex-wrap items-end gap-4 p-5">
              <div className="flex-1"><h4 className="font-semibold">Move funds to payout</h4><p className="text-xs text-gray-500">Collection → Payout is required before provider payouts and refunds.</p></div>
              <label className="text-sm font-medium text-gray-700">Amount (GHS)<input type="number" min="0.01" step="0.01" required className={`${inputClass} mt-1`} value={amount} onChange={event => setAmount(event.target.value)} /></label>
              <button className={buttonClass} disabled={busy || !amount}>{busy ? 'Submitting…' : 'Transfer funds'}</button>
            </form>
          )}
        </>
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

function BalanceCard({ title, accountId, balance, currency }: {
  title: string;
  accountId: string | null;
  balance: number;
  currency: string;
}) {
  return (
    <div className="card p-5">
      <p className="text-sm font-medium text-gray-500">{title}</p>
      <p className="mt-2 text-2xl font-semibold text-gray-900">{new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(balance)}</p>
      <p className="mt-1 break-all font-mono text-xs text-gray-500">{accountId || 'Account ID unavailable'}</p>
    </div>
  );
}
