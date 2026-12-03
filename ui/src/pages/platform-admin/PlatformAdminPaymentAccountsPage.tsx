import { confirmAction, useDialogAccessibility } from '../../components/shared';
import { useRef, useState, type FormEvent } from 'react';
import { api } from '../../lib/api';
import type { TenantSummary } from '../../lib/platformAdminTypes';
import { useApi } from '../../hooks/useApi';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

interface PlatformPaymentAccount {
  id: string;
  tenantId: string;
  provider: string;
  collectionAccountId: string | null;
  collectionBalance: number;
  collectionCurrency: string;
  payoutAccountId: string | null;
  payoutBalance: number;
  payoutCurrency: string;
  lastSyncedAt: string | null;
  createdAt: string;
}

interface PlatformPaymentTransfer {
  id: string;
  tenantId: string;
  amount: number;
  currency: string;
  fromAccountType: string;
  toAccountType: string;
  providerReference: string | null;
  status: string;
  failureReason: string | null;
  initiatedBy: string;
  createdAt: string;
  completedAt: string | null;
}

interface PlatformPaymentData {
  accounts: PlatformPaymentAccount[];
  tenants: TenantSummary[];
  transfers: PlatformPaymentTransfer[];
}

const formatDate = (value: string | null) => value ? new Date(value).toLocaleString() : '—';
const formatAmount = (amount: number, currency: string) =>
  new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(amount);

