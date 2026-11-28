import { useState } from 'react';
import { Mail, MessageSquare, Send, Users } from 'lucide-react';
import { customerCommunicationsApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { EmptyState, ErrorBanner, LoadingSpinner } from '../../components/shared';

export function CustomerCommunicationsPage() {
  const [source, setSource] = useState<'all' | 'crm' | 'storefront'>('all');
  const [search, setSearch] = useState('');
  const [activeSearch, setActiveSearch] = useState('');
  const [recipientMode, setRecipientMode] = useState<'all' | 'selected'>('all');
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [channels, setChannels] = useState<('Email' | 'Sms')[]>(['Email']);
  const [name, setName] = useState('');
  const [subject, setSubject] = useState('');
  const [body, setBody] = useState('');
  const [sending, setSending] = useState(false);
  const [sendError, setSendError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  const {
    data: recipients,
    loading: recipientsLoading,
    error: recipientsError,
    refresh: refreshRecipients,
  } = useApi(
    () => customerCommunicationsApi.recipients({
      ...(activeSearch ? { search: activeSearch } : {}),
      source,
    }),
    [activeSearch, source],
  );
  const {
    data: campaigns,
    loading: campaignsLoading,
    error: campaignsError,
    refresh: refreshCampaigns,
  } = useApi(() => customerCommunicationsApi.campaigns(), []);

  const toggleChannel = (channel: 'Email' | 'Sms') => {
    setChannels(current => current.includes(channel)
      ? current.filter(item => item !== channel)
      : [...current, channel]);
  };

  const toggleRecipient = (selectionId: string) => {
    setSelectedIds(current => {
      const next = new Set(current);
      if (next.has(selectionId)) next.delete(selectionId);
      else next.add(selectionId);
      return next;
    });
  };

  const toggleVisibleRecipients = () => {
    const visibleIds = (recipients ?? []).map(recipient => recipient.selectionId);
    setSelectedIds(current => {
      const next = new Set(current);
      const allVisibleSelected = visibleIds.length > 0 && visibleIds.every(id => next.has(id));
      visibleIds.forEach(id => allVisibleSelected ? next.delete(id) : next.add(id));
      return next;
    });
  };

  const sendCampaign = async (event: React.FormEvent) => {
    event.preventDefault();
    if (recipientMode === 'all'
      && !window.confirm('Queue this message for every CRM and storefront contact with current explicit consent for the selected channel(s)?')) {
      return;
    }
    setSending(true);
    setSendError(null);
    setSuccess(null);
    try {
      const result = await customerCommunicationsApi.createCampaign({
        name,
        subject,
        body,
        channels,
        ...(recipientMode === 'selected' ? { recipientIds: [...selectedIds] } : {}),
      });
      setSuccess(`Campaign queued with ${result.queuedDeliveries} opted-in channel deliveries.`);
      setName('');
      setSubject('');
      setBody('');
      setSelectedIds(new Set());
      await refreshCampaigns();
    } catch (error) {
      setSendError(error instanceof Error ? error.message : 'Failed to queue campaign');
    } finally {
      setSending(false);
    }
  };

  const allContacts = recipients ?? [];

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-xl font-semibold text-gray-900">Customer communications</h2>
        <p className="mt-1 text-sm text-gray-600">
          Send email and SMS marketing only to contacts with channel-specific explicit opt-in.
          Transactional order and meal-order updates are separate.
        </p>
      </header>

      <form onSubmit={sendCampaign} className="card space-y-5 p-5">
        <div>
          <h3 className="font-semibold text-gray-900">Create campaign or individual message</h3>
          <p className="mt-1 text-xs text-gray-500">Choose one recipient for an individual message, or all opted-in contacts for a bulk campaign.</p>
        </div>

        {sendError && <div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{sendError}</div>}
        {success && <div role="status" className="rounded bg-green-50 p-3 text-sm text-green-700">{success}</div>}

        <div className="grid gap-3 md:grid-cols-2">
          <label className="block text-sm font-medium text-gray-700">
            Campaign name
            <input className="input mt-1 w-full" value={name} onChange={event => setName(event.target.value)} maxLength={120} required />
          </label>
          <fieldset>
            <legend className="text-sm font-medium text-gray-700">Channels</legend>
            <div className="mt-2 flex gap-4">
              <label className="flex items-center gap-2 text-sm text-gray-700">
                <input type="checkbox" checked={channels.includes('Email')} onChange={() => toggleChannel('Email')} />
                <Mail size={15} /> Email
              </label>
              <label className="flex items-center gap-2 text-sm text-gray-700">
                <input type="checkbox" checked={channels.includes('Sms')} onChange={() => toggleChannel('Sms')} />
                <MessageSquare size={15} /> SMS
              </label>
            </div>
          </fieldset>
        </div>

        {channels.includes('Email') && (
          <label className="block text-sm font-medium text-gray-700">
            Email subject
            <input className="input mt-1 w-full" value={subject} onChange={event => setSubject(event.target.value)} maxLength={200} required />
          </label>
        )}
        <label className="block text-sm font-medium text-gray-700">
          Message
          <textarea className="input mt-1 w-full" rows={5} value={body} onChange={event => setBody(event.target.value)} maxLength={10000} required />
        </label>

        <fieldset className="space-y-2">
          <legend className="text-sm font-medium text-gray-700">Recipients</legend>
          <label className="flex items-center gap-2 text-sm">
            <input type="radio" name="recipient-mode" checked={recipientMode === 'all'} onChange={() => setRecipientMode('all')} />
            All contacts with explicit opt-in for the selected channel(s)
          </label>
          <label className="flex items-center gap-2 text-sm">
            <input type="radio" name="recipient-mode" checked={recipientMode === 'selected'} onChange={() => setRecipientMode('selected')} />
            Select contacts (their channel opt-in is still required)
          </label>
        </fieldset>

        {recipientMode === 'selected' && (
          <section className="rounded border border-gray-200 p-3">
            <div className="mb-3 flex flex-wrap items-center gap-2">
              <select className="input" value={source} onChange={event => setSource(event.target.value as typeof source)}>
                <option value="all">CRM + storefront</option>
                <option value="crm">CRM only</option>
                <option value="storefront">Storefront only</option>
              </select>
              <input
                className="input min-w-48 flex-1"
                placeholder="Search recipients"
                value={search}
                onChange={event => setSearch(event.target.value)}
              />
              <button type="button" className="btn-secondary" onClick={() => setActiveSearch(search)}>Search</button>
              <button type="button" className="btn-secondary" onClick={toggleVisibleRecipients}>Toggle visible</button>
            </div>
            <p className="mb-2 text-xs text-gray-500">Showing at most 500 matching records per source. Only explicitly opted-in contacts with an address are queued.</p>
            {recipientsLoading ? <LoadingSpinner message="Loading contacts..." /> : null}
            {recipientsError ? <ErrorBanner error={recipientsError} onRetry={refreshRecipients} /> : null}
            {!recipientsLoading && allContacts.length === 0
              ? <EmptyState title="No contacts found" description="Try a different search or source." />
              : (
                <div className="max-h-64 space-y-1 overflow-y-auto">
                  {allContacts.map(recipient => (
                    <label key={recipient.selectionId} className="flex items-center justify-between gap-3 rounded px-2 py-2 text-sm hover:bg-gray-50">
                      <span className="flex min-w-0 items-center gap-2">
                        <input type="checkbox" checked={selectedIds.has(recipient.selectionId)} onChange={() => toggleRecipient(recipient.selectionId)} />
                        <span className="truncate">{recipient.name}</span>
                        <span className="shrink-0 text-xs text-gray-500">{recipient.source}</span>
                      </span>
                      <span className="shrink-0 text-xs text-gray-500">
                        {recipient.emailMarketingOptIn && recipient.email ? 'Email opted in' : ''}
                        {recipient.emailMarketingOptIn && recipient.email && recipient.smsMarketingOptIn && recipient.phone ? ' · ' : ''}
                        {recipient.smsMarketingOptIn && recipient.phone ? 'SMS opted in' : ''}
                        {!((recipient.emailMarketingOptIn && recipient.email) || (recipient.smsMarketingOptIn && recipient.phone)) ? 'No marketing consent' : ''}
                      </span>
                    </label>
                  ))}
                </div>
              )}
            <p className="mt-2 text-xs text-gray-500">{selectedIds.size} selected</p>
          </section>
        )}

        <div className="flex justify-end">
          <button type="submit" className="btn-primary flex items-center gap-2" disabled={sending || channels.length === 0}>
            <Send size={16} /> {sending ? 'Queueing...' : 'Queue messages'}
          </button>
        </div>
      </form>

      <section className="card p-5">
        <div className="mb-4 flex items-center gap-2">
          <Users size={18} className="text-brand-600" />
          <h3 className="font-semibold text-gray-900">Recent campaigns</h3>
        </div>
        {campaignsError && <ErrorBanner error={campaignsError} onRetry={refreshCampaigns} />}
        {campaignsLoading ? <LoadingSpinner message="Loading campaigns..." /> : null}
        {!campaignsLoading && !campaignsError && (campaigns?.length ?? 0) === 0
          ? <EmptyState title="No campaigns yet" description="Queued messages and delivery results will appear here." />
          : (
            <div className="overflow-x-auto">
              <table className="min-w-full text-left text-sm">
                <thead className="border-b text-xs uppercase text-gray-500">
                  <tr><th className="py-2 pr-4">Campaign</th><th className="py-2 pr-4">Status</th><th className="py-2 pr-4">Queued</th><th className="py-2 pr-4">Sent</th><th className="py-2 pr-4">Failed</th><th className="py-2">Created</th></tr>
                </thead>
                <tbody className="divide-y divide-gray-100">
                  {(campaigns ?? []).map(campaign => (
                    <tr key={campaign.id}>
                      <td className="py-2 pr-4 font-medium text-gray-800">{campaign.name}</td>
                      <td className="py-2 pr-4">{campaign.status}</td>
                      <td className="py-2 pr-4">{campaign.recipientCount}</td>
                      <td className="py-2 pr-4 text-green-700">{campaign.sentCount}</td>
                      <td className="py-2 pr-4 text-red-700">{campaign.failedCount}</td>
                      <td className="py-2">{new Date(campaign.createdAt).toLocaleString()}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
      </section>
    </div>
  );
}
