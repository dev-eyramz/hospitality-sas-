import { useState } from 'react';
import { Settings, Percent, Save, Plus } from 'lucide-react';
import { taxRatesApi, type TaxRateDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';

export function SettingsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: taxRates, loading, error, refresh } = useApi(
    () => taxRatesApi.list(venueId),
    [venueId]
  );
  const [saving, setSaving] = useState(false);
  const [newCategory, setNewCategory] = useState('');
  const [newRate, setNewRate] = useState('');
  const [addMode, setAddMode] = useState(false);
  const [saveMessage, setSaveMessage] = useState<string | null>(null);

  const handleSaveRate = async (category: string | null, ratePercentage: number) => {
    setSaving(true);
    setSaveMessage(null);
    try {
      await taxRatesApi.set(venueId, category, ratePercentage);
      setSaveMessage('Tax rate saved successfully');
      refresh();
    } catch {
      setSaveMessage('Failed to save tax rate');
    } finally {
      setSaving(false);
      setTimeout(() => setSaveMessage(null), 3000);
    }
  };

  const handleAddRate = async () => {
    if (!newRate) return;
    await handleSaveRate(newCategory || null, parseFloat(newRate));
    setAddMode(false);
    setNewCategory('');
    setNewRate('');
  };

  if (loading) return <LoadingSpinner message="Loading settings..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {saveMessage && (
        <div className={`rounded-lg p-3 text-sm ${saveMessage.includes('success') ? 'bg-green-50 text-green-800 border border-green-200' : 'bg-red-50 text-red-800 border border-red-200'}`}>
          {saveMessage}
        </div>
      )}

      <div className="card p-6">
        <div className="flex items-center gap-3 mb-6">
          <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center"><Percent size={20} className="text-brand-600" /></div>
          <div><h3 className="text-lg font-semibold">Tax Rates</h3><p className="text-sm text-gray-500">Configure venue and category-specific tax rates</p></div>
        </div>

        <div className="space-y-3">
          {(taxRates ?? []).map(tr => (
            <TaxRateRow
              key={tr.id}
              rate={tr}
              onSave={(rate) => handleSaveRate(tr.category, rate)}
              saving={saving}
            />
          ))}
        </div>

        {addMode ? (
          <div className="flex items-center gap-4 p-4 bg-gray-50 rounded-lg mt-3">
            <div className="flex-1">
              <input value={newCategory} onChange={e => setNewCategory(e.target.value)} className="input-field" placeholder="Category (leave empty for default)" />
            </div>
            <div className="flex items-center gap-2">
              <input type="number" step="0.01" value={newRate} onChange={e => setNewRate(e.target.value)} className="input-field w-24 text-right" placeholder="8.25" />
              <span className="text-sm text-gray-500">%</span>
            </div>
            <button onClick={handleAddRate} disabled={saving} className="btn-primary text-sm py-2">{saving ? 'Saving...' : 'Save'}</button>
            <button onClick={() => setAddMode(false)} className="btn-ghost text-sm py-2">Cancel</button>
          </div>
        ) : (
          <button onClick={() => setAddMode(true)} className="btn-secondary mt-4"><Plus size={16} className="mr-2" /> Add Category Rate</button>
        )}
      </div>

      <div className="card p-6">
        <div className="flex items-center gap-3 mb-6">
          <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center"><Settings size={20} className="text-brand-600" /></div>
          <div><h3 className="text-lg font-semibold">General Settings</h3><p className="text-sm text-gray-500">Venue and tenant configuration</p></div>
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
          <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Default Currency</label><select className="input-field"><option>USD ($)</option><option>EUR</option><option>GBP</option></select></div>
          <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Timezone</label><select className="input-field"><option>America/New_York</option><option>America/Chicago</option><option>America/Los_Angeles</option></select></div>
          <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Pay Period</label><select className="input-field"><option>Biweekly</option><option>Weekly</option><option>Semi-monthly</option></select></div>
        </div>
        <button className="btn-primary mt-4"><Save size={16} className="mr-2" /> Save Settings</button>
      </div>
    </div>
  );
}

function TaxRateRow({ rate, onSave, saving }: { rate: TaxRateDto; onSave: (rate: number) => void; saving: boolean }) {
  const [editing, setEditing] = useState(false);
  const [value, setValue] = useState(rate.ratePercentage.toFixed(2));

  return (
    <div className="flex items-center gap-4 p-4 bg-gray-50 rounded-lg">
      <div className="flex-1">
        <p className="font-medium text-gray-900">{rate.category || 'Default Rate'}</p>
        <p className="text-sm text-gray-500">{rate.category ? 'Category-specific rate' : 'Applied when no category match is found'}</p>
      </div>
      {editing ? (
        <>
          <div className="flex items-center gap-2">
            <input type="number" step="0.01" value={value} onChange={e => setValue(e.target.value)} className="input-field w-24 text-right" />
            <span className="text-sm text-gray-500">%</span>
          </div>
          <button onClick={() => { onSave(parseFloat(value)); setEditing(false); }} disabled={saving} className="btn-primary text-xs py-2">{saving ? '...' : 'Save'}</button>
          <button onClick={() => { setValue(rate.ratePercentage.toFixed(2)); setEditing(false); }} className="btn-ghost text-xs py-2">Cancel</button>
        </>
      ) : (
        <button onClick={() => setEditing(true)} className="text-sm font-medium text-brand-600 hover:text-brand-700">
          {rate.ratePercentage.toFixed(2)}%
        </button>
      )}
      {!rate.isActive && <span className="badge bg-gray-100 text-gray-500">Inactive</span>}
    </div>
  );
}
