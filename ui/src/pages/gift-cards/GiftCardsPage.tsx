import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { CreditCard, Plus, Eye } from 'lucide-react';
import { giftCardsApi, type GiftCardDetailDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const statusBadge: Record<string, string> = {
  Active: 'bg-green-100 text-green-800', Depleted: 'bg-gray-100 text-gray-600', Voided: 'bg-red-100 text-red-700',
};

export function GiftCardsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: cards, loading, error, refresh } = useApi(
    () => venueId ? giftCardsApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );

  const [showCreate, setShowCreate] = useState(false);
  const [showRedeem, setShowRedeem] = useState(false);
  const [showRefund, setShowRefund] = useState(false);
  const [refundCardId, setRefundCardId] = useState<string | null>(null);
  const [form, setForm] = useState({ amount: '50', paymentMethod: 'cash' as 'cash' | 'bank_transfer', purchaserName: '', purchaserEmail: '', recipientName: '', recipientEmail: '', message: '' });
  const [redeemForm, setRedeemForm] = useState({ code: '', amount: '25' });
  const [refundForm, setRefundForm] = useState({ amount: '', paymentMethod: 'cash' as 'cash' | 'bank_transfer', reference: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [detail, setDetail] = useState<GiftCardDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  const handleCreate = async () => {
    if (!venueId || !form.amount) return;
    setCreating(true);
    setFormError(null);
    try {
      const result = await giftCardsApi.create({
        venueId,
        amount: parseFloat(form.amount),
        paymentMethod: form.paymentMethod,
        purchaserName: form.purchaserName || undefined,
        purchaserEmail: form.purchaserEmail || undefined,
        recipientName: form.recipientName || undefined,
        recipientEmail: form.recipientEmail || undefined,
        message: form.message || undefined,
      });
      setShowCreate(false);
      setForm({ amount: '50', paymentMethod: 'cash', purchaserName: '', purchaserEmail: '', recipientName: '', recipientEmail: '', message: '' });
      setSuccessMsg(result.accountingPending
        ? `Gift card created. Code: ${result.code}. Finance journal pending: ${result.warning || 'reconcile accounting.'}`
        : `Gift card created! Code: ${result.code}`);
      setTimeout(() => setSuccessMsg(null), 5000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create gift card');
    } finally {
      setCreating(false);
    }
  };

  const handleRedeem = async () => {
    if (!redeemForm.code || !redeemForm.amount) return;
    setCreating(true);
    setFormError(null);
    try {
      const result = await giftCardsApi.redeem(redeemForm.code, parseFloat(redeemForm.amount));
      setShowRedeem(false);
      setRedeemForm({ code: '', amount: '25' });
      setSuccessMsg(result.accountingPending
        ? `Charged $${result.amountCharged}. Remaining balance: $${result.remainingBalance}. Finance journal pending: ${result.warning || 'reconcile accounting.'}`
        : `Charged $${result.amountCharged}. Remaining balance: $${result.remainingBalance}`);
      setTimeout(() => setSuccessMsg(null), 5000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to redeem gift card');
    } finally {
      setCreating(false);
    }
  };

  const handleRefund = async () => {
    if (!refundCardId || !refundForm.amount || !refundForm.reference.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      const result = await giftCardsApi.refund(
        refundCardId, parseFloat(refundForm.amount), refundForm.paymentMethod, refundForm.reference.trim());
      setShowRefund(false);
      setRefundCardId(null);
      setRefundForm({ amount: '', paymentMethod: 'cash', reference: '' });
      setSuccessMsg(result.accountingPending
        ? `Gift-card refund recorded. Finance journal pending: ${result.warning || 'reconcile accounting.'}`
        : 'Gift-card refund recorded and reconciled.');
      setTimeout(() => setSuccessMsg(null), 5000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to refund gift card');
    } finally {
      setCreating(false);
    }
  };

  const handleVoid = async (id: string) => {
    if (!await confirmAction('Are you sure you want to void this gift card?')) return;
    try {
      await giftCardsApi.void(id);
      setSuccessMsg('Gift card voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void gift card');
    }
  };

  const openDetail = async (id: string) => {
    setDetailLoading(true);
    setFormError(null);
    try {
      setDetail(await giftCardsApi.get(id));
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to load gift card details');
    } finally {
      setDetailLoading(false);
    }
  };

  const allCards = cards ?? [];
  const totalBalance = allCards.reduce((s, c) => s + c.currentBalance, 0);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading gift cards..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="card p-4"><p className="text-sm text-gray-500">Total Cards</p><p className="text-2xl font-bold">{allCards.length}</p></div>
        <div className="card p-4"><p className="text-sm text-gray-500">Active</p><p className="text-2xl font-bold text-green-600">{allCards.filter(c => c.status === 'Active').length}</p></div>
        <div className="card p-4"><p className="text-sm text-gray-500">Total Balance Outstanding</p><p className="text-2xl font-bold text-brand-600">${totalBalance.toFixed(2)}</p></div>
      </div>

      <div className="flex gap-3">
        {venueId && (
          <>
            <button onClick={() => setShowCreate(true)} className="btn-primary flex items-center gap-2"><Plus size={16} /> Issue Gift Card</button>
            <button onClick={() => setShowRedeem(true)} className="btn-secondary flex items-center gap-2"><CreditCard size={16} /> Redeem</button>
          </>
        )}
      </div>

      {allCards.length === 0 ? (
        <EmptyState title="No gift cards" description="Issue your first gift card to get started." />
      ) : (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead><tr className="border-b text-left text-gray-500">
              <th className="pb-2">Code</th><th className="pb-2">Original</th><th className="pb-2">Balance</th>
              <th className="pb-2">Status</th><th className="pb-2">Recipient</th><th className="pb-2">Actions</th>
            </tr></thead>
            <tbody>
              {allCards.map(c => (
                <tr key={c.id} className="border-b border-gray-100 hover:bg-gray-50">
                  <td className="py-3 font-mono text-xs">{c.code}</td>
                  <td className="py-3">${c.originalAmount.toFixed(2)}</td>
                  <td className="py-3 font-semibold">${c.currentBalance.toFixed(2)}</td>
                  <td className="py-3"><span className={`text-xs px-2 py-1 rounded-full ${statusBadge[c.status] || 'bg-gray-100'}`}>{c.status}</span></td>
                  <td className="py-3">{c.recipientName || '—'}</td>
                  <td className="py-3 flex gap-2 items-center">
                    <button onClick={() => void openDetail(c.id)} className="text-xs text-gray-600 hover:text-gray-900 flex items-center gap-1"><Eye size={12} /> Details</button>
                    {c.status === 'Active' && c.currentBalance > 0 && (
                      <button onClick={() => {
                        setRefundCardId(c.id);
                        setRefundForm({ amount: c.currentBalance.toFixed(2), paymentMethod: 'cash', reference: '' });
                        setShowRefund(true);
                      }} className="text-xs text-amber-700 hover:text-amber-900">Refund balance</button>
                    )}
                    {c.status === 'Active' && c.currentBalance === 0 && (
                      <button onClick={() => handleVoid(c.id)} className="text-xs text-red-600 hover:text-red-800">Void</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      </>}

      {showCreate && (
        <Modal title="Issue Gift Card" onClose={() => setShowCreate(false)}>
          <div className="space-y-3">
            <div>
              <label className="text-xs text-gray-500">Amount ($) *</label>
              <input type="number" min="1" step="5" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} className="input" />
            </div>
            <label className="block text-xs text-gray-500">Payment received by *
              <select value={form.paymentMethod} onChange={event => setForm({ ...form, paymentMethod: event.target.value as 'cash' | 'bank_transfer' })} className="input mt-1">
                <option value="cash">Cash</option>
                <option value="bank_transfer">Verified bank transfer</option>
              </select>
            </label>
            <div className="grid grid-cols-2 gap-3">
              <input placeholder="Purchaser name" value={form.purchaserName} onChange={(e) => setForm({ ...form, purchaserName: e.target.value })} className="input" />
              <input placeholder="Purchaser email" type="email" value={form.purchaserEmail} onChange={(e) => setForm({ ...form, purchaserEmail: e.target.value })} className="input" />
            </div>
            <div className="grid grid-cols-2 gap-3">
              <input placeholder="Recipient name" value={form.recipientName} onChange={(e) => setForm({ ...form, recipientName: e.target.value })} className="input" />
              <input placeholder="Recipient email" type="email" value={form.recipientEmail} onChange={(e) => setForm({ ...form, recipientEmail: e.target.value })} className="input" />
            </div>
            <textarea placeholder="Message (optional)" value={form.message} onChange={(e) => setForm({ ...form, message: e.target.value })} className="input" rows={2} />
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create'}</button>
            </div>
          </div>
        </Modal>
      )}

      {showRedeem && (
        <Modal title="Redeem Gift Card" onClose={() => setShowRedeem(false)}>
          <div className="space-y-3">
            <input placeholder="Gift card code *" value={redeemForm.code} onChange={(e) => setRedeemForm({ ...redeemForm, code: e.target.value.toUpperCase() })} className="input font-mono" />
            <div>
              <label className="text-xs text-gray-500">Amount to charge ($) *</label>
              <input type="number" min="0.01" step="1" value={redeemForm.amount} onChange={(e) => setRedeemForm({ ...redeemForm, amount: e.target.value })} className="input" />
            </div>
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowRedeem(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleRedeem} disabled={creating} className="btn-primary">{creating ? 'Redeeming...' : 'Redeem'}</button>
            </div>
          </div>
        </Modal>
      )}

      {showRefund && refundCardId && (
        <Modal title="Refund Gift Card Balance" onClose={() => setShowRefund(false)}>
          <div className="space-y-3">
            <label className="block text-xs text-gray-500">Refund amount ($) *
              <input type="number" min="0.01" step="0.01" value={refundForm.amount} onChange={event => setRefundForm({ ...refundForm, amount: event.target.value })} className="input mt-1" />
            </label>
            <label className="block text-xs text-gray-500">Refund method *
              <select value={refundForm.paymentMethod} onChange={event => setRefundForm({ ...refundForm, paymentMethod: event.target.value as 'cash' | 'bank_transfer' })} className="input mt-1">
                <option value="cash">Cash</option>
                <option value="bank_transfer">Bank transfer</option>
              </select>
            </label>
            <label className="block text-xs text-gray-500">Refund reference *
              <input required maxLength={120} value={refundForm.reference} onChange={event => setRefundForm({ ...refundForm, reference: event.target.value })} className="input mt-1" />
            </label>
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowRefund(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleRefund} disabled={creating || !refundForm.amount || !refundForm.reference.trim()} className="btn-primary">{creating ? 'Recording…' : 'Record refund'}</button>
            </div>
          </div>
        </Modal>
      )}

      {(detail || detailLoading) && (
        <Modal title="Gift Card Details" onClose={() => { if (!detailLoading) setDetail(null); }}>
          {detailLoading ? <LoadingSpinner message="Loading gift card..." /> : detail && (
            <div className="space-y-3 text-sm">
              <div className="space-y-1">
                <p><span className="font-medium text-gray-700">Code:</span> <span className="font-mono">{detail.code}</span></p>
                <p><span className="font-medium text-gray-700">Status:</span> <span className={`text-xs px-2 py-0.5 rounded-full ${statusBadge[detail.status] || 'bg-gray-100'}`}>{detail.status}</span></p>
                <p><span className="font-medium text-gray-700">Original amount:</span> ${detail.originalAmount.toFixed(2)}</p>
                <p><span className="font-medium text-gray-700">Current balance:</span> ${detail.currentBalance.toFixed(2)}</p>
                <p><span className="font-medium text-gray-700">Recipient:</span> {detail.recipientName || '—'} {detail.recipientEmail ? `(${detail.recipientEmail})` : ''}</p>
                <p><span className="font-medium text-gray-700">Purchaser:</span> {detail.purchaserName || '—'} {detail.purchaserEmail ? `(${detail.purchaserEmail})` : ''}</p>
                {detail.message && <p><span className="font-medium text-gray-700">Message:</span> {detail.message}</p>}
                {detail.expiresAt && <p><span className="font-medium text-gray-700">Expires:</span> {new Date(detail.expiresAt).toLocaleString()}</p>}
                <p><span className="font-medium text-gray-700">Created:</span> {new Date(detail.createdAt).toLocaleString()}</p>
              </div>
              <div>
                <p className="font-medium text-gray-700 mb-1">Transactions</p>
                {detail.transactions?.length ? (
                  <div className="space-y-1 max-h-48 overflow-auto border rounded-sm p-2">
                    {detail.transactions.map(tx => (
                      <div key={tx.id} className="flex justify-between gap-3 text-xs border-b border-gray-100 pb-1 last:border-0 last:pb-0">
                        <div>
                          <span className="font-medium">{tx.type}</span> ${tx.amount.toFixed(2)} → ${tx.balanceAfter.toFixed(2)}
                          {tx.paymentMethod && <span className="text-gray-500"> · {tx.paymentMethod.replace('_', ' ')}</span>}
                          <span className="text-gray-500"> · {tx.journalEntryId ? 'Finance journal linked' : 'Finance journal pending'}</span>
                          {tx.notes && <span className="text-gray-500"> · {tx.notes}</span>}
                        </div>
                        <span className="text-gray-500 whitespace-nowrap">{new Date(tx.createdAt).toLocaleString()}</span>
                      </div>
                    ))}
                  </div>
                ) : <p className="text-xs text-gray-500">No transactions recorded.</p>}
              </div>
              <div className="flex justify-end pt-1"><button onClick={() => setDetail(null)} className="btn-secondary">Close</button></div>
            </div>
          )}
        </Modal>
      )}
    </div>
  );
}
