import { promptAction } from '../../components/shared';
import { useState } from 'react';
import { Award, Plus, UserPlus, TrendingUp, Gift, History } from 'lucide-react';
import { loyaltyApi, type LoyaltyProgramDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

export function LoyaltyPage() {
  const [venueId, setVenueId] = useState('');
  const [selectedProgram, setSelectedProgram] = useState<LoyaltyProgramDto | null>(null);
  const [txAccountId, setTxAccountId] = useState<string | null>(null);

  const { data: programs, loading, error, refresh } = useApi(
    () => loyaltyApi.listPrograms(venueId),
    [venueId],
    !!venueId
  );

  const { data: accounts, loading: accountsLoading } = useApi(
    () => selectedProgram ? loyaltyApi.listAccounts(selectedProgram.id) : Promise.resolve([]),
    [selectedProgram?.id]
  );
  const { data: transactions, loading: txLoading, error: txError, refresh: refreshTx } = useApi(
    () => txAccountId ? loyaltyApi.listTransactions(txAccountId) : Promise.resolve([]),
    [txAccountId],
    !!txAccountId
  );

  const [showCreateProgram, setShowCreateProgram] = useState(false);
  const [showEnroll, setShowEnroll] = useState(false);
  const [programForm, setProgramForm] = useState({ name: '', pointsPerDollar: '1', pointsPerReward: '100', rewardAmount: '5' });
  const [enrollCustomerId, setEnrollCustomerId] = useState('');
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const handleCreateProgram = async () => {
    if (!programForm.name.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await loyaltyApi.createProgram({
        venueId,
        name: programForm.name,
        pointsPerDollar: parseFloat(programForm.pointsPerDollar) || 1,
        pointsPerReward: parseInt(programForm.pointsPerReward) || 100,
        rewardAmount: parseFloat(programForm.rewardAmount) || 5,
      });
      setShowCreateProgram(false);
      setProgramForm({ name: '', pointsPerDollar: '1', pointsPerReward: '100', rewardAmount: '5' });
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create program');
    } finally {
      setCreating(false);
    }
  };

  const handleEnroll = async () => {
    if (!selectedProgram || !enrollCustomerId) return;
    setCreating(true);
    setFormError(null);
    try {
      await loyaltyApi.enroll(selectedProgram.id, enrollCustomerId);
      setShowEnroll(false);
      setEnrollCustomerId('');
      setSuccessMsg('Customer enrolled successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to enroll customer');
    } finally {
      setCreating(false);
    }
  };

  const handleEarnPoints = async (accountId: string) => {
    const amount = await promptAction('Enter the customer’s order total to calculate points earned.', { title: 'Record points earned', confirmLabel: 'Calculate points', placeholder: 'Order total', inputType: 'number', required: true });
    if (!amount) return;
    try {
      const result = await loyaltyApi.earnPoints(accountId, parseFloat(amount));
      setSuccessMsg(`Earned ${result.pointsEarned} points! New balance: ${result.newBalance}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to earn points');
    }
  };

  const handleRedeemPoints = async (accountId: string) => {
    try {
      const result = await loyaltyApi.redeemPoints(accountId);
      setSuccessMsg(`Redeemed ${result.pointsRedeemed} points! Reward: $${result.rewardAmount}. Balance: ${result.newBalance}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to redeem points');
    }
  };

  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading loyalty programs..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const allPrograms = programs ?? [];
  const allAccounts = accounts ?? [];

  return (
    <div className="space-y-6">
      {venueSelector}

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {/* Programs */}
      <div className="flex justify-between items-center">
        <h2 className="text-lg font-semibold text-gray-900">Loyalty Programs</h2>
        {venueId && (
          <button onClick={() => setShowCreateProgram(true)} className="btn-primary flex items-center gap-2">
            <Plus size={16} /> Create Program
          </button>
        )}
      </div>

      {allPrograms.length === 0 ? (
        <EmptyState title="No loyalty programs" description="Create a loyalty program to start rewarding customers." />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
          {allPrograms.map(p => (
            <div key={p.id}
              className={`card p-4 cursor-pointer transition-shadow hover:shadow-md ${selectedProgram?.id === p.id ? 'ring-2 ring-brand-500' : ''}`}
              onClick={() => setSelectedProgram(selectedProgram?.id === p.id ? null : p)}>
              <div className="flex items-center gap-3">
                <div className="w-10 h-10 bg-amber-100 rounded-full flex items-center justify-center">
                  <Award size={20} className="text-amber-600" />
                </div>
                <div>
                  <p className="font-semibold text-gray-900">{p.name}</p>
                  <span className={`text-xs px-2 py-0.5 rounded-full ${p.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-600'}`}>
                    {p.isActive ? 'Active' : 'Inactive'}
                  </span>
                </div>
              </div>
              <div className="mt-3 grid grid-cols-3 gap-2 text-xs text-center">
                <div className="bg-gray-50 p-2 rounded-sm">
                  <p className="font-semibold text-gray-900">{p.pointsPerDollar}</p>
                  <p className="text-gray-500">pts/$</p>
                </div>
                <div className="bg-gray-50 p-2 rounded-sm">
                  <p className="font-semibold text-gray-900">{p.pointsPerReward}</p>
                  <p className="text-gray-500">pts/reward</p>
                </div>
                <div className="bg-gray-50 p-2 rounded-sm">
                  <p className="font-semibold text-gray-900">${p.rewardAmount}</p>
                  <p className="text-gray-500">reward</p>
                </div>
              </div>
            </div>
          ))}
        </div>
      )}

      {/* Accounts for selected program */}
      {selectedProgram && (
        <div className="card p-6">
          <div className="flex justify-between items-center mb-4">
            <h3 className="text-lg font-semibold">{selectedProgram.name} — Members</h3>
            <button onClick={() => setShowEnroll(true)} className="btn-secondary flex items-center gap-2">
              <UserPlus size={16} /> Enroll Customer
            </button>
          </div>
          {accountsLoading ? <LoadingSpinner message="Loading accounts..." /> : allAccounts.length === 0 ? (
            <p className="text-sm text-gray-500">No members enrolled yet.</p>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead><tr className="border-b text-left text-gray-500">
                  <th className="pb-2">Customer</th><th className="pb-2">Balance</th>
                  <th className="pb-2">Earned</th><th className="pb-2">Redeemed</th><th className="pb-2">Actions</th>
                </tr></thead>
                <tbody>
                  {allAccounts.map(a => (
                    <tr key={a.id} className="border-b border-gray-100">
                      <td className="py-3 font-medium">{a.customerName}</td>
                      <td className="py-3"><span className="font-semibold text-brand-600">{a.pointsBalance}</span> pts</td>
                      <td className="py-3 text-green-600">{a.lifetimePointsEarned}</td>
                      <td className="py-3 text-amber-600">{a.lifetimePointsRedeemed}</td>
                      <td className="py-3 flex gap-2">
                        <button onClick={() => handleEarnPoints(a.id)} className="text-xs bg-green-50 text-green-700 px-2 py-1 rounded-sm hover:bg-green-100">
                          <TrendingUp size={12} className="inline mr-1" /> Earn
                        </button>
                        <button onClick={() => handleRedeemPoints(a.id)} className="text-xs bg-amber-50 text-amber-700 px-2 py-1 rounded-sm hover:bg-amber-100">
                          <Gift size={12} className="inline mr-1" /> Redeem
                        </button>
                        <button onClick={() => setTxAccountId(txAccountId === a.id ? null : a.id)} className="text-xs bg-blue-50 text-blue-700 px-2 py-1 rounded-sm hover:bg-blue-100">
                          <History size={12} className="inline mr-1" /> Transactions
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {txAccountId && (
            <div className="mt-6 border-t border-gray-100 pt-4">
              <div className="flex items-center justify-between mb-3">
                <h4 className="font-semibold text-gray-900">Loyalty Transactions</h4>
                <button onClick={() => refreshTx()} className="btn-ghost text-xs py-1.5">Refresh</button>
              </div>
              {txLoading ? <LoadingSpinner message="Loading transactions..." /> : txError ? <ErrorBanner error={txError} onRetry={refreshTx} /> : (transactions ?? []).length === 0 ? (
                <p className="text-sm text-gray-500">No transactions recorded for this account.</p>
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full text-sm">
                    <thead><tr className="border-b text-left text-gray-500"><th className="pb-2">Date</th><th className="pb-2">Type</th><th className="pb-2">Points</th><th className="pb-2">Order</th><th className="pb-2">Notes</th></tr></thead>
                    <tbody>
                      {(transactions ?? []).map(tx => (
                        <tr key={tx.id} className="border-b border-gray-100">
                          <td className="py-2 text-gray-600">{new Date(tx.createdAt).toLocaleString()}</td>
                          <td className="py-2">{tx.type}</td>
                          <td className={`py-2 font-medium ${tx.points >= 0 ? 'text-green-700' : 'text-amber-700'}`}>{tx.points > 0 ? '+' : ''}{tx.points}</td>
                          <td className="py-2 text-gray-600">{tx.referenceOrderId ? tx.referenceOrderId.slice(0, 8) : '—'}</td>
                          <td className="py-2 text-gray-600">{tx.notes || '—'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          )}
        </div>
      )}

      {/* Create Program Modal */}
      {showCreateProgram && (
        <Modal title="Create Loyalty Program" onClose={() => setShowCreateProgram(false)}>
          <div className="space-y-3">
            <input placeholder="Program name *" value={programForm.name} onChange={(e) => setProgramForm({ ...programForm, name: e.target.value })} className="input" />
            <div className="grid grid-cols-3 gap-3">
              <div>
                <label className="text-xs text-gray-500">Points per $</label>
                <input type="number" step="0.1" value={programForm.pointsPerDollar} onChange={(e) => setProgramForm({ ...programForm, pointsPerDollar: e.target.value })} className="input" />
              </div>
              <div>
                <label className="text-xs text-gray-500">Points per reward</label>
                <input type="number" value={programForm.pointsPerReward} onChange={(e) => setProgramForm({ ...programForm, pointsPerReward: e.target.value })} className="input" />
              </div>
              <div>
                <label className="text-xs text-gray-500">Reward ($)</label>
                <input type="number" step="0.5" value={programForm.rewardAmount} onChange={(e) => setProgramForm({ ...programForm, rewardAmount: e.target.value })} className="input" />
              </div>
            </div>
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowCreateProgram(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreateProgram} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create'}</button>
            </div>
          </div>
        </Modal>
      )}

      {/* Enroll Modal */}
      {showEnroll && (
        <Modal title="Enroll Customer" onClose={() => setShowEnroll(false)}>
          <div className="space-y-3">
            <input placeholder="Customer ID" value={enrollCustomerId} onChange={(e) => setEnrollCustomerId(e.target.value)} className="input" />
            <p className="text-xs text-gray-500">Enter the customer ID to enroll in {selectedProgram?.name}.</p>
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowEnroll(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleEnroll} disabled={creating} className="btn-primary">{creating ? 'Enrolling...' : 'Enroll'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
