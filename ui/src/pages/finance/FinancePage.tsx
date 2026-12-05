import { useCallback, useEffect, useMemo, useState } from 'react';
import { BookOpen, Check, LockKeyhole, Plus, RotateCcw, Trash2 } from 'lucide-react';
import {
  financeApi,
  venuesApi,
  type FinanceAccountDto,
  type FinanceExchangeRateDto,
  type FinanceJournalDto,
  type FinancePeriodDto,
  type FinanceSettingsDto,
  type TrialBalanceDto,
  type VenueDto,
} from '../../lib/services';
import { useAuth } from '../../hooks/useAuth';
import { EmptyState, LoadingSpinner } from '../../components/shared';
import { FinanceWorkflows } from './FinanceWorkflows';

type FinanceTab = 'ledger' | 'accounts' | 'periods' | 'fx' | 'trial-balance' | 'workflows';
type JournalLineForm = { accountId: string; debit: string; credit: string; memo: string };

function localDate(value = new Date()) {
  const year = value.getFullYear();
  const month = String(value.getMonth() + 1).padStart(2, '0');
  const day = String(value.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

export function FinancePage() {
  const { user } = useAuth();
  const [tab, setTab] = useState<FinanceTab>('ledger');
  const [selectedVenueId, setSelectedVenueId] = useState('');
  const [venues, setVenues] = useState<VenueDto[]>([]);
  const [accounts, setAccounts] = useState<FinanceAccountDto[]>([]);
  const [periods, setPeriods] = useState<FinancePeriodDto[]>([]);
  const [journals, setJournals] = useState<FinanceJournalDto[]>([]);
  const [journalPage, setJournalPage] = useState(1);
  const [journalTotalPages, setJournalTotalPages] = useState(0);
  const [settings, setSettings] = useState<FinanceSettingsDto | null>(null);
  const [rates, setRates] = useState<FinanceExchangeRateDto[]>([]);
  const [currencies, setCurrencies] = useState<{ code: string; name: string; minorUnits: string }[]>([]);
  const [trialBalance, setTrialBalance] = useState<TrialBalanceDto | null>(null);
  const today = localDate();
  const [trialFrom, setTrialFrom] = useState(`${new Date().getFullYear()}-01-01`);
  const [trialTo, setTrialTo] = useState(today);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [accountForm, setAccountForm] = useState({
    code: '', name: '', accountType: 'Asset', normalBalance: 'Debit', parentId: '',
  });
  const [periodForm, setPeriodForm] = useState({ periodStart: '', periodEnd: '' });
  const [journalForm, setJournalForm] = useState({
    journalDate: today, description: '',
    lines: [
      { accountId: '', debit: '', credit: '', memo: '' },
      { accountId: '', debit: '', credit: '', memo: '' },
    ] as JournalLineForm[],
  });
  const [settingsForm, setSettingsForm] = useState<FinanceSettingsDto | null>(null);
  const [rateForm, setRateForm] = useState({
    sourceCurrencyCode: '',
    rate: '',
    effectiveFrom: today,
    rateSource: 'Manual',
  });
  const [reopeningPeriodId, setReopeningPeriodId] = useState<string | null>(null);
  const [reopenReason, setReopenReason] = useState('');
  const [reversingJournalId, setReversingJournalId] = useState<string | null>(null);
  const [reversalDate, setReversalDate] = useState(today);
  const [reversalReason, setReversalReason] = useState('');

  const load = useCallback(async (requestedJournalPage = journalPage) => {
    setError(null);
    try {
      const [venueRows, accountRows, periodRows, journalRows, financeSettings, rateRows, currencyRows] =
        await Promise.all([
          venuesApi.list(),
          financeApi.accounts(selectedVenueId || undefined),
          financeApi.periods(),
          financeApi.journals({ venueId: selectedVenueId || undefined, page: requestedJournalPage, pageSize: 50 }),
          financeApi.settings(),
          financeApi.exchangeRates(),
          financeApi.currencies(),
        ]);
      setVenues(venueRows);
      setAccounts(accountRows);
      setPeriods(periodRows);
      setJournals(journalRows.items);
      setJournalPage(journalRows.page);
      setJournalTotalPages(journalRows.totalPages);
      setSettings(financeSettings);
      setSettingsForm(financeSettings);
      setRates(rateRows);
      setCurrencies(currencyRows);
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Finance data could not be loaded.');
    } finally {
      setLoading(false);
    }
  }, [selectedVenueId, journalPage]);

  useEffect(() => { void load(); }, [load]);

  const accountById = useMemo(() => new Map(accounts.map(account => [account.id, account])), [accounts]);
  const scopedAccounts = useMemo(
    () => accounts.filter(account => account.venueId === null || account.venueId === selectedVenueId),
    [accounts, selectedVenueId],
  );
  const tenantAccounts = useMemo(
    () => accounts.filter(account => account.venueId === null),
    [accounts],
  );

  const runAction = async (action: () => Promise<unknown>, successMessage: string) => {
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      setNotice(successMessage);
      setJournalPage(1);
      await load(1);
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Finance operation failed.');
    } finally {
      setSaving(false);
    }
  };

  const createAccount = () => runAction(async () => {
    await financeApi.createAccount({
      venueId: selectedVenueId || null,
      code: accountForm.code.trim(),
      name: accountForm.name.trim(),
      accountType: accountForm.accountType,
      normalBalance: accountForm.normalBalance,
      parentId: accountForm.parentId || null,
    });
    setAccountForm({ code: '', name: '', accountType: 'Asset', normalBalance: 'Debit', parentId: '' });
  }, 'Account created.');

  const createPeriod = () => runAction(async () => {
    await financeApi.createPeriod(periodForm.periodStart, periodForm.periodEnd, null);
    setPeriodForm({ periodStart: '', periodEnd: '' });
  }, 'Accounting period created.');

  const createJournal = () => runAction(async () => {
    const lines = journalForm.lines.map(line => ({
      accountId: line.accountId,
      debit: Number(line.debit || 0),
      credit: Number(line.credit || 0),
      memo: line.memo || null,
    }));
    const draft = await financeApi.createJournalDraft({
      idempotencyKey: crypto.randomUUID(),
      journalDate: journalForm.journalDate,
      venueId: selectedVenueId || null,
      description: journalForm.description || null,
      lines,
    });
    try {
      await financeApi.postJournal(draft.id);
    } catch (caught) {
      await load(1);
      const message = caught instanceof Error ? caught.message : 'Unknown posting error.';
      throw new Error(`Draft journal ${draft.id} was saved but could not be posted: ${message}`);
    }
    setJournalForm({
      journalDate: localDate(),
      description: '',
      lines: [
        { accountId: '', debit: '', credit: '', memo: '' },
        { accountId: '', debit: '', credit: '', memo: '' },
      ],
    });
  }, 'Journal posted.');

  const saveSettings = () => {
    if (!settingsForm) return;
    return runAction(() => financeApi.updateSettings(settingsForm), 'Finance settings saved.');
  };

  const createRate = () => runAction(async () => {
    if (!settings) throw new Error('Finance settings are unavailable.');
    await financeApi.createExchangeRate({
      sourceCurrencyCode: rateForm.sourceCurrencyCode,
      targetCurrencyCode: settings.baseCurrencyCode,
      rate: Number(rateForm.rate),
      effectiveFrom: rateForm.effectiveFrom,
      rateSource: rateForm.rateSource,
    });
    setRateForm({ sourceCurrencyCode: '', rate: '', effectiveFrom: localDate(), rateSource: 'Manual' });
  }, 'Exchange rate submitted for approval.');

  const runTrialBalance = () => runAction(async () => {
    setTrialBalance(await financeApi.trialBalance(trialFrom, trialTo, selectedVenueId || undefined));
  }, 'Trial balance refreshed.');

  const createReversal = (journalId: string) => runAction(async () => {
    await financeApi.reverseJournal(journalId, {
      idempotencyKey: crypto.randomUUID(),
      reversalDate,
      reason: reversalReason.trim(),
    });
    setReversingJournalId(null);
    setReversalReason('');
  }, 'Reversal journal posted.');

  if (loading) return <LoadingSpinner message="Loading finance workspace..." />;

  const tabItems: { key: FinanceTab; label: string }[] = [
    { key: 'ledger', label: 'Journal ledger' },
    { key: 'accounts', label: 'Chart of accounts' },
    { key: 'periods', label: 'Accounting periods' },
    { key: 'fx', label: 'FX & settings' },
    { key: 'trial-balance', label: 'Trial balance' },
    { key: 'workflows', label: 'AR/AP & banking' },
  ];

  return (
    <div className="space-y-6">
      <header className="flex flex-col gap-3 md:flex-row md:items-end md:justify-between">
        <div>
          <h1 className="text-2xl font-bold text-gray-900">Finance</h1>
          <p className="mt-1 text-sm text-gray-500">Tenant ledger currency: {settings?.baseCurrencyCode ?? 'Not configured'}</p>
        </div>
        <label className="flex items-center gap-2 text-sm text-gray-600">
          Property scope
          <select className="input-field w-auto" value={selectedVenueId} onChange={event => { setSelectedVenueId(event.target.value); setJournalPage(1); }}>
            <option value="">All properties / tenant-wide</option>
            {venues.map(venue => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
          </select>
        </label>
      </header>

      {error && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}
      {notice && <div role="status" className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-700">{notice}</div>}

      <div className="workspace-tabs" role="tablist" aria-label="Finance workspace sections">
        {tabItems.map((item, index) => (
          <button
            key={item.key}
            id={`finance-tab-${item.key}`}
            type="button"
            role="tab"
            aria-selected={tab === item.key}
            aria-controls="finance-tabpanel"
            tabIndex={tab === item.key ? 0 : -1}
            onClick={() => setTab(item.key)}
            onKeyDown={event => {
              const nextIndex = event.key === 'ArrowRight' ? (index + 1) % tabItems.length
                : event.key === 'ArrowLeft' ? (index - 1 + tabItems.length) % tabItems.length
                  : event.key === 'Home' ? 0 : event.key === 'End' ? tabItems.length - 1 : -1;
              if (nextIndex < 0) return;
              event.preventDefault();
              const nextTab = tabItems[nextIndex];
              if (!nextTab) return;
              setTab(nextTab.key);
              document.getElementById(`finance-tab-${nextTab.key}`)?.focus();
            }}
            className="workspace-tab"
          >
            {item.label}
          </button>
        ))}
      </div>

      <div id="finance-tabpanel" role="tabpanel" aria-labelledby={`finance-tab-${tab}`} tabIndex={0} className="min-w-0">
      {tab === 'ledger' && (
        <section className="space-y-5">
          <div className="card space-y-4 p-5">
            <h2 className="font-semibold">Create and post journal</h2>
            <div className="grid gap-3 md:grid-cols-2">
              <label className="text-sm">Journal date
                <input className="input-field mt-1" type="date" value={journalForm.journalDate} onChange={event => setJournalForm(form => ({ ...form, journalDate: event.target.value }))} />
              </label>
              <label className="text-sm">Description
                <input className="input-field mt-1" value={journalForm.description} onChange={event => setJournalForm(form => ({ ...form, description: event.target.value }))} />
              </label>
            </div>
            <div className="space-y-2">
              {journalForm.lines.map((line, index) => (
                <div key={index} className="grid items-end gap-2 md:grid-cols-[2fr_1fr_1fr_2fr_auto]">
                  <label className="text-xs text-gray-600">Account
                    <select className="input-field mt-1" value={line.accountId} onChange={event => setJournalForm(form => ({ ...form, lines: form.lines.map((item, i) => i === index ? { ...item, accountId: event.target.value } : item) }))}>
                      <option value="">Select account</option>
                      {scopedAccounts.filter(account => account.isActive).map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
                    </select>
                  </label>
                  <label className="text-xs text-gray-600">Debit
                    <input className="input-field mt-1" type="number" min="0" step="0.0001" value={line.debit} onChange={event => setJournalForm(form => ({ ...form, lines: form.lines.map((item, i) => i === index ? { ...item, debit: event.target.value, credit: event.target.value ? '' : item.credit } : item) }))} />
                  </label>
                  <label className="text-xs text-gray-600">Credit
                    <input className="input-field mt-1" type="number" min="0" step="0.0001" value={line.credit} onChange={event => setJournalForm(form => ({ ...form, lines: form.lines.map((item, i) => i === index ? { ...item, credit: event.target.value, debit: event.target.value ? '' : item.debit } : item) }))} />
                  </label>
                  <label className="text-xs text-gray-600">Memo
                    <input className="input-field mt-1" value={line.memo} onChange={event => setJournalForm(form => ({ ...form, lines: form.lines.map((item, i) => i === index ? { ...item, memo: event.target.value } : item) }))} />
                  </label>
                  <button type="button" className="btn-ghost px-2" aria-label="Remove line" disabled={journalForm.lines.length <= 2} onClick={() => setJournalForm(form => ({ ...form, lines: form.lines.filter((_, i) => i !== index) }))}><Trash2 size={16} /></button>
                </div>
              ))}
            </div>
            <div className="flex flex-wrap justify-between gap-2">
              <button type="button" className="btn-secondary" onClick={() => setJournalForm(form => ({ ...form, lines: [...form.lines, { accountId: '', debit: '', credit: '', memo: '' }] }))}><Plus size={16} className="mr-1" /> Add line</button>
              <button type="button" className="btn-primary" disabled={saving || accounts.length === 0} onClick={createJournal}>Post journal</button>
            </div>
          </div>

          <div className="card overflow-x-auto">
            <div className="border-b border-gray-100 p-5"><h2 className="font-semibold">Journal entries</h2></div>
            {journals.length === 0 ? <EmptyState icon={<BookOpen size={36} />} title="No journal entries" description="Create a balanced entry once an open accounting period and chart of accounts are configured." /> : (
              <>
              <table className="w-full text-left text-sm">
                <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Date</th><th className="px-5 py-3">Description</th><th className="px-5 py-3">Currency</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Actions</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {journals.map(journal => (
                    <tr key={journal.id}>
                      <td className="px-5 py-3">{journal.journalDate}</td>
                      <td className="px-5 py-3">{journal.description || journal.sourceType}</td>
                      <td className="px-5 py-3">{journal.currencyCode || settings?.baseCurrencyCode}</td>
                      <td className="px-5 py-3"><span className="badge bg-gray-100 text-gray-700">{journal.status}</span></td>
                      <td className="px-5 py-3">
                        <div className="flex flex-wrap gap-2">
                          {journal.status === 'Draft' && <button className="text-xs font-medium text-green-700" disabled={saving} onClick={() => runAction(() => financeApi.postJournal(journal.id), 'Journal posted.')}><Check size={14} className="mr-1 inline" />Post</button>}
                          {journal.status === 'Draft' && <button className="text-xs font-medium text-red-700" disabled={saving} onClick={() => runAction(() => financeApi.deleteJournalDraft(journal.id), 'Draft deleted.')}><Trash2 size={14} className="mr-1 inline" />Delete</button>}
                          {journal.status === 'Posted' && !journal.reversalOfId && <button className="text-xs font-medium text-amber-700" onClick={() => { setReversingJournalId(journal.id); setReversalReason(''); }}><RotateCcw size={14} className="mr-1 inline" />Reverse</button>}
                        </div>
                        {reversingJournalId === journal.id && (
                          <div className="mt-2 flex flex-wrap gap-2">
                            <input className="input-field max-w-36" type="date" value={reversalDate} onChange={event => setReversalDate(event.target.value)} />
                            <input className="input-field min-w-48" placeholder="Reason for reversal" value={reversalReason} onChange={event => setReversalReason(event.target.value)} />
                            <button className="btn-secondary" disabled={saving || !reversalReason.trim()} onClick={() => createReversal(journal.id)}>Confirm</button>
                            <button className="btn-ghost" onClick={() => setReversingJournalId(null)}>Cancel</button>
                          </div>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <div className="flex items-center justify-between border-t border-gray-100 px-5 py-3 text-sm text-gray-600">
                <span>Page {journalPage} of {journalTotalPages}</span>
                <div className="flex gap-2">
                  <button className="btn-secondary" disabled={journalPage <= 1} onClick={() => setJournalPage(page => page - 1)}>Previous</button>
                  <button className="btn-secondary" disabled={journalPage >= journalTotalPages} onClick={() => setJournalPage(page => page + 1)}>Next</button>
                </div>
              </div>
              </>
            )}
          </div>
        </section>
      )}

      {tab === 'accounts' && (
        <section className="space-y-5">
          <div className="card grid gap-3 p-5 md:grid-cols-6">
            <input className="input-field" placeholder="Code" value={accountForm.code} onChange={event => setAccountForm(form => ({ ...form, code: event.target.value }))} />
            <input className="input-field md:col-span-2" placeholder="Account name" value={accountForm.name} onChange={event => setAccountForm(form => ({ ...form, name: event.target.value }))} />
            <select className="input-field" value={accountForm.accountType} onChange={event => setAccountForm(form => ({ ...form, accountType: event.target.value, normalBalance: ['Liability', 'Equity', 'Revenue'].includes(event.target.value) ? 'Credit' : 'Debit' }))}>
              {['Asset', 'Liability', 'Equity', 'Revenue', 'Expense'].map(type => <option key={type}>{type}</option>)}
            </select>
            <select className="input-field" value={accountForm.normalBalance} onChange={event => setAccountForm(form => ({ ...form, normalBalance: event.target.value }))}><option>Debit</option><option>Credit</option></select>
            <button type="button" className="btn-primary" disabled={saving} onClick={createAccount}>Add account</button>
            <select className="input-field md:col-span-3" value={accountForm.parentId} onChange={event => setAccountForm(form => ({ ...form, parentId: event.target.value }))}>
              <option value="">No parent</option>
              {scopedAccounts.map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
            </select>
          </div>
          <div className="card overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Code</th><th className="px-5 py-3">Account</th><th className="px-5 py-3">Type</th><th className="px-5 py-3">Normal balance</th><th className="px-5 py-3">Parent</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Action</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {accounts.map(account => <tr key={account.id}>
                  <td className="px-5 py-3 font-mono">{account.code}</td><td className="px-5 py-3">{account.name}</td><td className="px-5 py-3">{account.accountType}</td><td className="px-5 py-3">{account.normalBalance}</td><td className="px-5 py-3">{account.parentId ? accountById.get(account.parentId)?.code ?? '—' : '—'}</td><td className="px-5 py-3">{account.isActive ? 'Active' : 'Inactive'}</td>
                  <td className="px-5 py-3"><button className="text-xs font-medium text-brand-700" disabled={saving} onClick={() => runAction(() => financeApi.setAccountActive(account.id, !account.isActive), account.isActive ? 'Account deactivated.' : 'Account activated.')}>{account.isActive ? 'Deactivate' : 'Activate'}</button></td>
                </tr>)}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {tab === 'periods' && (
        <section className="space-y-5">
          <div className="card flex flex-wrap items-end gap-3 p-5">
            <label className="text-sm">Period start<input className="input-field mt-1" type="date" value={periodForm.periodStart} onChange={event => setPeriodForm(form => ({ ...form, periodStart: event.target.value }))} /></label>
            <label className="text-sm">Period end<input className="input-field mt-1" type="date" value={periodForm.periodEnd} onChange={event => setPeriodForm(form => ({ ...form, periodEnd: event.target.value }))} /></label>
            <button className="btn-primary" disabled={saving || !periodForm.periodStart || !periodForm.periodEnd} onClick={createPeriod}><Plus size={16} className="mr-1" />Create period</button>
          </div>
          <div className="card overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Start</th><th className="px-5 py-3">End</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Last reopened</th><th className="px-5 py-3">Actions</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {periods.map((period: FinancePeriodDto) => <tr key={period.id}>
                  <td className="px-5 py-3">{period.periodStart}</td><td className="px-5 py-3">{period.periodEnd}</td><td className="px-5 py-3">{period.status}</td><td className="px-5 py-3">{period.reopenedAt ? `${new Date(period.reopenedAt).toLocaleString()} — ${period.lastReopenReason ?? ''}` : '—'}</td>
                  <td className="px-5 py-3"><div className="flex flex-wrap gap-3">
                    {period.status === 'Open' && <button className="text-xs text-brand-700" disabled={saving} onClick={() => runAction(() => financeApi.closePeriod(period.id), 'Period closed.')}><LockKeyhole size={14} className="mr-1 inline" />Close</button>}
                    {period.status === 'Closed' && user?.role === 'Owner' && <button className="text-xs text-brand-700" disabled={saving} onClick={() => runAction(() => financeApi.lockPeriod(period.id), 'Period locked.')}><LockKeyhole size={14} className="mr-1 inline" />Lock</button>}
                    {(period.status === 'Closed' || period.status === 'Locked') && user?.role === 'Owner' && (
                      reopeningPeriodId === period.id ? <span className="flex gap-2">
                        <input className="input-field min-w-44" placeholder="Reason required" value={reopenReason} onChange={event => setReopenReason(event.target.value)} />
                        <button className="text-xs text-brand-700" disabled={saving || !reopenReason.trim()} onClick={() => runAction(async () => { await financeApi.reopenPeriod(period.id, reopenReason); setReopeningPeriodId(null); setReopenReason(''); }, 'Period reopened.')}>Confirm</button>
                        <button className="text-xs text-gray-500" onClick={() => setReopeningPeriodId(null)}>Cancel</button>
                      </span> : <button className="text-xs text-amber-700" onClick={() => setReopeningPeriodId(period.id)}><RotateCcw size={14} className="mr-1 inline" />Reopen</button>
                    )}
                  </div></td>
                </tr>)}
              </tbody>
            </table>
            {periods.length === 0 && <EmptyState title="No accounting periods" description="Create the tenant reporting calendar before posting journals." />}
          </div>
        </section>
      )}

      {tab === 'fx' && (
        <section className="space-y-5">
          {settingsForm && (
            <div className="card space-y-4 p-5">
              <h2 className="font-semibold">Tenant accounting settings</h2>
              <div className="grid gap-3 md:grid-cols-4">
                <label className="text-sm">Base currency<select className="input-field mt-1" value={settingsForm.baseCurrencyCode} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, baseCurrencyCode: event.target.value } : form)}>{currencies.map(currency => <option key={currency.code} value={currency.code}>{currency.code} — {currency.name}</option>)}</select></label>
                <label className="text-sm">Accounting basis<select className="input-field mt-1" value={settingsForm.accountingBasis} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, accountingBasis: event.target.value } : form)}><option>Accrual</option><option>Cash</option></select></label>
                <label className="text-sm">Fiscal year start month<select className="input-field mt-1" value={settingsForm.fiscalYearStartMonth} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, fiscalYearStartMonth: Number(event.target.value) } : form)}>{Array.from({ length: 12 }, (_, i) => <option key={i + 1} value={i + 1}>{new Date(2000, i, 1).toLocaleString(undefined, { month: 'long' })}</option>)}</select></label>
                <label className="text-sm">Fiscal year start day<input className="input-field mt-1" type="number" min="1" max="31" value={settingsForm.fiscalYearStartDay} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, fiscalYearStartDay: Number(event.target.value) } : form)} /></label>
              </div>
              <div className="grid gap-3 md:grid-cols-2">
                <label className="text-sm">Realized FX gain account<select className="input-field mt-1" value={settingsForm.realizedFxGainAccountId ?? ''} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, realizedFxGainAccountId: event.target.value || null } : form)}><option value="">Not configured</option>{tenantAccounts.filter(account => account.accountType === 'Revenue').map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}</select></label>
                <label className="text-sm">Realized FX loss account<select className="input-field mt-1" value={settingsForm.realizedFxLossAccountId ?? ''} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, realizedFxLossAccountId: event.target.value || null } : form)}><option value="">Not configured</option>{tenantAccounts.filter(account => account.accountType === 'Expense').map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}</select></label>
              </div>
              <div className="grid gap-3 md:grid-cols-2">
                <label className="text-sm">PO receive → finance behavior
                  <select className="input-field mt-1" value={settingsForm.purchaseOrderReceiveFinanceMode ?? 'Manual'} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, purchaseOrderReceiveFinanceMode: event.target.value as 'Manual' | 'AutoDraftAp' } : form)}>
                    <option value="Manual">Manual only (no automatic AP posting)</option>
                    <option value="AutoDraftAp">Auto-create draft AP invoice on PO receive</option>
                  </select>
                  <span className="mt-1 block text-xs text-gray-500">Controls receiving/inventory/procurement to finance linkage. Draft AP invoices are created for review; no automatic journal posting.</span>
                </label>
                <label className="text-sm">Verified payment → finance behavior
                  <select className="input-field mt-1" value={settingsForm.verifiedPaymentPostingMode} disabled={user?.role !== 'Owner'} onChange={event => setSettingsForm(form => form ? { ...form, verifiedPaymentPostingMode: event.target.value as 'AutoPost' | 'DraftForReview' } : form)}>
                    <option value="AutoPost">Post automatically after payment is verified</option>
                    <option value="DraftForReview">Create a draft for Finance review</option>
                  </select>
                  <span className="mt-1 block text-xs text-gray-500">Applies to new verified tenant transactions. Existing journal entries are not changed.</span>
                </label>
              </div>
              {user?.role === 'Owner' && <button className="btn-primary" disabled={saving} onClick={saveSettings}>Save settings</button>}
            </div>
          )}
          <div className="card space-y-4 p-5">
            <h2 className="font-semibold">Propose effective-dated FX rate</h2>
            <p className="text-sm text-gray-500">Rates are converted as source currency per 1 unit into the tenant base currency and cannot be used until approved.</p>
            <div className="grid gap-3 md:grid-cols-5">
              <select className="input-field" value={rateForm.sourceCurrencyCode} onChange={event => setRateForm(form => ({ ...form, sourceCurrencyCode: event.target.value }))}><option value="">Source currency</option>{currencies.filter(currency => currency.code !== settings?.baseCurrencyCode).map(currency => <option key={currency.code} value={currency.code}>{currency.code} — {currency.name}</option>)}</select>
              <input className="input-field" type="number" min="0.00000001" step="0.00000001" placeholder={`Rate to ${settings?.baseCurrencyCode ?? 'base'}`} value={rateForm.rate} onChange={event => setRateForm(form => ({ ...form, rate: event.target.value }))} />
              <input className="input-field" type="date" value={rateForm.effectiveFrom} onChange={event => setRateForm(form => ({ ...form, effectiveFrom: event.target.value }))} />
              <input className="input-field" placeholder="Rate source" value={rateForm.rateSource} onChange={event => setRateForm(form => ({ ...form, rateSource: event.target.value }))} />
              <button className="btn-primary" disabled={saving || !rateForm.sourceCurrencyCode || !rateForm.rate} onClick={createRate}>Submit for approval</button>
            </div>
          </div>
          <div className="card overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Pair</th><th className="px-5 py-3">Rate</th><th className="px-5 py-3">Effective</th><th className="px-5 py-3">Source</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Review</th></tr></thead>
              <tbody className="divide-y divide-gray-100">{rates.map(rate => <tr key={rate.id}>
                <td className="px-5 py-3">{rate.sourceCurrencyCode}/{rate.targetCurrencyCode}</td><td className="px-5 py-3">{rate.rate}</td><td className="px-5 py-3">{rate.effectiveFrom}</td><td className="px-5 py-3">{rate.rateSource}</td><td className="px-5 py-3">{rate.status}</td>
                <td className="px-5 py-3">{rate.status === 'Draft' ? <div className="flex gap-3"><button disabled={saving} className="text-xs text-green-700" onClick={() => runAction(() => financeApi.approveExchangeRate(rate.id), 'Exchange rate approved.')}><Check size={14} className="mr-1 inline" />Approve</button><button disabled={saving} className="text-xs text-red-700" onClick={() => runAction(() => financeApi.rejectExchangeRate(rate.id, 'Rejected in Finance dashboard.'), 'Exchange rate rejected.')}>Reject</button></div> : rate.reviewNote || '—'}</td>
              </tr>)}</tbody>
            </table>
            {rates.length === 0 && <EmptyState title="No FX rates" description="Submit a rate for review when a foreign-currency workflow needs it." />}
          </div>
        </section>
      )}

      {tab === 'trial-balance' && (
        <section className="space-y-5">
          <div className="card flex flex-wrap items-end gap-3 p-5">
            <label className="text-sm">From<input className="input-field mt-1" type="date" value={trialFrom} onChange={event => setTrialFrom(event.target.value)} /></label>
            <label className="text-sm">To<input className="input-field mt-1" type="date" value={trialTo} onChange={event => setTrialTo(event.target.value)} /></label>
            <button className="btn-primary" disabled={saving} onClick={runTrialBalance}>Run report</button>
          </div>
          {trialBalance && (
            <div className="card overflow-x-auto">
              <div className="border-b border-gray-100 p-5"><h2 className="font-semibold">Trial balance · {trialBalance.from} to {trialBalance.to} · {settings?.baseCurrencyCode}</h2></div>
              <table className="w-full text-left text-sm">
                <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Account</th><th className="px-5 py-3">Type</th><th className="px-5 py-3 text-right">Debit</th><th className="px-5 py-3 text-right">Credit</th></tr></thead>
                <tbody className="divide-y divide-gray-100">{trialBalance.lines.map(line => <tr key={line.accountId}><td className="px-5 py-3">{line.code} — {line.name}</td><td className="px-5 py-3">{line.accountType}</td><td className="px-5 py-3 text-right">{line.debit.toFixed(4)}</td><td className="px-5 py-3 text-right">{line.credit.toFixed(4)}</td></tr>)}</tbody>
                <tfoot className="border-t font-semibold"><tr><td className="px-5 py-3" colSpan={2}>Totals</td><td className="px-5 py-3 text-right">{trialBalance.totalDebit.toFixed(4)}</td><td className="px-5 py-3 text-right">{trialBalance.totalCredit.toFixed(4)}</td></tr></tfoot>
              </table>
              {Math.abs(trialBalance.totalDebit - trialBalance.totalCredit) > 0.00005 && <p className="p-4 text-sm text-red-700">The posted journal ledger is out of balance for this report range.</p>}
            </div>
          )}
        </section>
      )}
      {tab === 'workflows' && (
        <FinanceWorkflows
          accounts={accounts}
          currencies={currencies}
          settings={settings}
          venues={venues}
          selectedVenueId={selectedVenueId}
        />
      )}
      </div>
    </div>
  );
}
