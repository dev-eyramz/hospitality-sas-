import { confirmAction, promptAction } from '../../components/shared';
import { useEffect, useState } from 'react';
import { CreditCard, DollarSign, FileText, Eye, Ban, Trash2, Users } from 'lucide-react';
import { payrollApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { PayrollCompliance } from './PayrollCompliance';
import { SalaryBeneficiariesTab } from './SalaryBeneficiariesTab';

const statusBadge: Record<string, string> = {
  Draft: 'bg-gray-100 text-gray-800', Finalized: 'bg-blue-100 text-blue-800',
  Paid: 'bg-green-100 text-green-800', Voided: 'bg-red-100 text-red-700',
};
const payoutStatusBadge: Record<string, string> = {
  not_started: 'bg-blue-100 text-blue-800',
  successful: 'bg-green-100 text-green-800',
  pending: 'bg-amber-100 text-amber-800',
  failed: 'bg-red-100 text-red-700',
  expired: 'bg-red-100 text-red-700',
  cancelled: 'bg-red-100 text-red-700',
  missing_beneficiary: 'bg-red-100 text-red-700',
  not_required: 'bg-gray-100 text-gray-700',
};
const weekDays = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const formatMoney = (amount: number, currencyCode: string | null) =>
  currencyCode
    ? new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode }).format(amount)
    : `${amount.toFixed(2)} (currency not set)`;
const localDateString = () => {
  const date = new Date();
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
};

