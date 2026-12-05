import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Eye } from 'lucide-react';
import { paymentsApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { useAuth } from '../../hooks/useAuth';

const statusBadge: Record<string, string> = {
  Pending: 'bg-amber-100 text-amber-800', Succeeded: 'bg-green-100 text-green-800',
  Failed: 'bg-red-100 text-red-700', Refunded: 'bg-blue-100 text-blue-800',
};

export function PaymentsPage() {
  const { user } = useAuth();
  const canRefund = user?.role === 'Owner' || user?.role === 'Manager';
  const { data: payments, loading, error, refresh } = useApi(
    () => paymentsApi.list(),
    []
  );
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [formError, setFormError] = useState<string | null>(null);
  const [processing, setProcessing] = useState<string | null>(null);
  const [detailPayment, setDetailPayment] = useState<string | null>(null);
  const [manualRefundPayment, setManualRefundPayment] = useState<string | null>(null);
  const [manualRefundMethod, setManualRefundMethod] = useState<'cash' | 'bank_transfer'>('cash');
  const [manualRefundReference, setManualRefundReference] = useState('');
  const { data: paymentDetail, loading: detailLoading } = useApi(
    () => detailPayment ? paymentsApi.get(detailPayment) : Promise.resolve(null),
    [detailPayment]
  );
  const [statusFilter, setStatusFilter] = useState('all');

  const handleRefund = async (payment: { id: string; orderId: string; orderSplitId: string | null }) => {
    if (!await confirmAction('Are you sure you want to refund this payment?')) return;
    setProcessing(payment.id);
    setFormError(null);
    try {
      const result = payment.orderSplitId
        ? await paymentsApi.refundSplit(payment.orderSplitId)
        : await paymentsApi.refund(payment.orderId);
      setSuccessMsg(result.accountingPending
        ? `Payment refunded. Finance journal pending: ${result.warning || 'reconcile accounting.'}`
        : 'Payment refunded successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to process refund');
    } finally {
      setProcessing(null);
    }
  };

  const handleManualRefund = async () => {
    if (!manualRefundPayment || !manualRefundReference.trim()) return;
    setProcessing(manualRefundPayment);
    setFormError(null);
    try {
      const result = await paymentsApi.recordManualRefund(manualRefundPayment, {
        paymentMethod: manualRefundMethod,
        reference: manualRefundReference.trim(),
      });
      setManualRefundPayment(null);
      setManualRefundReference('');
      setSuccessMsg(result.accountingPending
        ? `Refund recorded. Finance journal pending: ${result.warning || 'reconcile accounting.'}`
        : 'Refund recorded and reconciled.');
      setTimeout(() => setSuccessMsg(null), 5000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to record manual refund');
    } finally {
      setProcessing(null);
    }
  };

  if (loading) return <LoadingSpinner message="Loading payments..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allPayments = payments ?? [];
  const filtered = statusFilter === 'all' ? allPayments : allPayments.filter(p => p.status === statusFilter);
  const succeeded = allPayments.filter(p => p.status === 'Succeeded');
  const revenueByCurrency = [...new Set(succeeded.map(payment => payment.currency))].map(currency => {
    const currencyPayments = succeeded.filter(payment => payment.currency === currency);
    const total = currencyPayments.reduce((sum, payment) => sum + payment.amount, 0);
    return { currency, total, average: total / currencyPayments.length };
  });
  const formatMoney = (amount: number, currency: string) =>
    new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(amount);

  return (
    <div className="space-y-6">
      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Total Payments</p><p className="text-2xl font-bold mt-1">{succeeded.length}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Total Revenue</p><p className="text-lg font-bold mt-1">{revenueByCurrency.length ? revenueByCurrency.map(item => <span className="block" key={item.currency}>{formatMoney(item.total, item.currency)}</span>) : '—'}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Avg Payment</p><p className="text-lg font-bold mt-1">{revenueByCurrency.length ? revenueByCurrency.map(item => <span className="block" key={item.currency}>{formatMoney(item.average, item.currency)}</span>) : '—'}</p></div>
      </div>

      <div className="flex items-center justify-between">
        <h3 className="text-lg font-semibold">Payments</h3>
        <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="input-field w-auto text-sm py-1.5">
          <option value="all">All Status</option>
          <option value="Pending">Pending</option>
          <option value="Succeeded">Succeeded</option>
          <option value="Failed">Failed</option>
          <option value="Refunded">Refunded</option>
        </select>
      </div>

      {filtered.length === 0 ? (
        <EmptyState title="No payments found" description="Payments will appear here when orders are processed" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Order</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Provider</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Amount</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Date</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {filtered.map(p => (
                <tr key={p.id} className="hover:bg-gray-50">
                  <td className="px-6 py-4 font-medium text-sm">{p.orderId.slice(0, 8)}</td>
                  <td className="px-6 py-4 text-sm text-gray-700">{p.provider}</td>
                  <td className="px-6 py-4 text-right font-medium">{formatMoney(p.amount, p.currency)}</td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[p.status] ?? 'bg-gray-100 text-gray-700'}`}>{p.status}</span></td>
                  <td className="px-6 py-4 text-right text-sm text-gray-500">{new Date(p.createdAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                  <td className="px-6 py-4 flex gap-1 justify-end">
                    <button onClick={() => setDetailPayment(p.id)} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Eye size={10} /> Detail</button>
                    {canRefund && p.status === 'Succeeded' && (
                      <>
                        <button onClick={() => handleRefund(p)} disabled={processing === p.id} className="btn-ghost text-xs py-1.5 text-red-600">
                          {processing === p.id ? '...' : 'Provider refund'}
                        </button>
                        <button
                          onClick={() => { setManualRefundPayment(p.id); setManualRefundReference(''); }}
                          disabled={processing === p.id}
                          className="btn-ghost text-xs py-1.5 text-amber-700"
                        >
                          Cash/bank refund
                        </button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {detailPayment && (
        <Modal onClose={() => setDetailPayment(null)} title="Payment Detail">
          {detailLoading ? <LoadingSpinner message="Loading..." /> : paymentDetail ? (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-4">
                <div><p className="text-xs text-gray-500 mb-1">Payment ID</p><p className="text-sm font-mono">{paymentDetail.id.slice(0, 12)}...</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Order ID</p><p className="text-sm font-mono">{paymentDetail.orderId.slice(0, 12)}...</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Provider</p><p className="text-sm">{paymentDetail.provider}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Intent ID</p><p className="text-sm font-mono">{paymentDetail.providerPaymentIntentId?.slice(0, 16) ?? '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Amount</p><p className="text-sm font-bold">{formatMoney(paymentDetail.amount, paymentDetail.currency)}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Status</p><span className={`badge ${statusBadge[paymentDetail.status] ?? 'bg-gray-100 text-gray-700'}`}>{paymentDetail.status}</span></div>
                <div><p className="text-xs text-gray-500 mb-1">Payment method</p><p className="text-sm">{paymentDetail.paymentMethod || '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Finance sale journal</p><p className="text-sm">{paymentDetail.journalEntryId ? 'Linked' : 'Pending reconciliation'}</p></div>
                {paymentDetail.status === 'Refunded' && (
                  <>
                    <div><p className="text-xs text-gray-500 mb-1">Refund method</p><p className="text-sm">{paymentDetail.refundPaymentMethod || '—'}</p></div>
                    <div><p className="text-xs text-gray-500 mb-1">Finance refund journal</p><p className="text-sm">{paymentDetail.refundJournalEntryId ? 'Linked' : 'Pending reconciliation'}</p></div>
                    <div><p className="text-xs text-gray-500 mb-1">Refund reference</p><p className="text-sm">{paymentDetail.refundReference || '—'}</p></div>
                  </>
                )}
                <div><p className="text-xs text-gray-500 mb-1">Created</p><p className="text-sm">{new Date(paymentDetail.createdAt).toLocaleString()}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Succeeded</p><p className="text-sm">{paymentDetail.succeededAt ? new Date(paymentDetail.succeededAt).toLocaleString() : '—'}</p></div>
              </div>
              {paymentDetail.failureReason && (
                <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">
                  <p className="font-medium mb-1">Failure Reason</p>
                  <p>{paymentDetail.failureReason}</p>
                </div>
              )}
              {paymentDetail.refundedAt && (
                <div className="bg-blue-50 border border-blue-200 rounded-lg p-3 text-sm text-blue-800">
                  Refunded on {new Date(paymentDetail.refundedAt).toLocaleString()}
                </div>
              )}
              <div className="flex justify-end pt-2"><button onClick={() => setDetailPayment(null)} className="btn-secondary">Close</button></div>
            </div>
          ) : (
            <EmptyState title="Not found" description="Payment details could not be loaded" />
          )}
        </Modal>
      )}
      {manualRefundPayment && (
        <Modal onClose={() => setManualRefundPayment(null)} title="Record Cash or Bank Refund">
          <div className="space-y-4">
            <p className="text-sm text-gray-600">Confirm only after the customer has actually received the refund. This updates the payment record and Finance journal.</p>
            <label className="block text-sm font-medium text-gray-700">Refund method
              <select value={manualRefundMethod} onChange={event => setManualRefundMethod(event.target.value as 'cash' | 'bank_transfer')} className="input-field mt-1">
                <option value="cash">Cash</option>
                <option value="bank_transfer">Bank transfer</option>
              </select>
            </label>
            <label className="block text-sm font-medium text-gray-700">Refund reference *
              <input required maxLength={120} value={manualRefundReference} onChange={event => setManualRefundReference(event.target.value)} className="input-field mt-1" />
            </label>
            <div className="flex justify-end gap-2">
              <button onClick={() => setManualRefundPayment(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleManualRefund} disabled={processing !== null || !manualRefundReference.trim()} className="btn-primary">
                {processing ? 'Recording…' : 'Record refund'}
              </button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
