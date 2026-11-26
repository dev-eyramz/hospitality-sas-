import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Plus, Percent, Trash2 } from 'lucide-react';
import { taxRatesApi, type TaxRateDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

export function TaxRatesPage() {
  const [venueId, setVenueId] = useState('');
  const { data: rates, loading, error, refresh } = useApi(
    () => venueId ? taxRatesApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );
  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ category: '', ratePercentage: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const handleCreate = async () => {
    if (!venueId || !form.ratePercentage) return;
    setCreating(true);
    setFormError(null);
    try {
      await taxRatesApi.set(venueId, form.category || null, parseFloat(form.ratePercentage) || 0);
      setShowModal(false);
      setForm({ category: '', ratePercentage: '' });
      setSuccessMsg('Tax rate created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create tax rate');
    } finally {
      setCreating(false);
    }
  };

  const handleDeactivate = async (rate: TaxRateDto) => {
    if (!await confirmAction(`Deactivate this ${rate.category || 'default'} tax rate (${rate.ratePercentage}%)?`)) return;
    try {
      await taxRatesApi.deactivate(rate.id);
      setSuccessMsg('Tax rate deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate tax rate');
    }
  };

  const allRates = rates ?? [];
  const activeRates = allRates.filter(r => r.isActive);
  const inactiveRates = allRates.filter(r => !r.isActive);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading tax rates..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      <div className="flex justify-between items-center">
        <div>
          <h3 className="text-lg font-semibold">Tax Rates</h3>
          <p className="text-sm text-gray-500 mt-1">Configure tax rates for different categories</p>
        </div>
        {venueId && <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Tax Rate</button>}
      </div>

      {activeRates.length === 0 ? (
        <EmptyState title="No tax rates configured" description="Add a tax rate to apply taxes to orders" />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
          {activeRates.map(rate => (
            <div key={rate.id} className="card p-6">
              <div className="flex items-start justify-between mb-3">
                <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center">
                  <Percent size={20} className="text-brand-600" />
                </div>
                <span className="badge bg-green-100 text-green-800">Active</span>
              </div>
              <p className="text-sm text-gray-500 mb-1">{rate.category || 'Default Rate'}</p>
              <p className="text-3xl font-bold text-gray-900">{rate.ratePercentage}%</p>
              <div className="mt-4 pt-3 border-t border-gray-100">
                <button onClick={() => handleDeactivate(rate)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><Trash2 size={12} /> Deactivate</button>
              </div>
            </div>
          ))}
        </div>
      )}

      {inactiveRates.length > 0 && (
        <div>
          <h4 className="text-sm font-semibold text-gray-500 mb-3">Inactive Rates ({inactiveRates.length})</h4>
          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
            {inactiveRates.map(rate => (
              <div key={rate.id} className="card p-5 opacity-60">
                <div className="flex items-center justify-between">
                  <p className="text-sm text-gray-500">{rate.category || 'Default Rate'}</p>
                  <span className="badge bg-gray-100 text-gray-600">Inactive</span>
                </div>
                <p className="text-xl font-bold text-gray-700 mt-1">{rate.ratePercentage}%</p>
              </div>
            ))}
          </div>
        </div>
      )}
      </>}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Tax Rate">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Category (optional)</label><input value={form.category} onChange={e => setForm({ ...form, category: e.target.value })} className="input-field" placeholder="e.g. Alcohol, Food, General. Leave empty for default." /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Rate Percentage</label><input type="number" step="0.01" min="0" max="100" value={form.ratePercentage} onChange={e => setForm({ ...form, ratePercentage: e.target.value })} className="input-field" placeholder="e.g. 8.5" /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreate} disabled={creating || !form.ratePercentage} className="btn-primary">{creating ? 'Creating...' : 'Create Tax Rate'}</button></div>
          </div>
        </Modal>
      )}
    </div>
  );
}