export function PayrollPage() {
  const { data: runs, loading, error, refresh } = useApi(() => payrollApi.listRuns());
  const { data: runCurrencies, error: runCurrenciesError } = useApi(() => payrollApi.listRunCurrencies());
  const { data: rules, loading: rulesLoading, error: rulesError, refresh: refreshRules } = useApi(() => payrollApi.getRules());
  const [processing, setProcessing] = useState<string | null>(null);
  const [savingRules, setSavingRules] = useState(false);
  const [rulesErrorMessage, setRulesErrorMessage] = useState<string | null>(null);
  const [rulesForm, setRulesForm] = useState({
    overtimeThresholdHours: 40,
    overtimeMultiplier: 1.5,
    includeTipsInPayroll: false,
    weekStartDay: 0,
    minimumRestHours: 11,
  });
  const [showCreate, setShowCreate] = useState(false);
  const [form, setForm] = useState({ periodStart: '', periodEnd: '', currencyCode: '' });
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [detailRunId, setDetailRunId] = useState<string | null>(null);
  const [salaryPaymentRunId, setSalaryPaymentRunId] = useState<string | null>(null);
  const [paymentDate, setPaymentDate] = useState(localDateString);
  const [section, setSection] = useState<'runs' | 'beneficiaries'>('runs');
  const [salaryPaymentError, setSalaryPaymentError] = useState<string | null>(null);
  const { data: salaryPayoutBatch, loading: salaryPayoutLoading, error: salaryPayoutError, refresh: refreshSalaryPayouts } = useApi(
    () => salaryPaymentRunId ? payrollApi.listRunSalaryPayouts(salaryPaymentRunId) : Promise.resolve(null),
    [salaryPaymentRunId]
  );
  const { data: salaryPayoutAccount, loading: salaryPayoutAccountLoading } = useApi(
    () => salaryPaymentRunId ? payrollApi.getSalaryPayoutAccount() : Promise.resolve(null),
    [salaryPaymentRunId]
  );
  const { data: detail, loading: detailLoading } = useApi(
    () => detailRunId ? payrollApi.getRun(detailRunId) : Promise.resolve(null),
    [detailRunId]
  );
  const { data: detailPayslips, loading: payslipsLoading } = useApi(
    () => detailRunId ? payrollApi.listRunPayslips(detailRunId) : Promise.resolve([]),
    [detailRunId]
  );
  const { data: filings, refresh: refreshFilings } = useApi(() => payrollApi.listFilingBatches());
  const [filingSubmitting, setFilingSubmitting] = useState<string | null>(null);

  useEffect(() => {
    if (rules) setRulesForm(rules);
  }, [rules]);

  useEffect(() => {
    if (runCurrencies?.length === 1)
      setForm(current => ({ ...current, currencyCode: current.currencyCode || runCurrencies[0] || '' }));
  }, [runCurrencies]);

  const handleSaveRules = async () => {
    setSavingRules(true);
    setRulesErrorMessage(null);
    try {
      await payrollApi.updateRules(rulesForm);
      refreshRules();
    } catch (err) {
      setRulesErrorMessage(err instanceof Error ? err.message : 'Failed to save payroll rules');
    } finally {
      setSavingRules(false);
    }
  };

  const handleCreateRun = async () => {
    if (!form.periodStart || !form.periodEnd || !form.currencyCode) return;
    setProcessing('new');
    setFormError(null);
    try {
      await payrollApi.runPayroll(form.periodStart, form.periodEnd, form.currencyCode);
      setShowCreate(false);
      setForm(current => ({ ...current, periodStart: '', periodEnd: '' }));
      setSuccessMsg('Payroll run created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create payroll run');
    } finally {
      setProcessing(null);
    }
  };

  const handleFinalize = async (id: string) => {
    setProcessing(id);
    try { await payrollApi.finalize(id); setSuccessMsg('Payroll finalized'); setTimeout(() => setSuccessMsg(null), 3000); refresh(); } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed'); }
    finally { setProcessing(null); }
  };

  const handlePaySalaries = async (retryFailed: boolean) => {
    if (!salaryPaymentRunId || !paymentDate) return;
    const id = salaryPaymentRunId;
    setProcessing(id);
    setSalaryPaymentError(null);
    try {
      const result = await payrollApi.payRunSalaries(id, paymentDate, retryFailed);
      setSalaryPaymentError(result.error);
      await Promise.all([refresh(), refreshSalaryPayouts()]);
      if (result.batch.isPaid) {
        setSuccessMsg('All salary payouts are confirmed and the payroll payment journal is posted.');
        setTimeout(() => setSuccessMsg(null), 4000);
      }
    } catch (err) {
      setSalaryPaymentError(err instanceof Error ? err.message : 'Could not process salary payouts.');
    } finally {
      setProcessing(null);
    }
  };

  const handleDeleteRun = async (id: string) => {
    if (!await confirmAction('Delete this draft payroll run? This cannot be undone.')) return;
    setProcessing(id);
    try {
      await payrollApi.deleteRun(id);
      if (detailRunId === id) setDetailRunId(null);
      setSuccessMsg('Draft payroll run deleted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete payroll run');
    } finally {
      setProcessing(null);
    }
  };

  const handlePayslipDownload = async (id: string, staffName: string) => {
    setProcessing(id);
    setFormError(null);
    try {
      const pdf = await payrollApi.downloadPayslipPdf(id);
      const url = URL.createObjectURL(pdf);
      const link = document.createElement('a');
      link.href = url;
      link.download = `payslip-${staffName.trim().replace(/[^a-zA-Z0-9-]+/g, '-')}.pdf`;
      link.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to download payslip');
    } finally {
      setProcessing(null);
    }
  };

  const handleVoid = async (id: string) => {
    if (!await confirmAction('Void this payroll run? This cannot be undone.')) return;
    setProcessing(id);
    setFormError(null);
    try {
      await payrollApi.void(id);
      setSuccessMsg('Payroll run voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void');
    } finally {
      setProcessing(null);
    }
  };

  const handleSubmitFiling = async (id: string) => {
    const submissionReference = await promptAction('Enter the authority or filing reference that confirms this payroll submission.', { title: 'Submit payroll filing', confirmLabel: 'Submit filing', placeholder: 'Submission reference', required: true });
    if (submissionReference === null) return;
    const trimmed = submissionReference.trim();
    if (!trimmed) { setFormError('Submission reference is required.'); return; }
    setFilingSubmitting(id);
    setFormError(null);
    try {
      await payrollApi.submitFilingBatch(id, trimmed);
      setSuccessMsg('Filing submitted');
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshFilings();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to submit filing');
    } finally {
      setFilingSubmitting(null);
    }
  };

  if (loading) return <LoadingSpinner message="Loading payroll..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}
      {rulesErrorMessage && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{rulesErrorMessage}</div>}

      <div role="tablist" aria-label="Payroll sections" className="flex flex-wrap gap-2 border-b border-gray-200 pb-3">
        <button
          type="button"
          role="tab"
          aria-selected={section === 'runs'}
          onClick={() => setSection('runs')}
          className={section === 'runs' ? 'btn-primary flex items-center gap-2' : 'btn-secondary flex items-center gap-2'}
        >
          <FileText size={16} /> Payroll runs
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={section === 'beneficiaries'}
          onClick={() => setSection('beneficiaries')}
          className={section === 'beneficiaries' ? 'btn-primary flex items-center gap-2' : 'btn-secondary flex items-center gap-2'}
        >
          <Users size={16} /> Salary beneficiaries
        </button>
      </div>

      {section === 'beneficiaries' ? <SalaryBeneficiariesTab /> : <>
      <section className="card p-6 space-y-4">
        <div>
          <h3 className="text-lg font-semibold">Payroll calculation rules</h3>
          <p className="text-sm text-gray-500">The tenant timezone controls pay-period boundaries. Configure the week start used for weekly overtime.</p>
        </div>
        {rulesLoading ? <LoadingSpinner message="Loading payroll rules..." /> : rulesError ? (
          <ErrorBanner error={rulesError} onRetry={refreshRules} />
        ) : (
          <>
            <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-5">
              <label className="text-sm text-gray-700">
                Overtime threshold (hours)
                <input type="number" min="0.01" step="0.25" value={rulesForm.overtimeThresholdHours}
                  onChange={event => setRulesForm({ ...rulesForm, overtimeThresholdHours: Number(event.target.value) })}
                  className="input-field mt-1" />
              </label>
              <label className="text-sm text-gray-700">
                Overtime multiplier
                <input type="number" min="1" step="0.05" value={rulesForm.overtimeMultiplier}
                  onChange={event => setRulesForm({ ...rulesForm, overtimeMultiplier: Number(event.target.value) })}
                  className="input-field mt-1" />
              </label>
              <label className="text-sm text-gray-700">
                Week starts
                <select value={rulesForm.weekStartDay}
                  onChange={event => setRulesForm({ ...rulesForm, weekStartDay: Number(event.target.value) })}
                  className="input-field mt-1">
                  {weekDays.map((day, index) => <option key={day} value={index}>{day}</option>)}
                </select>
              </label>
              <label className="text-sm text-gray-700">
                Minimum rest between shifts (hours)
                <input type="number" min="0.25" max="24" step="0.25" value={rulesForm.minimumRestHours}
                  onChange={event => setRulesForm({ ...rulesForm, minimumRestHours: Number(event.target.value) })}
                  className="input-field mt-1" />
              </label>
              <label className="flex items-center gap-2 pt-6 text-sm text-gray-700">
                <input type="checkbox" checked={rulesForm.includeTipsInPayroll}
                  onChange={event => setRulesForm({ ...rulesForm, includeTipsInPayroll: event.target.checked })} />
                Include allocated tips
              </label>
            </div>
            <div className="flex justify-end">
              <button onClick={handleSaveRules} disabled={savingRules} className="btn-primary">
                {savingRules ? 'Saving...' : 'Save calculation rules'}
              </button>
            </div>
          </>
        )}
      </section>

      <PayrollCompliance />

      <div className="flex justify-between items-center">
        <h3 className="text-lg font-semibold">Payroll Runs</h3>
        <button onClick={() => setShowCreate(true)} className="btn-primary"><DollarSign size={16} className="mr-2" /> New Payroll Run</button>
      </div>

      {(runs ?? []).length === 0 ? (
        <EmptyState title="No payroll runs" description="Create a payroll run to process employee compensation" />
      ) : (
        <div className="grid gap-4">
          {(runs ?? []).map(run => (
            <div key={run.id} className="card p-6">
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-4">
                  <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center">
                    <FileText size={20} className="text-brand-600" />
                  </div>
                  <div>
                    <p className="font-semibold text-gray-900">{run.periodStart} — {run.periodEnd}</p>
                    <div className="flex items-center gap-3 mt-1">
                      <span className={`badge ${statusBadge[run.status] ?? 'bg-gray-100 text-gray-700'}`}>{run.status}</span>
                      <span className="text-sm text-gray-500">Gross: {formatMoney(run.totalGross, run.currencyCode)}</span>
                      <span className="text-sm text-gray-500">Tax: {formatMoney(run.totalTax, run.currencyCode)}</span>
                      <span className="text-sm text-gray-500">Net: {formatMoney(run.totalNet, run.currencyCode)}</span>
                      {run.currencyCode !== run.baseCurrencyCode && run.accrualFxRate != null && (
                        <span className="text-sm text-gray-500">
                          FX: 1 {run.currencyCode} = {run.accrualFxRate} {run.baseCurrencyCode}
                        </span>
                      )}
                    </div>
                  </div>
                </div>
                <div className="flex gap-2">
                  <button onClick={() => setDetailRunId(run.id)} className="btn-ghost text-sm py-1.5 flex items-center gap-1"><Eye size={14} /> Detail</button>
                  {run.status === 'Draft' && (
                    <>
                      <button onClick={() => handleFinalize(run.id)} disabled={processing === run.id} className="btn-primary text-sm">{processing === run.id ? '...' : 'Finalize'}</button>
                      <button onClick={() => handleVoid(run.id)} disabled={processing === run.id || run.journalEntryId != null} className="btn-ghost text-sm py-1.5 text-red-600 flex items-center gap-1"><Ban size={12} /> Void</button>
                      <button onClick={() => handleDeleteRun(run.id)} disabled={processing === run.id || run.journalEntryId != null} className="btn-ghost text-sm py-1.5 text-red-600 flex items-center gap-1"><Trash2 size={12} /> Delete</button>
                    </>
                  )}
                  {run.status === 'Finalized' && (
                    <button
                      onClick={() => {
                        setSalaryPaymentRunId(run.id);
                        setPaymentDate(localDateString());
                        setSalaryPaymentError(null);
                      }}
                      disabled={processing === run.id}
                      className="btn-primary flex items-center gap-1 text-sm"
                    >
                      <CreditCard size={14} /> Pay Salaries
                    </button>
                  )}
                </div>
              </div>
            </div>
          ))}
        </div>
      )}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Payroll Run">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Period Start</label><input type="date" value={form.periodStart} onChange={e => setForm({ ...form, periodStart: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Period End</label><input type="date" value={form.periodEnd} onChange={e => setForm({ ...form, periodEnd: e.target.value })} className="input-field" /></div>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Payroll Currency</label>
              <select value={form.currencyCode} onChange={e => setForm({ ...form, currencyCode: e.target.value })} className="input-field" required>
                <option value="">Select a currency</option>
                {(runCurrencies ?? []).map(currency => <option key={currency} value={currency}>{currency}</option>)}
              </select>
              {runCurrenciesError && <p role="alert" className="mt-1 text-sm text-red-700">{String(runCurrenciesError)}</p>}
              <p className="mt-1 text-xs text-gray-500">Create separate runs for different currencies. FX uses approved rates effective on the period end.</p>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreateRun} disabled={processing === 'new' || !form.periodStart || !form.periodEnd} className="btn-primary">{processing === 'new' ? 'Creating...' : 'Create Run'}</button>
            </div>
          </div>
        </Modal>
      )}

      {salaryPaymentRunId && (
        <Modal onClose={() => setSalaryPaymentRunId(null)} title="Pay Salary Run">
          <div className="space-y-4">
            {salaryPaymentError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{salaryPaymentError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Payment Date</label>
              <input type="date" value={paymentDate} onChange={event => setPaymentDate(event.target.value)} className="input-field" required />
            </div>
            <p className="text-sm text-gray-600">
              One dashboard action sends one payout per employee through the tenant's active configured provider. The payroll run is marked Paid only after all transfers are confirmed and its payment journal posts.
            </p>
            {salaryPayoutAccountLoading ? <LoadingSpinner message="Checking payout account..." /> : (
              <div className="rounded-lg border border-gray-200 p-3 text-sm">
                {salaryPayoutAccount?.configured ? (
                  <>
                    <p className="font-medium">Provider: {salaryPayoutAccount.provider}</p>
                    <p className="text-gray-500">
                      Available: {salaryPayoutAccount.availableBalance == null || !salaryPayoutAccount.currency
                        ? 'Not synced'
                        : formatMoney(salaryPayoutAccount.availableBalance, salaryPayoutAccount.currency)}
                    </p>
                  </>
                ) : <p className="text-amber-800">The tenant payout account is not configured.</p>}
              </div>
            )}
            {salaryPayoutLoading ? <LoadingSpinner message="Loading salary payout status..." /> : salaryPayoutError ? (
              <ErrorBanner error={salaryPayoutError} onRetry={refreshSalaryPayouts} />
            ) : salaryPayoutBatch && (
              <div className="max-h-72 overflow-y-auto rounded-lg border border-gray-200">
                <table className="w-full text-sm">
                  <thead className="sticky top-0 bg-gray-50 text-left text-xs uppercase text-gray-500">
                    <tr>
                      <th className="px-3 py-2">Employee</th>
                      <th className="px-3 py-2 text-right">Net pay</th>
                      <th className="px-3 py-2">Payout</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-gray-100">
                    {salaryPayoutBatch.payments.map(payment => (
                      <tr key={payment.payslipId}>
                        <td className="px-3 py-2">
                          <span className="font-medium">{payment.staffName}</span>
                          {payment.accountNumberMasked && <span className="block text-xs text-gray-500">{payment.accountNumberMasked}</span>}
                          {payment.failureReason && <span className="mt-1 block text-xs text-red-700">{payment.failureReason}</span>}
                        </td>
                        <td className="px-3 py-2 text-right">{formatMoney(payment.netPay, payment.currencyCode)}</td>
                        <td className="px-3 py-2">
                          <span className={`badge ${payoutStatusBadge[payment.status] ?? 'bg-gray-100 text-gray-700'}`}>
                            {payment.status.replace(/_/g, ' ')}
                          </span>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
                {salaryPayoutBatch.payments.some(payment => payment.status === 'missing_beneficiary') && (
                  <div className="border-t border-gray-200 p-3 text-sm text-amber-800">
                    Configure missing salary destinations in the Salary Beneficiaries tab before continuing.
                  </div>
                )}
              </div>
            )}
            <div className="flex flex-wrap justify-end gap-3">
              <button onClick={() => setSalaryPaymentRunId(null)} className="btn-secondary">Close</button>
              {salaryPayoutBatch && !salaryPayoutBatch.isPaid && (
                <button
                  onClick={() => void handlePaySalaries(salaryPayoutBatch.payments.some(payment =>
                    ['failed', 'expired', 'cancelled'].includes(payment.status)))}
                  disabled={!paymentDate || processing === salaryPaymentRunId
                    || salaryPayoutLoading
                    || salaryPayoutBatch.payments.some(payment => payment.status === 'missing_beneficiary')}
                  className="btn-primary"
                >
                  {processing === salaryPaymentRunId ? 'Processing...' :
                    salaryPayoutBatch.payments.some(payment => ['failed', 'expired', 'cancelled'].includes(payment.status))
                      ? 'Retry failed payouts'
                      : salaryPayoutBatch.payments.some(payment => payment.status === 'pending')
                        ? 'Refresh payout statuses'
                        : 'Pay all salaries'}
                </button>
              )}
            </div>
          </div>
        </Modal>
      )}

      <div className="card p-5 space-y-4">
        <div className="flex items-center justify-between">
          <div>
            <h3 className="font-semibold text-gray-900">Payroll filings</h3>
            <p className="text-sm text-gray-500">Filing batches from payroll workflows; submit with a provider/reference ID.</p>
          </div>
        </div>
        {(filings ?? []).length === 0 ? (
          <p className="text-sm text-gray-500">No filing batches yet.</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead><tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Type</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Period</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Status</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Reference</th>
                <th className="px-4 py-2"></th>
              </tr></thead>
              <tbody className="divide-y divide-gray-100">
                {(filings ?? []).map(filing => (
                  <tr key={filing.id}>
                    <td className="px-4 py-2 font-medium">{filing.filingType}</td>
                    <td className="px-4 py-2 text-gray-600">{filing.periodStart} – {filing.periodEnd}</td>
                    <td className="px-4 py-2"><span className={`px-2 py-0.5 rounded-sm text-xs font-medium ${statusBadge[filing.status] ?? 'bg-gray-100 text-gray-700'}`}>{filing.status}</span></td>
                    <td className="px-4 py-2 text-gray-600">{filing.submissionReference || '—'}</td>
                    <td className="px-4 py-2 text-right">
                      {filing.status !== 'Submitted' && filing.status !== 'Paid' && (
                        <button onClick={() => void handleSubmitFiling(filing.id)} disabled={filingSubmitting === filing.id} className="btn-secondary text-xs">
                          {filingSubmitting === filing.id ? 'Submitting...' : 'Submit'}
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {detailRunId && (
        <Modal onClose={() => setDetailRunId(null)} title="Payroll Run Detail">
          {detailLoading ? <LoadingSpinner message="Loading..." /> : detail ? (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-4">
                <div><p className="text-xs text-gray-500 mb-1">Period</p><p className="text-sm font-medium">{detail.periodStart} — {detail.periodEnd}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Status</p><span className={`badge ${statusBadge[detail.status] ?? 'bg-gray-100 text-gray-700'}`}>{detail.status}</span></div>
                <div><p className="text-xs text-gray-500 mb-1">Total Gross</p><p className="text-lg font-bold">{formatMoney(detail.totalGross, detail.currencyCode)}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Employee Tax</p><p className="text-lg font-bold">{formatMoney(detail.totalTax, detail.currencyCode)}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Net Pay</p><p className="text-lg font-bold">{formatMoney(detail.totalNet, detail.currencyCode)}</p></div>
                {detail.currencyCode !== detail.baseCurrencyCode && detail.accrualFxRate != null && (
                  <div><p className="text-xs text-gray-500 mb-1">Accrual FX (period end)</p><p className="text-sm">1 {detail.currencyCode} = {detail.accrualFxRate} {detail.baseCurrencyCode}</p></div>
                )}
                {detail.paymentDate && detail.paymentFxRate != null && (
                  <div><p className="text-xs text-gray-500 mb-1">Payment FX ({detail.paymentDate})</p><p className="text-sm">1 {detail.currencyCode} = {detail.paymentFxRate} {detail.baseCurrencyCode}</p></div>
                )}
                {detail.paymentFxDifferenceBaseAmount != null && (
                  <div><p className="text-xs text-gray-500 mb-1">Realized FX difference</p><p className="text-sm">{formatMoney(detail.paymentFxDifferenceBaseAmount, detail.baseCurrencyCode)}</p></div>
                )}
                <div><p className="text-xs text-gray-500 mb-1">Created</p><p className="text-sm">{new Date(detail.createdAt).toLocaleString()}</p></div>
              </div>
              {detail.status === 'Draft' && detail.journalEntryId && (
                <p className="rounded-lg bg-amber-50 p-3 text-sm text-amber-800">
                  An accrual journal has posted for this draft. Retry finalization to finish issuing payslips.
                </p>
              )}
              {(detail.lines ?? []).length > 0 && (
                <div>
                  <h4 className="text-sm font-semibold text-gray-700 mb-2">Line Items ({detail.lines.length})</h4>
                  <div className="max-h-64 overflow-y-auto">
                    <table className="w-full">
                      <thead><tr className="border-b border-gray-200 bg-gray-50">
                        <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Staff</th>
                        <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Pay Type</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Hours</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">OT</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Gross</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Tax</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Net</th>
                      </tr></thead>
                      <tbody className="divide-y divide-gray-100">
                        {detail.lines.map((line, i) => (
                          <tr key={i}>
                            <td className="px-4 py-2 text-sm font-medium">{line.staffMemberName}</td>
                            <td className="px-4 py-2 text-sm text-gray-600">{line.payType}</td>
                            <td className="px-4 py-2 text-sm text-right">{line.regularHours}h</td>
                            <td className="px-4 py-2 text-sm text-right">{line.overtimeHours > 0 ? <span className="text-amber-600">{line.overtimeHours}h</span> : '0h'}</td>
                            <td className="px-4 py-2 text-sm text-right font-medium">{formatMoney(line.grossPay, line.currencyCode)}</td>
                            <td className="px-4 py-2 text-sm text-right">{formatMoney(line.employeeTaxes, line.currencyCode)}</td>
                            <td className="px-4 py-2 text-sm text-right font-medium">{line.netPay == null ? '—' : formatMoney(line.netPay, line.currencyCode)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
              {detail.status !== 'Draft' && (
                <div>
                  <h4 className="text-sm font-semibold text-gray-700 mb-2">Issued payslips</h4>
                  {payslipsLoading ? <LoadingSpinner message="Loading payslips..." /> : (
                    <ul className="divide-y text-sm">
                      {(detailPayslips ?? []).map(slip => (
                        <li key={slip.id} className="flex items-center justify-between gap-3 py-2">
                          <span>{slip.staffName} · {formatMoney(slip.netPay, slip.currencyCode)}</span>
                          <button
                            onClick={() => void handlePayslipDownload(slip.id, slip.staffName)}
                            disabled={processing === slip.id}
                            className="btn-secondary text-xs"
                          >
                            {processing === slip.id ? 'Preparing...' : 'Download PDF'}
                          </button>
                        </li>
                      ))}
                    </ul>
                  )}
                  {detail.journalEntryId && (
                    <p className="mt-2 text-xs text-gray-500">Payroll accrual journal: {detail.journalEntryId}</p>
                  )}
                  {detail.paymentJournalEntryId && (
                    <p className="text-xs text-gray-500">Payroll payment journal: {detail.paymentJournalEntryId}</p>
                  )}
                </div>
              )}
              <div className="flex justify-end pt-2"><button onClick={() => setDetailRunId(null)} className="btn-secondary">Close</button></div>
            </div>
          ) : (
            <EmptyState title="Not found" description="Payroll run details could not be loaded" />
          )}
        </Modal>
      )}
      </>}
    </div>
  );
}
