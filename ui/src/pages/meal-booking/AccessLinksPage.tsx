import { showError, useDialogAccessibility } from '../../components/shared';
import { useState, useEffect, useRef } from 'react';
import { useParams, Link } from 'react-router-dom';
import { ArrowLeft, Plus, Copy, XCircle, DollarSign, ShieldCheck } from 'lucide-react';
import { api } from '../../lib/api';
import type { AccessLink, LedgerEntry, MealTypeOption } from '../../lib/mealBookingTypes';

interface AdminAccessLink {
  id: string;
  createdAt: string;
  expiresAt: string;
  revokedAt: string | null;
}

export function AccessLinksPage() {
  const { entityId } = useParams<{ entityId: string }>();
  const [links, setLinks] = useState<AccessLink[]>([]);
  const [adminLinks, setAdminLinks] = useState<AdminAccessLink[]>([]);
  const [ledger, setLedger] = useState<LedgerEntry[]>([]);
  const [mealTypes, setMealTypes] = useState<MealTypeOption[]>([]);
  const [balance, setBalance] = useState(0);
  const [currency, setCurrency] = useState<string | null>(null);
  const [entityContact, setEntityContact] = useState<{
    billingMode: string;
    adminName: string | null;
    adminEmail: string | null;
    adminPhone: string | null;
    contactAddress: string | null;
  }>({
    billingMode: '', adminName: null, adminEmail: null, adminPhone: null, contactAddress: null,
  });
  const [loading, setLoading] = useState(true);
  const [showLinkForm, setShowLinkForm] = useState(false);
  const [showDepositForm, setShowDepositForm] = useState(false);
  const [tab, setTab] = useState<'links' | 'ledger'>('links');
  const [copiedLinkId, setCopiedLinkId] = useState<string | null>(null);
  const [issuedAdminLink, setIssuedAdminLink] = useState<{ id: string; url: string } | null>(null);
  const [creatingAdminLink, setCreatingAdminLink] = useState(false);
  const [copiedAdminLink, setCopiedAdminLink] = useState(false);

  useEffect(() => { if (entityId) loadData(); }, [entityId]);

  async function loadData() {
    try {
      const [linksData, ledgerData, balanceData, mealTypeData, entityData, adminLinksData] = await Promise.all([
        api.get<AccessLink[]>(`/meal-booking/entities/${entityId}/access-links`),
        api.get<LedgerEntry[]>(`/meal-booking/entities/${entityId}/ledger`, { limit: '50' }),
        api.get<{ balance: number }>(`/meal-booking/entities/${entityId}/balance`),
        api.get<MealTypeOption[]>('/meal-booking/meal-types'),
        api.get<{
          currency: string;
          billingMode: string;
          adminName: string | null;
          adminEmail: string | null;
          adminPhone: string | null;
          contactAddress: string | null;
        }>(`/meal-booking/entities/${entityId}`),
        api.get<AdminAccessLink[]>(`/meal-booking/entities/${entityId}/admin-access-links`),
      ]);
      setLinks(linksData);
      setLedger(ledgerData);
      setBalance(balanceData.balance);
      setCurrency(entityData.currency);
      setEntityContact(entityData);
      setMealTypes(mealTypeData);
      setAdminLinks(adminLinksData);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setLoading(false); }
  }

  async function handleDeactivate(linkId: string) {
    try {
      await api.post(`/meal-booking/entities/${entityId}/access-links/${linkId}/deactivate`);
      loadData();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  async function copyLink(link: AccessLink) {
    try {
      const shareUrl = new URL(link.fullUrl, window.location.origin);
      const tenantSubdomain = localStorage.getItem('tenant_subdomain');
      if (tenantSubdomain) shareUrl.searchParams.set('tenant', tenantSubdomain);
      await navigator.clipboard.writeText(shareUrl.href);
      setCopiedLinkId(link.id);
    } catch {
      showError('Could not copy the access link. Check clipboard permissions and try again.');
    }
  }

  async function createAdminLink() {
    if (!entityId) return;
    if (!entityContact.adminEmail?.trim()) {
      showError('Enter the group admin email before generating the dashboard link.');
      return;
    }
    setCreatingAdminLink(true);
    setCopiedAdminLink(false);
    try {
      const created = await api.post<{ id: string; token: string; expiresAt: string }>(
        `/meal-booking/entities/${entityId}/admin-access-links`,
        {
          adminName: entityContact.adminName?.trim() || null,
          adminEmail: entityContact.adminEmail.trim(),
          adminPhone: entityContact.adminPhone?.trim() || null,
          contactAddress: entityContact.contactAddress?.trim() || null,
        },
      );
      const url = new URL('/meal-portal/admin', window.location.origin);
      url.searchParams.set('token', created.token);
      const tenantSubdomain = localStorage.getItem('tenant_subdomain');
      if (tenantSubdomain) url.searchParams.set('tenant', tenantSubdomain);
      setIssuedAdminLink({ id: created.id, url: url.href });
      await navigator.clipboard.writeText(url.href);
      setCopiedAdminLink(true);
      await loadData();
    } catch (err) {
      showError(err instanceof Error ? err.message : 'Could not create or copy the dashboard link.');
    } finally {
      setCreatingAdminLink(false);
    }
  }

  async function revokeAdminLink(linkId: string) {
    try {
      await api.delete(`/meal-booking/entities/${entityId}/admin-access-links/${linkId}`);
      if (issuedAdminLink?.id === linkId) setIssuedAdminLink(null);
      await loadData();
    } catch (err) {
      showError(err instanceof Error ? err.message : 'Could not revoke the dashboard link.');
    }
  }

  async function copyIssuedAdminLink() {
    if (!issuedAdminLink) return;
    try {
      await navigator.clipboard.writeText(issuedAdminLink.url);
      setCopiedAdminLink(true);
    } catch {
      showError('Could not copy the dashboard link. Select and copy the link manually.');
    }
  }

  if (loading) return <div className="p-6">Loading...</div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div className="flex-1">
          <h1 className="text-2xl font-bold">Access Links & Credits</h1>
          <p className="text-gray-500 text-sm">Manage ordering links and credit ledger</p>
        </div>
      </div>

      {/* Balance Card */}
      <div className="bg-linear-to-r from-blue-600 to-blue-700 rounded-xl p-6 text-white">
        <div className="flex items-center justify-between">
          <div>
            <div className="text-sm opacity-80">{balance < 0 ? 'Outstanding balance' : 'Available credit balance'}</div>
            <div className="text-3xl font-bold">{currency ?? '—'} {balance.toFixed(2)}</div>
          </div>
          {['PREPAID', 'PAY_AS_YOU_EAT'].includes(entityContact.billingMode) && (
            <button onClick={() => setShowDepositForm(true)} className="bg-white/20 hover:bg-white/30 px-4 py-2 rounded-lg flex items-center gap-2 text-sm">
              <DollarSign className="w-4 h-4" /> Collect Payment
            </button>
          )}
        </div>
      </div>

      {/* Tabs */}
      <div className="workspace-tabs" role="tablist" aria-label="Access links and credits">
        <button id="access-tab-links" role="tab" aria-selected={tab === 'links'} aria-controls="access-tabpanel" tabIndex={tab === 'links' ? 0 : -1}
          onClick={() => setTab('links')} onKeyDown={event => {
            if (event.key === 'ArrowRight') { event.preventDefault(); setTab('ledger'); document.getElementById('access-tab-ledger')?.focus(); }
          }} className="workspace-tab">
          Access Links
        </button>
        <button id="access-tab-ledger" role="tab" aria-selected={tab === 'ledger'} aria-controls="access-tabpanel" tabIndex={tab === 'ledger' ? 0 : -1}
          onClick={() => setTab('ledger')} onKeyDown={event => {
            if (event.key === 'ArrowLeft') { event.preventDefault(); setTab('links'); document.getElementById('access-tab-links')?.focus(); }
          }} className="workspace-tab">
          Ledger Transactions
        </button>
      </div>

      <div id="access-tabpanel" role="tabpanel" aria-labelledby={`access-tab-${tab}`} tabIndex={0} className="min-w-0">
      {tab === 'links' && (
        <div className="space-y-4">
          <div className="flex justify-end">
            <button onClick={() => setShowLinkForm(true)} className="bg-blue-600 text-white px-4 py-2 rounded-lg flex items-center gap-2 text-sm hover:bg-blue-700">
              <Plus className="w-4 h-4" /> Generate Link
            </button>
          </div>
          <div className="bg-white rounded-lg border overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="bg-gray-50 text-left">
                <tr>
                  <th className="p-3">Name</th>
                  <th className="p-3">Valid Period</th>
                  <th className="p-3">Uses</th>
                  <th className="p-3">Shift / Meal Types</th>
                  <th className="p-3">Status</th>
                  <th className="p-3 text-right">Actions</th>
                </tr>
              </thead>
              <tbody>
                {links.map(link => (
                  <tr key={link.id} className="border-t hover:bg-gray-50">
                    <td className="p-3 font-medium">{link.name || 'Unnamed Link'}</td>
                    <td className="p-3 text-xs">{link.validFrom} → {link.validTo}</td>
                    <td className="p-3">{link.currentUses}{link.maxUses ? ` / ${link.maxUses}` : ''}</td>
                    <td className="p-3">
                      {link.targetShift && <span className="text-xs bg-blue-50 text-blue-700 px-1.5 py-0.5 rounded-sm mr-1">{link.targetShift}</span>}
                      <span className="text-xs text-gray-500">{link.allowedMealTypes}</span>
                    </td>
                    <td className="p-3">
                      <span className={`px-2 py-0.5 rounded-sm text-xs ${link.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-600'}`}>
                        {link.isActive ? 'Active' : 'Inactive'}
                      </span>
                    </td>
                    <td className="p-3 text-right">
                      <div className="flex justify-end gap-1">
                        <button onClick={() => void copyLink(link)} className="p-1.5 text-gray-400 hover:text-blue-600" title={copiedLinkId === link.id ? 'Copied URL' : 'Copy URL'}><Copy className="w-4 h-4" /></button>
                        {link.isActive && (
                          <button onClick={() => handleDeactivate(link.id)} className="p-1.5 text-gray-400 hover:text-red-600" title="Deactivate"><XCircle className="w-4 h-4" /></button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
                {links.length === 0 && (
                  <tr><td colSpan={6} className="p-6 text-center text-gray-500">No access links generated</td></tr>
                )}
              </tbody>
            </table>
          </div>
          <section aria-labelledby="admin-dashboard-links-title" className="space-y-4 rounded-lg border bg-white p-4 sm:p-5">
            <div className="flex flex-wrap items-start justify-between gap-4">
              <div>
                <h2 id="admin-dashboard-links-title" className="flex items-center gap-2 text-base font-semibold">
                  <ShieldCheck className="h-4 w-4 text-blue-700" />
                  Entity admin dashboard
                </h2>
                <p className="mt-1 max-w-2xl text-sm text-gray-600">
                  Enter the group admin&apos;s contact details. The email is saved to this entity and used for verification. Links expire after 90 days and can be revoked here.
                </p>
              </div>
            </div>

            <form onSubmit={event => { event.preventDefault(); void createAdminLink(); }} className="grid gap-3 sm:grid-cols-2">
              <label className="block text-sm font-medium text-gray-700">
                Group admin name
                <input value={entityContact.adminName ?? ''} onChange={event => setEntityContact(current => ({ ...current, adminName: event.target.value }))}
                  className="mt-1 w-full rounded-md border px-3 py-2 text-sm" autoComplete="name" />
              </label>
              <label className="block text-sm font-medium text-gray-700">
                Group admin email *
                <input required type="email" value={entityContact.adminEmail ?? ''} onChange={event => setEntityContact(current => ({ ...current, adminEmail: event.target.value }))}
                  className="mt-1 w-full rounded-md border px-3 py-2 text-sm" autoComplete="email" />
              </label>
              <label className="block text-sm font-medium text-gray-700">
                Group admin phone
                <input type="tel" value={entityContact.adminPhone ?? ''} onChange={event => setEntityContact(current => ({ ...current, adminPhone: event.target.value }))}
                  className="mt-1 w-full rounded-md border px-3 py-2 text-sm" autoComplete="tel" />
              </label>
              <label className="block text-sm font-medium text-gray-700">
                Contact address
                <textarea value={entityContact.contactAddress ?? ''} onChange={event => setEntityContact(current => ({ ...current, contactAddress: event.target.value }))}
                  maxLength={500} rows={2} className="mt-1 w-full rounded-md border px-3 py-2 text-sm" />
              </label>
              <div className="sm:col-span-2">
                <button
                  type="submit"
                  disabled={creatingAdminLink}
                  className="inline-flex items-center gap-2 rounded-lg bg-blue-600 px-4 py-2 text-sm text-white hover:bg-blue-700 disabled:opacity-50"
                >
                  <Plus className="h-4 w-4" />
                  {creatingAdminLink ? 'Generating...' : 'Save contact and generate dashboard link'}
                </button>
              </div>
            </form>

            {issuedAdminLink && (
              <div className="space-y-2 rounded-lg border border-blue-200 bg-blue-50 p-3">
                <p className="text-sm font-medium text-blue-950">
                  {copiedAdminLink ? 'Link copied. Save it now; it is only shown once.' : 'Save this link now; it is only shown once.'}
                </p>
                <div className="flex flex-col gap-2 sm:flex-row">
                  <input
                    aria-label="New entity admin dashboard link"
                    readOnly
                    value={issuedAdminLink.url}
                    onFocus={event => event.currentTarget.select()}
                    className="min-w-0 flex-1 rounded-md border border-blue-200 bg-white px-3 py-2 text-xs text-gray-800"
                  />
                  <button
                    type="button"
                    onClick={() => void copyIssuedAdminLink()}
                    className="inline-flex shrink-0 items-center justify-center gap-2 rounded-md border border-blue-300 bg-white px-3 py-2 text-sm font-medium text-blue-800 hover:bg-blue-100"
                  >
                    <Copy className="h-4 w-4" />
                    Copy link
                  </button>
                </div>
              </div>
            )}

            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead className="bg-gray-50 text-left">
                  <tr>
                    <th className="p-3">Created</th>
                    <th className="p-3">Expires</th>
                    <th className="p-3">Status</th>
                    <th className="p-3 text-right">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {adminLinks.map(link => {
                    const active = !link.revokedAt && new Date(link.expiresAt).getTime() > Date.now();
                    return (
                      <tr key={link.id} className="border-t">
                        <td className="p-3">{new Date(link.createdAt).toLocaleDateString()}</td>
                        <td className="p-3">{new Date(link.expiresAt).toLocaleDateString()}</td>
                        <td className="p-3">
                          <span className={`rounded px-2 py-0.5 text-xs ${active ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-600'}`}>
                            {active ? 'Active' : link.revokedAt ? 'Revoked' : 'Expired'}
                          </span>
                        </td>
                        <td className="p-3 text-right">
                          {active && (
                            <button
                              type="button"
                              onClick={() => void revokeAdminLink(link.id)}
                              className="inline-flex items-center gap-1 rounded px-2 py-1 text-sm text-red-700 hover:bg-red-50"
                            >
                              <XCircle className="h-4 w-4" />
                              Revoke
                            </button>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                  {adminLinks.length === 0 && (
                    <tr><td colSpan={4} className="p-5 text-center text-gray-500">No admin dashboard links have been generated.</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      )}

      {tab === 'ledger' && (
        <div className="bg-white rounded-lg border overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="bg-gray-50 text-left">
              <tr>
                <th className="p-3">Date</th>
                <th className="p-3">Type</th>
                <th className="p-3">Description</th>
                <th className="p-3">Payment method</th>
                <th className="p-3">Due</th>
                <th className="p-3 text-right">Amount</th>
                <th className="p-3 text-right">Balance</th>
                <th className="p-3">By</th>
              </tr>
            </thead>
            <tbody>
              {ledger.map(entry => (
                <tr key={entry.id} className="border-t hover:bg-gray-50">
                  <td className="p-3 text-xs">{new Date(entry.createdAt).toLocaleString()}</td>
                  <td className="p-3">
                    <span className={`px-2 py-0.5 rounded text-xs ${
                      entry.transactionType === 'DEPOSIT' ? 'bg-green-100 text-green-800' :
                      entry.transactionType === 'REFUND' ? 'bg-blue-100 text-blue-800' :
                      'bg-red-100 text-red-800'
                    }`}>{entry.transactionType}</span>
                  </td>
                  <td className="p-3">{entry.description || '—'}</td>
                  <td className="p-3 text-xs">{entry.paymentMethod ?? '—'}</td>
                  <td className="p-3 text-xs">{entry.paymentDueAt ? new Date(entry.paymentDueAt).toLocaleDateString() : '—'}</td>
                  <td className={`p-3 text-right font-medium ${
                    entry.transactionType === 'DEPOSIT' || entry.transactionType === 'REFUND' ? 'text-green-600' : 'text-red-600'
                  }`}>
                    {entry.transactionType === 'DEPOSIT' || entry.transactionType === 'REFUND' ? '+' : '-'}{entry.currency} {Math.abs(entry.amount).toFixed(2)}
                  </td>
                  <td className="p-3 text-right">{entry.currency} {entry.runningBalance.toFixed(2)}</td>
                  <td className="p-3 text-xs text-gray-500">{entry.initiatedBy}</td>
                </tr>
              ))}
              {ledger.length === 0 && (
                <tr><td colSpan={8} className="p-6 text-center text-gray-500">No transactions yet</td></tr>
              )}
            </tbody>
          </table>
        </div>
      )}
      </div>

      {showLinkForm && <GenerateLinkModal entityId={entityId!} mealTypes={mealTypes.filter(option => option.isActive)} onClose={() => setShowLinkForm(false)} onCreated={() => { loadData(); setShowLinkForm(false); }} />}
      {showDepositForm && <DepositModal entityId={entityId!} currency={currency ?? ''} onClose={() => setShowDepositForm(false)} onDeposited={() => { loadData(); setShowDepositForm(false); }} />}
    </div>
  );
}

function GenerateLinkModal({ entityId, mealTypes, onClose, onCreated }: { entityId: string; mealTypes: MealTypeOption[]; onClose: () => void; onCreated: () => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const [form, setForm] = useState({
    name: '',
    validFrom: new Date().toISOString().split('T')[0],
    validTo: new Date(Date.now() + 7 * 86400000).toISOString().split('T')[0],
    maxUses: null as number | null,
    targetShift: '',
    allowedMealTypes: mealTypes.map(option => option.code),
  });
  const [saving, setSaving] = useState(false);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    try {
      await api.post(`/meal-booking/entities/${entityId}/access-links`, {
        ...form,
        allowedMealTypes: form.allowedMealTypes.join(','),
        name: form.name || null,
        maxUses: form.maxUses,
        targetShift: form.targetShift || null,
      });
      onCreated();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setSaving(false); }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="generate-link-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-md sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="generate-link-title" className="text-lg font-bold mb-4">Generate Access Link</h2>
        <form onSubmit={handleSubmit} className="space-y-3">
          <div>
            <label className="block text-sm font-medium mb-1">Link Name (optional)</label>
            <input value={form.name} onChange={e => setForm(p => ({ ...p, name: e.target.value }))}
              className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. Week 34 Staff Ordering" />
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">Valid From</label>
              <input type="date" value={form.validFrom} onChange={e => setForm(p => ({ ...p, validFrom: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
            <div><label className="block text-sm font-medium mb-1">Valid To</label>
              <input type="date" value={form.validTo} onChange={e => setForm(p => ({ ...p, validTo: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">Max Uses (blank=unlimited)</label>
              <input type="number" value={form.maxUses ?? ''} onChange={e => setForm(p => ({ ...p, maxUses: e.target.value ? +e.target.value : null }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Unlimited" /></div>
            <div><label className="block text-sm font-medium mb-1">Target Shift</label>
              <input value={form.targetShift} onChange={e => setForm(p => ({ ...p, targetShift: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. DAY_SHIFT" /></div>
          </div>
          <fieldset>
            <legend className="block text-sm font-medium mb-2">Allowed Meal Types</legend>
            <div className="flex flex-wrap gap-3">
              {mealTypes.map(option => (
                <label key={option.id} className="flex items-center gap-2 text-sm">
                  <input
                    type="checkbox"
                    checked={form.allowedMealTypes.includes(option.code)}
                    onChange={event => setForm(current => ({
                      ...current,
                      allowedMealTypes: event.target.checked
                        ? [...current.allowedMealTypes, option.code]
                        : current.allowedMealTypes.filter(code => code !== option.code),
                    }))}
                  />
                  {option.displayName}
                </label>
              ))}
            </div>
          </fieldset>
          <div className="flex justify-end gap-3 pt-2">
            <button type="button" onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
            <button type="submit" disabled={saving || form.allowedMealTypes.length === 0} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
              {saving ? 'Generating...' : 'Generate Link'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}

function DepositModal({ entityId, currency, onClose, onDeposited }: { entityId: string; currency: string; onClose: () => void; onDeposited: () => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const [partners, setPartners] = useState<Array<{ code: string; accountType: string; name: string | null }>>([]);
  const [paymentType, setPaymentType] = useState<'momo' | 'card'>('momo');
  const [form, setForm] = useState({
    amount: '',
    partnerCode: '',
    phone: '',
    cardNumber: '',
    accountName: '',
    email: '',
    expiryMonth: '',
    expiryYear: '',
    cvv: '',
  });
  const [topUpId, setTopUpId] = useState('');
  const [topUpStatus, setTopUpStatus] = useState('');
  const [accountingPending, setAccountingPending] = useState(false);
  const [accountingWarning, setAccountingWarning] = useState('');
  const [redirectHtml, setRedirectHtml] = useState('');
  const [redirectUrl, setRedirectUrl] = useState('');
  const [loadingPartners, setLoadingPartners] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    api.get<Array<{ code: string; accountType: string; name: string | null }>>(
      `/meal-booking/entities/${entityId}/collection-partners`,
    ).then(setPartners)
      .catch(err => setError(err instanceof Error ? err.message : 'Could not load payment providers.'))
      .finally(() => setLoadingPartners(false));
  }, [entityId]);

  const filteredPartners = partners.filter(partner => partner.accountType.toLowerCase() === paymentType);

  useEffect(() => {
    if (!topUpId || topUpStatus !== 'PENDING') return;
    const timer = window.setInterval(() => {
      api.post<{ status: string; failureReason: string | null; accountingPending: boolean }>(
        `/meal-booking/entities/${entityId}/top-ups/${topUpId}/refresh`,
      ).then(updated => {
        setTopUpStatus(updated.status);
        setAccountingPending(updated.accountingPending);
        if (updated.status === 'SUCCEEDED') onDeposited();
        if (updated.status === 'FAILED') setError(updated.failureReason || 'The payment provider declined the payment.');
      }).catch(err => setError(err instanceof Error ? err.message : 'Could not refresh payment status.'));
    }, 5000);
    return () => window.clearInterval(timer);
  }, [entityId, onDeposited, topUpId, topUpStatus]);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError('');
    try {
      const partner = filteredPartners.find(item => item.code === form.partnerCode);
      if (!partner) throw new Error('Choose an active card or mobile-money provider.');
      const payment = await api.post<{
        id: string;
        status: string;
        clientSecret: string | null;
        redirectHtml: string | null;
        accountingPending: boolean;
        accountingWarning: string | null;
      }>(`/meal-booking/entities/${entityId}/top-ups`, {
        amount: Number(form.amount),
        collectionDetails: {
          partnerCode: partner.code,
          accountNumber: paymentType === 'card' ? form.cardNumber.replace(/\s/g, '') : form.phone.trim(),
          accountName: form.accountName.trim() || null,
          email: form.email.trim() || null,
          narration: 'Group meal payment',
          expiryDateMonth: paymentType === 'card' ? Number(form.expiryMonth) : 0,
          expiryDateYear: paymentType === 'card' ? Number(form.expiryYear) : 0,
          cvv: paymentType === 'card' ? form.cvv : null,
          channel: paymentType === 'card' ? 'card' : 'mobile_money',
        },
      });
      setTopUpId(payment.id);
      setTopUpStatus(payment.status);
      setAccountingPending(payment.accountingPending);
      setAccountingWarning(payment.accountingWarning || '');
      setRedirectUrl(payment.clientSecret || '');
      setRedirectHtml(payment.redirectHtml || '');
      setForm(current => ({ ...current, cardNumber: '', cvv: '', expiryMonth: '', expiryYear: '' }));
      if (payment.status === 'SUCCEEDED') onDeposited();
    } catch (err) { setError(err instanceof Error ? err.message : 'Could not start payment. Please try again.'); }
    finally { setSaving(false); }
  }

  const fieldClass = 'mt-1 w-full rounded-lg border px-3 py-2 text-sm';

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="deposit-funds-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-lg sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="deposit-funds-title" className="text-lg font-bold mb-2">Collect payment</h2>
        <p className="mb-4 text-sm text-gray-600">The payer is charged by the configured Eganow payment provider. The group balance updates only after payment is verified.</p>
        {error && <p role="alert" className="mb-3 rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</p>}
        {topUpStatus && <p role="status" className={`mb-3 rounded-lg p-3 text-sm ${accountingPending ? 'bg-amber-50 text-amber-900' : 'bg-blue-50 text-blue-900'}`}>
          Payment status: {topUpStatus === 'PENDING' ? 'Awaiting provider confirmation' : topUpStatus}
          {accountingPending && ` · Finance journal pending: ${accountingWarning || 'run reconciliation in Integrations & operations.'}`}
        </p>}
        {redirectUrl && <a className="mb-3 inline-flex text-sm font-medium text-blue-700 underline" href={redirectUrl} target="_blank" rel="noreferrer">Continue to secure payment</a>}
        {redirectHtml && <iframe title="Secure payment verification" sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation" srcDoc={redirectHtml} className="mb-3 h-72 w-full rounded-md border" />}
        <form onSubmit={handleSubmit} className="space-y-3">
          <div>
            <label className="block text-sm font-medium mb-1">Amount ({currency}) *</label>
            <input type="number" min="0.01" step="0.01" required value={form.amount} onChange={e => setForm(current => ({ ...current, amount: e.target.value }))}
              className={fieldClass} placeholder="0.00" />
          </div>
          <div className="flex gap-2">
            {(['momo', 'card'] as const).map(type => <button key={type} type="button" aria-pressed={paymentType === type}
              onClick={() => { setPaymentType(type); setForm(current => ({ ...current, partnerCode: '' })); }}
              className={`rounded-lg border px-3 py-2 text-sm ${paymentType === type ? 'border-blue-600 bg-blue-50 text-blue-800' : 'border-gray-300 text-gray-700'}`}>
              {type === 'momo' ? 'Mobile money' : 'Card'}
            </button>)}
          </div>
          {loadingPartners ? <p className="text-sm text-gray-600">Loading payment providers…</p> : partners.length === 0 ? (
            <p className="rounded-lg bg-amber-50 p-3 text-sm text-amber-900">No card or mobile-money providers are configured for this tenant.</p>
          ) : <>
            <label className="block text-sm font-medium">Payment provider
              <select required value={form.partnerCode} onChange={event => setForm(current => ({ ...current, partnerCode: event.target.value }))} className={fieldClass}>
                <option value="">Choose provider</option>
                {filteredPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
              </select>
            </label>
            {paymentType === 'momo' ? (
              <label className="block text-sm font-medium">Mobile-money number
                <input required type="tel" autoComplete="tel" value={form.phone} onChange={event => setForm(current => ({ ...current, phone: event.target.value }))} className={fieldClass} />
              </label>
            ) : <>
              <label className="block text-sm font-medium">Card number
                <input required inputMode="numeric" autoComplete="cc-number" value={form.cardNumber} onChange={event => setForm(current => ({ ...current, cardNumber: event.target.value }))} className={fieldClass} />
              </label>
              <label className="block text-sm font-medium">Name on card
                <input required autoComplete="cc-name" value={form.accountName} onChange={event => setForm(current => ({ ...current, accountName: event.target.value }))} className={fieldClass} />
              </label>
              <div className="grid grid-cols-3 gap-2">
                <label className="block text-sm font-medium">Expiry month
                  <input required type="number" min="1" max="12" autoComplete="cc-exp-month" value={form.expiryMonth} onChange={event => setForm(current => ({ ...current, expiryMonth: event.target.value }))} className={fieldClass} />
                </label>
                <label className="block text-sm font-medium">Expiry year
                  <input required type="number" min="2025" max="2100" autoComplete="cc-exp-year" value={form.expiryYear} onChange={event => setForm(current => ({ ...current, expiryYear: event.target.value }))} className={fieldClass} />
                </label>
                <label className="block text-sm font-medium">CVV
                  <input required type="password" inputMode="numeric" autoComplete="cc-csc" value={form.cvv} onChange={event => setForm(current => ({ ...current, cvv: event.target.value }))} className={fieldClass} />
                </label>
              </div>
            </>}
            <label className="block text-sm font-medium">Receipt email (optional)
              <input type="email" autoComplete="email" value={form.email} onChange={event => setForm(current => ({ ...current, email: event.target.value }))} className={fieldClass} />
            </label>
            <p className="text-xs text-gray-500">Card details are sent to the payment provider and are not saved by this dashboard.</p>
          </>}
          <div className="flex justify-end gap-3 pt-2">
            <button type="button" onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
            <button type="submit" disabled={saving || loadingPartners || !filteredPartners.length || topUpStatus === 'PENDING'} className="px-4 py-2 bg-green-600 text-white rounded-lg text-sm hover:bg-green-700 disabled:opacity-50">
              {saving ? 'Starting payment…' : 'Start payment'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}