export function PlatformAdminPaymentAccountsPage() {
  const { data, loading, error, refresh } = useApi(async (): Promise<PlatformPaymentData> => {
    const [accounts, tenants, transfers] = await Promise.all([
      api.get<PlatformPaymentAccount[]>('/platform-admin/payment-accounts', { limit: '100' }),
      api.get<TenantSummary[]>('/platform-admin/tenants'),
      api.get<PlatformPaymentTransfer[]>('/platform-admin/payment-accounts/transfers', { limit: '100' }),
    ]);
    return { accounts, tenants, transfers };
  });
  const [selected, setSelected] = useState<PlatformPaymentAccount | null>(null);
  const transferDialogRef = useRef<HTMLFormElement>(null);
  useDialogAccessibility(transferDialogRef, () => setSelected(null), !!selected);
  const [amount, setAmount] = useState('');
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');

  const tenantNames = new Map((data?.tenants ?? []).map(tenant => [tenant.id, tenant.name]));
  const sync = async (tenantId: string) => {
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      await api.post(`/platform-admin/payment-accounts/${tenantId}/sync`);
      setMessage(`Balances synchronized for ${tenantNames.get(tenantId) ?? tenantId}.`);
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not sync payment balances.');
    } finally {
      setBusy(false);
    }
  };

  const transfer = async (event: FormEvent) => {
    event.preventDefault();
    if (!selected) return;
    const value = Number(amount);
    if (!Number.isFinite(value) || value <= 0) {
      setActionError('Enter an amount greater than zero.');
      return;
    }
    const tenantName = tenantNames.get(selected.tenantId) ?? selected.tenantId;
    if (!await confirmAction(`Transfer ${formatAmount(value, selected.collectionCurrency)} for ${tenantName} from collection to payout? This submits a real provider transfer.`)) return;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await api.post<PlatformPaymentTransfer>(`/platform-admin/payment-accounts/${selected.tenantId}/transfer`, {
        amount: value,
        fromAccountType: 'collection',
        toAccountType: 'payout',
      });
      if (result.status.toLowerCase() === 'completed') {
        setMessage(`Transfer completed for ${tenantName}.`);
      } else {
        setActionError(`Transfer ${result.status}: ${result.failureReason || 'the provider did not complete the transfer.'}`);
      }
      setSelected(null);
      setAmount('');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not transfer funds.');
    } finally {
      setBusy(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading tenant payment accounts..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-2xl font-bold text-slate-900">Tenant payment accounts</h2>
        <p className="mt-1 text-sm text-slate-600">Monitor collection and payout balances, sync provider data, and assist with internal transfers.</p>
      </header>
      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        Sync requests contact the provider. Transfers move real tenant funds and require explicit confirmation.
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white">
        <div className="border-b border-slate-200 px-5 py-4">
          <div className="flex items-center justify-between gap-3">
            <div><h3 className="font-semibold text-slate-900">Provider balances</h3><p className="text-xs text-slate-500">{data?.accounts.length ?? 0} account(s), up to 100 shown</p></div>
            <button type="button" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50" onClick={refresh}>Refresh</button>
          </div>
        </div>
        {!data?.accounts.length ? <p className="p-5 text-sm text-slate-500">No tenant payment accounts are configured.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase text-slate-500"><tr><th className="px-4 py-3">Tenant</th><th className="px-4 py-3">Provider</th><th className="px-4 py-3">Collection</th><th className="px-4 py-3">Payout</th><th className="px-4 py-3">Last synced</th><th className="px-4 py-3">Actions</th></tr></thead>
              <tbody className="divide-y divide-slate-100">
                {data.accounts.map(account => (
                  <tr key={account.id}>
                    <td className="px-4 py-3">
                      <p className="font-medium text-slate-900">{tenantNames.get(account.tenantId) ?? 'Unknown tenant'}</p>
                      <p className="font-mono text-xs text-slate-500">{account.tenantId}</p>
                    </td>
                    <td className="px-4 py-3">{account.provider}</td>
                    <td className="px-4 py-3">{formatAmount(account.collectionBalance, account.collectionCurrency)}</td>
                    <td className="px-4 py-3">{formatAmount(account.payoutBalance, account.payoutCurrency)}</td>
                    <td className="px-4 py-3 text-slate-500">{formatDate(account.lastSyncedAt)}</td>
                    <td className="px-4 py-3">
                      <div className="flex gap-3">
                        <button type="button" className="font-medium text-indigo-700 hover:underline" disabled={busy} onClick={() => void sync(account.tenantId)}>Sync</button>
                        <button type="button" className="font-medium text-indigo-700 hover:underline" disabled={busy} onClick={() => { setSelected(account); setAmount(''); }}>Transfer</button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white">
        <div className="border-b border-slate-200 px-5 py-4"><h3 className="font-semibold text-slate-900">Recent internal transfers</h3><p className="text-xs text-slate-500">Latest 100 across the platform</p></div>
        {!data?.transfers.length ? <p className="p-5 text-sm text-slate-500">No internal transfers recorded.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase text-slate-500"><tr><th className="px-4 py-3">Tenant</th><th className="px-4 py-3">Amount</th><th className="px-4 py-3">Direction</th><th className="px-4 py-3">Status</th><th className="px-4 py-3">Reference</th><th className="px-4 py-3">Initiated</th></tr></thead>
              <tbody className="divide-y divide-slate-100">
                {data.transfers.map(transfer => (
                  <tr key={transfer.id}>
                    <td className="px-4 py-3">{tenantNames.get(transfer.tenantId) ?? transfer.tenantId}</td>
                    <td className="px-4 py-3">{formatAmount(transfer.amount, transfer.currency)}</td>
                    <td className="px-4 py-3">{transfer.fromAccountType} → {transfer.toAccountType}</td>
                    <td className="px-4 py-3">{transfer.status}{transfer.failureReason ? ` · ${transfer.failureReason}` : ''}</td>
                    <td className="px-4 py-3 font-mono text-xs">{transfer.providerReference || '—'}</td>
                    <td className="px-4 py-3">{formatDate(transfer.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {selected && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4" role="presentation" onClick={() => setSelected(null)}>
          <form ref={transferDialogRef} onSubmit={transfer} className="w-full max-w-md space-y-4 rounded-xl bg-white p-6 shadow-xl" role="dialog" aria-modal="true" aria-labelledby="transfer-title" onClick={event => event.stopPropagation()}>
            <div><h3 id="transfer-title" className="text-lg font-semibold">Internal transfer</h3><p className="mt-1 text-sm text-slate-600">{tenantNames.get(selected.tenantId) ?? selected.tenantId}</p></div>
            <label className="block text-sm font-medium text-slate-700">Amount ({selected.collectionCurrency})<input type="number" min="0.01" step="0.01" required className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2" value={amount} onChange={event => setAmount(event.target.value)} /></label>
            <p className="rounded-lg bg-slate-50 p-3 text-sm text-slate-600">Direction: Collection → Payout ({selected.collectionCurrency}).</p>
            <div className="flex justify-end gap-2">
              <button type="button" className="rounded-lg border border-slate-300 px-4 py-2 text-sm text-slate-700" disabled={busy} onClick={() => setSelected(null)}>Cancel</button>
              <button className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50" disabled={busy || !amount}>{busy ? 'Submitting…' : 'Review and transfer'}</button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
}
