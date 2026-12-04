import { useState, type FormEvent } from 'react';
import { Check, Pencil, X } from 'lucide-react';
import { confirmAction, EmptyState, ErrorBanner, LoadingSpinner } from '../../components/shared';
import { useApi } from '../../hooks/useApi';
import { payrollApi, type SalaryBeneficiarySummary } from '../../lib/services';

type BeneficiaryForm = {
  partnerCode: string;
  accountType: 'bank' | 'momo';
  accountName: string;
  accountNumber: string;
  currency: string;
};

const emptyForm = (currency = 'GHS'): BeneficiaryForm => ({
  partnerCode: '',
  accountType: 'momo',
  accountName: '',
  accountNumber: '',
  currency,
});

export function SalaryBeneficiariesTab() {
  const { data: beneficiaries, loading, error, refresh } = useApi(() => payrollApi.listSalaryBeneficiaries());
  const { data: partners, loading: partnersLoading, error: partnersError } =
    useApi(() => payrollApi.listSalaryPayoutPartners());
  const { data: payoutAccount, loading: accountLoading } =
    useApi(() => payrollApi.getSalaryPayoutAccount());
  const [editing, setEditing] = useState<SalaryBeneficiarySummary | null>(null);
  const [form, setForm] = useState<BeneficiaryForm>(emptyForm());
  const [saving, setSaving] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [successMessage, setSuccessMessage] = useState<string | null>(null);

  const openForm = (beneficiary: SalaryBeneficiarySummary) => {
    setEditing(beneficiary);
    setForm({
      partnerCode: beneficiary.paypartnerCode ?? '',
      accountType: beneficiary.accountType === 'bank' ? 'bank' : 'momo',
      accountName: beneficiary.accountName ?? beneficiary.staffName,
      accountNumber: '',
      currency: beneficiary.currency ?? payoutAccount?.currency ?? 'GHS',
    });
    setErrorMessage(null);
    setSuccessMessage(null);
  };

  const closeForm = () => {
    setEditing(null);
    setForm(emptyForm(payoutAccount?.currency ?? 'GHS'));
    setErrorMessage(null);
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (!editing) return;
    setSaving(true);
    setErrorMessage(null);
    setSuccessMessage(null);
    try {
      await payrollApi.saveSalaryBeneficiary(editing.staffMemberId, {
        ...form,
        accountName: form.accountName.trim(),
        accountNumber: form.accountNumber.trim(),
        currency: form.currency.trim().toUpperCase(),
      });
      await refresh();
      setSuccessMessage(`Salary beneficiary saved for ${editing.staffName}.`);
      setEditing(null);
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Could not save salary beneficiary.');
    } finally {
      setSaving(false);
    }
  };

  const toggleActive = async (beneficiary: SalaryBeneficiarySummary) => {
    if (!beneficiary.beneficiaryId) return;
    if (beneficiary.isActive
      && !await confirmAction(`Deactivate ${beneficiary.staffName}'s salary beneficiary? This will prevent future salary payouts.`))
      return;
    setSaving(true);
    setErrorMessage(null);
    setSuccessMessage(null);
    try {
      await payrollApi.setSalaryBeneficiaryActive(beneficiary.staffMemberId, !beneficiary.isActive);
      await refresh();
      setSuccessMessage(beneficiary.isActive
        ? `Salary beneficiary deactivated for ${beneficiary.staffName}.`
        : `Salary beneficiary activated for ${beneficiary.staffName}.`);
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Could not update salary beneficiary status.');
    } finally {
      setSaving(false);
    }
  };

  const availablePartners = partners?.filter(partner =>
    partner.accountType.toLowerCase() === form.accountType) ?? [];

  if (loading) return <LoadingSpinner message="Loading salary beneficiaries..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <section className="card space-y-5 p-6">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h2 className="text-lg font-semibold">Salary beneficiaries</h2>
          <p className="mt-1 text-sm text-gray-500">
            Set each employee's salary destination once. Salary accounts are stored encrypted; the full account number is never shown again.
          </p>
        </div>
        {accountLoading ? (
          <span className="text-sm text-gray-500">Checking payout account...</span>
        ) : payoutAccount?.configured ? (
          <div className="rounded-lg border border-gray-200 px-4 py-3 text-sm">
            <p className="font-medium text-gray-800">Payout API: {payoutAccount.provider}</p>
            <p className="mt-1 text-gray-500">
              Available: {payoutAccount.availableBalance == null || !payoutAccount.currency
                ? 'Not synced'
                : new Intl.NumberFormat(undefined, {
                    style: 'currency',
                    currency: payoutAccount.currency,
                  }).format(payoutAccount.availableBalance)}
              {payoutAccount.accountNumberMasked ? ` · ${payoutAccount.accountNumberMasked}` : ''}
            </p>
          </div>
        ) : (
          <p className="rounded-lg bg-amber-50 px-4 py-3 text-sm text-amber-800">
            No payout API is available. Configure the tenant's business-wide payment API or ask a Platform Admin to enable the dedicated payout API before paying salaries.
          </p>
        )}
      </div>

      {partnersError && <ErrorBanner error={partnersError} />}
      {errorMessage && <div role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{errorMessage}</div>}
      {successMessage && <div role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-700">{successMessage}</div>}

      {editing && (
        <form onSubmit={save} className="rounded-lg border border-gray-200 bg-gray-50 p-4">
          <div className="mb-4 flex items-center justify-between gap-3">
            <div>
              <h3 className="font-semibold">{editing.beneficiaryId ? 'Update' : 'Add'} salary destination</h3>
              <p className="text-sm text-gray-500">{editing.staffName}</p>
            </div>
            <button type="button" onClick={closeForm} disabled={saving} className="btn-ghost" aria-label="Close beneficiary form">
              <X size={16} />
            </button>
          </div>
          <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
            <label className="text-sm font-medium text-gray-700">
              Destination type
              <select
                className="input-field mt-1"
                value={form.accountType}
                onChange={event => setForm(current => ({
                  ...current,
                  accountType: event.target.value as 'bank' | 'momo',
                  partnerCode: '',
                }))}
              >
                <option value="momo">Mobile money</option>
                <option value="bank">Bank</option>
              </select>
            </label>
            <label className="text-sm font-medium text-gray-700">
              Network / bank
              <select
                className="input-field mt-1"
                required
                value={form.partnerCode}
                onChange={event => setForm(current => ({ ...current, partnerCode: event.target.value }))}
                disabled={partnersLoading}
              >
                <option value="">{partnersLoading ? 'Loading options...' : 'Select network or bank'}</option>
                {availablePartners.map(partner => (
                  <option key={partner.paypartnerCode} value={partner.paypartnerCode}>
                    {partner.name || partner.paypartnerCode}
                  </option>
                ))}
              </select>
            </label>
            <label className="text-sm font-medium text-gray-700">
              Account holder
              <input
                className="input-field mt-1"
                required
                maxLength={120}
                value={form.accountName}
                onChange={event => setForm(current => ({ ...current, accountName: event.target.value }))}
              />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Account number
              <input
                className="input-field mt-1"
                required={!editing.beneficiaryId}
                autoComplete="off"
                maxLength={100}
                value={form.accountNumber}
                onChange={event => setForm(current => ({ ...current, accountNumber: event.target.value }))}
                placeholder={editing.beneficiaryId ? 'Leave blank to keep saved number' : 'Bank or mobile-money number'}
              />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Currency
              <input
                className="input-field mt-1"
                required
                minLength={3}
                maxLength={3}
                value={form.currency}
                onChange={event => setForm(current => ({ ...current, currency: event.target.value.toUpperCase() }))}
              />
            </label>
            <div className="flex items-end gap-2">
              <button
                type="submit"
                className="btn-primary flex items-center gap-2"
                disabled={saving || partnersLoading || !form.partnerCode || !form.accountName.trim()
                  || (!editing.beneficiaryId && !form.accountNumber.trim())}
              >
                <Check size={16} /> {saving ? 'Saving...' : 'Save destination'}
              </button>
              <button type="button" onClick={closeForm} disabled={saving} className="btn-secondary">Cancel</button>
            </div>
          </div>
        </form>
      )}

      {(beneficiaries ?? []).length === 0 ? (
        <EmptyState title="No staff members" description="Add employees before setting up salary beneficiaries." />
      ) : (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead>
              <tr className="border-b border-gray-200 bg-gray-50 text-left text-xs uppercase text-gray-500">
                <th className="px-4 py-3">Employee</th>
                <th className="px-4 py-3">Destination</th>
                <th className="px-4 py-3">Status</th>
                <th className="px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-gray-100">
              {(beneficiaries ?? []).map(beneficiary => (
                <tr key={beneficiary.staffMemberId}>
                  <td className="px-4 py-3 font-medium">{beneficiary.staffName}</td>
                  <td className="px-4 py-3 text-gray-600">
                    {beneficiary.beneficiaryId ? (
                      <>
                        <span className="capitalize">{beneficiary.accountType === 'momo' ? 'Mobile money' : beneficiary.accountType}</span>
                        {' · '}{beneficiary.paypartnerCode}{' · '}{beneficiary.accountNumberMasked}
                        <span className="block text-xs text-gray-500">
                          {beneficiary.accountName} · {beneficiary.currency} · {beneficiary.provider}
                        </span>
                      </>
                    ) : 'Not configured'}
                  </td>
                  <td className="px-4 py-3">
                    {beneficiary.beneficiaryId ? (
                      <span className={`badge ${beneficiary.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-700'}`}>
                        {beneficiary.isActive ? 'Active' : 'Inactive'}
                      </span>
                    ) : <span className="text-gray-500">Needs setup</span>}
                  </td>
                  <td className="px-4 py-3 text-right">
                    <div className="inline-flex items-center gap-2">
                      <button
                        type="button"
                        onClick={() => openForm(beneficiary)}
                        disabled={saving || partnersLoading}
                        className="btn-secondary flex items-center gap-1 text-xs"
                      >
                        <Pencil size={13} /> {beneficiary.beneficiaryId ? 'Edit' : 'Add'}
                      </button>
                      {beneficiary.beneficiaryId && (
                        <button
                          type="button"
                          onClick={() => void toggleActive(beneficiary)}
                          disabled={saving}
                          className="btn-ghost text-xs"
                        >
                          {beneficiary.isActive ? 'Deactivate' : 'Activate'}
                        </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
