import { useState } from 'react';
import { CreditCard, Plus } from 'lucide-react';
import { giftCardsApi } from '../../lib/services';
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
  const [form, setForm] = useState({ amount: '50', purchaserName: '', purchaserEmail: '', recipientName: '', recipientEmail: '', message: '' });
  const [redeemForm, setRedeemForm] = useState({ code: '', amount: '25' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const handleCreate = async () => {
    if (!venueId || !form.amount) return;
    setCreating(true);
    setFormError(null);
    try {
      const result = await giftCardsApi.create({
        venueId,
        amount: parseFloat(form.amount),
        purchaserName: form.purchaserName || undefined,
        purchaserEmail: form.purchaserEmail || undefined,
        recipientName: form.recipientName || undefined,
        recipientEmail: form.recipientEmail || undefined,
        message: form.message || undefined,
      });
      setShowCreate(false);
      setForm({ amount: '50', purchaserName: '', purchaserEmail: '', recipientName: '', recipientEmail: '', message: '' });
      setSuccessMsg(`Gift card created! Code: ${result.code}`);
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
      setSuccessMsg(`Charged $${result.amountCharged}. Remaining balance: $${result.remainingBalance}`);
      setTimeout(() => setSuccessMsg(null), 5000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to redeem gift card');
    } finally {
      setCreating(false);
    }
  };

  const handleVoid = async (id: string) => {
    if (!confirm('Are you sure you want to void this gift card?')) return;
    try {
      await giftCardsApi.void(id);
      setSuccessMsg('Gift card voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void gift card');
    }
  };

  if (loading) return <LoadingSpinner message="Loading gift cards..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allCards = cards ?? [];
  const totalBalance = allCards.reduce((s, c) => s + c.currentBalance, 0);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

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
                  <td className="py-3">
                    {c.status === 'Active' && (
                      <button onClick={() => handleVoid(c.id)} className="text-xs text-red-600 hover:text-red-800">Void</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {showCreate && (
        <Modal title="Issue Gift Card" onClose={() => setShowCreate(false)}>
          <div className="space-y-3">
            <div>
              <label className="text-xs text-gray-500">Amount ($) *</label>
              <input type="number" min="1" step="5" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} className="input" />
            </div>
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
    </div>
  );
}
