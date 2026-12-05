import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { CalendarRange, Pencil, Plus, ToggleLeft, ToggleRight, Trash2 } from 'lucide-react';
import { promotionsApi, venuesApi, type PromotionDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { EmptyState, ErrorBanner, LoadingSpinner, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

type PromotionForm = {
  code: string;
  description: string;
  discountType: 'Percent' | 'Fixed';
  discountValue: string;
  startsAt: string;
  endsAt: string;
  maxRedemptions: string;
};
const emptyForm: PromotionForm = {
  code: '', description: '', discountType: 'Percent', discountValue: '',
  startsAt: '', endsAt: '', maxRedemptions: '',
};

export function PromotionsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: promotions, loading, error, refresh } = useApi(
    () => venueId ? promotionsApi.list(venueId) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const { data: venue } = useApi(
    () => venueId ? venuesApi.get(venueId) : Promise.resolve(null),
    [venueId],
    !!venueId,
  );
  const [showCreate, setShowCreate] = useState(false);
  const [editing, setEditing] = useState<PromotionDto | null>(null);
  const [form, setForm] = useState<PromotionForm>(emptyForm);
  const [description, setDescription] = useState('');
  const [maxRedemptions, setMaxRedemptions] = useState('');
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState('');
  const [formError, setFormError] = useState('');
  const formatFixedDiscount = (amount: number) => venue?.currencyCode
    ? new Intl.NumberFormat(undefined, { style: 'currency', currency: venue.currencyCode }).format(amount)
    : `${amount.toFixed(2)} (venue currency unavailable)`;

  const create = async () => {
    const discountValue = Number(form.discountValue);
    const redemptionLimit = form.maxRedemptions ? Number(form.maxRedemptions) : undefined;
    if (!venueId || !form.code.trim() || !Number.isFinite(discountValue) || discountValue <= 0
      || (form.discountType === 'Percent' && discountValue > 100)
      || (redemptionLimit !== undefined && (!Number.isInteger(redemptionLimit) || redemptionLimit < 1))) {
      setFormError('Enter a code, a positive discount (up to 100% for percent discounts), and a valid optional redemption limit.');
      return;
    }
    if (form.startsAt && form.endsAt && new Date(form.endsAt) <= new Date(form.startsAt)) {
      setFormError('End date must be after start date.');
      return;
    }

    setSaving(true);
    setFormError('');
    setMessage('');
    try {
      await promotionsApi.create({
        venueId,
        code: form.code.trim().toUpperCase(),
        description: form.description.trim() || undefined,
        discountType: form.discountType === 'Percent' ? 0 : 1,
        discountValue,
        startsAt: form.startsAt ? new Date(form.startsAt).toISOString() : undefined,
        endsAt: form.endsAt ? new Date(form.endsAt).toISOString() : undefined,
        maxRedemptions: redemptionLimit,
      });
      setShowCreate(false);
      setForm(emptyForm);
      setMessage('Promotion created.');
      await refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not create promotion.');
    } finally {
      setSaving(false);
    }
  };

  const save = async () => {
    if (!editing) return;
    const limit = maxRedemptions ? Number(maxRedemptions) : undefined;
    if (limit !== undefined && (!Number.isInteger(limit) || limit < 1)) {
      setFormError('Redemption limit must be a positive whole number.');
      return;
    }
    setSaving(true);
    setFormError('');
    setMessage('');
    try {
      await promotionsApi.update(editing.id, {
        description,
        maxRedemptions: limit,
      });
      setEditing(null);
      setMessage('Promotion updated.');
      await refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not update promotion.');
    } finally {
      setSaving(false);
    }
  };

  const toggle = async (promotion: PromotionDto) => {
    setMessage('');
    setFormError('');
    try {
      await promotionsApi.update(promotion.id, { isActive: !promotion.isActive });
      setMessage(`Promotion ${promotion.isActive ? 'deactivated' : 'activated'}.`);
      await refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not update promotion status.');
    }
  };

  const remove = async (promotion: PromotionDto) => {
    if (!await confirmAction(`Delete promotion ${promotion.code}? Its existing redemption history may prevent deletion.`)) return;
    setMessage('');
    setFormError('');
    try {
      await promotionsApi.delete(promotion.id);
      setMessage('Promotion deleted.');
      await refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not delete promotion.');
    }
  };

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Promotions</h1>
        <p className="mt-1 text-sm text-gray-500">Manage venue promo codes and limits. Staff can redeem a code on an unpaid order from its detail view.</p>
      </div>
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>
      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-700">{message}</p>}
      {formError && !showCreate && !editing && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{formError}</p>}
      {venueId && <div className="flex justify-end"><button type="button" className="btn-primary" onClick={() => { setForm(emptyForm); setFormError(''); setShowCreate(true); }}><Plus size={16} className="mr-1" />New Promotion</button></div>}

      {loading ? <LoadingSpinner message="Loading promotions..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : !venueId ? <p className="text-sm text-gray-500">Select a venue to view and manage its promotions.</p>
        : (promotions ?? []).length === 0 ? (
        <EmptyState title="No promotions" description="Create a promo code to offer percentage or fixed-amount discounts." />
      ) : (
        <div className="card overflow-hidden">
          <div className="overflow-x-auto">
            <table className="w-full min-w-[760px]">
              <thead><tr className="border-b border-gray-200 bg-gray-50">
                <th className="px-5 py-3 text-left text-xs font-medium uppercase text-gray-500">Code</th>
                <th className="px-5 py-3 text-left text-xs font-medium uppercase text-gray-500">Discount</th>
                <th className="px-5 py-3 text-left text-xs font-medium uppercase text-gray-500">Availability</th>
                <th className="px-5 py-3 text-left text-xs font-medium uppercase text-gray-500">Redemptions</th>
                <th className="px-5 py-3 text-right text-xs font-medium uppercase text-gray-500">Actions</th>
              </tr></thead>
              <tbody className="divide-y divide-gray-100">
                {(promotions ?? []).map(promotion => (
                  <tr key={promotion.id}>
                    <td className="px-5 py-4">
                      <p className="font-semibold text-gray-900">{promotion.code}</p>
                      {promotion.description && <p className="text-xs text-gray-500">{promotion.description}</p>}
                    </td>
                    <td className="px-5 py-4 text-sm">{promotion.discountType === 'Percent' ? `${promotion.discountValue}%` : formatFixedDiscount(promotion.discountValue)}</td>
                    <td className="px-5 py-4">
                      <span className={`badge ${promotion.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-700'}`}>{promotion.isActive ? 'Active' : 'Inactive'}</span>
                      {(promotion.startsAt || promotion.endsAt) && <p className="mt-1 flex items-center gap-1 text-xs text-gray-500"><CalendarRange size={12} />{promotion.startsAt ? new Date(promotion.startsAt).toLocaleDateString() : 'Now'} – {promotion.endsAt ? new Date(promotion.endsAt).toLocaleDateString() : 'No end date'}</p>}
                    </td>
                    <td className="px-5 py-4 text-sm">{promotion.redemptionCount}{promotion.maxRedemptions ? ` / ${promotion.maxRedemptions}` : ' / unlimited'}</td>
                    <td className="px-5 py-4">
                      <div className="flex justify-end gap-1">
                        <button type="button" className="btn-ghost text-xs" onClick={() => { setEditing(promotion); setDescription(promotion.description ?? ''); setMaxRedemptions(promotion.maxRedemptions == null ? '' : String(promotion.maxRedemptions)); setFormError(''); }}><Pencil size={13} className="mr-1" />Edit</button>
                        <button type="button" className="btn-ghost text-xs" onClick={() => void toggle(promotion)}>{promotion.isActive ? <ToggleRight size={15} className="mr-1" /> : <ToggleLeft size={15} className="mr-1" />}{promotion.isActive ? 'Disable' : 'Enable'}</button>
                        <button type="button" className="btn-ghost text-xs text-red-600" onClick={() => void remove(promotion)}><Trash2 size={13} /></button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Promotion">
          <div className="space-y-4">
            {formError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{formError}</p>}
            <label className="block text-sm font-medium text-gray-700">Promo code<input className="input-field mt-1 uppercase" required maxLength={40} value={form.code} onChange={event => setForm({ ...form, code: event.target.value })} placeholder="e.g. WELCOME10" /></label>
            <label className="block text-sm font-medium text-gray-700">Description<input className="input-field mt-1" maxLength={240} value={form.description} onChange={event => setForm({ ...form, description: event.target.value })} /></label>
            <div className="grid gap-4 sm:grid-cols-2">
              <label className="block text-sm font-medium text-gray-700">Discount type<select className="input-field mt-1" value={form.discountType} onChange={event => setForm({ ...form, discountType: event.target.value as PromotionForm['discountType'] })}><option value="Percent">Percent</option><option value="Fixed">Fixed amount</option></select></label>
              <label className="block text-sm font-medium text-gray-700">
                Value{form.discountType === 'Fixed' && venue?.currencyCode ? ` (${venue.currencyCode})` : ''}
                <input className="input-field mt-1" type="number" min="0.01" step="0.01" max={form.discountType === 'Percent' ? 100 : undefined} value={form.discountValue} onChange={event => setForm({ ...form, discountValue: event.target.value })} />
              </label>
              <label className="block text-sm font-medium text-gray-700">Starts at (optional)<input className="input-field mt-1" type="datetime-local" value={form.startsAt} onChange={event => setForm({ ...form, startsAt: event.target.value })} /></label>
              <label className="block text-sm font-medium text-gray-700">Ends at (optional)<input className="input-field mt-1" type="datetime-local" value={form.endsAt} onChange={event => setForm({ ...form, endsAt: event.target.value })} /></label>
            </div>
            <label className="block text-sm font-medium text-gray-700">Maximum redemptions (optional)<input className="input-field mt-1" type="number" min="1" step="1" value={form.maxRedemptions} onChange={event => setForm({ ...form, maxRedemptions: event.target.value })} /></label>
            <div className="flex justify-end gap-3"><button type="button" className="btn-secondary" onClick={() => setShowCreate(false)}>Cancel</button><button type="button" className="btn-primary" disabled={saving} onClick={() => void create()}>{saving ? 'Creating...' : 'Create promotion'}</button></div>
          </div>
        </Modal>
      )}

      {editing && (
        <Modal onClose={() => setEditing(null)} title={`Edit ${editing.code}`}>
          <div className="space-y-4">
            {formError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{formError}</p>}
            <label className="block text-sm font-medium text-gray-700">Description<input className="input-field mt-1" maxLength={240} value={description} onChange={event => setDescription(event.target.value)} /></label>
            <label className="block text-sm font-medium text-gray-700">Maximum redemptions<input className="input-field mt-1" type="number" min="1" step="1" value={maxRedemptions} onChange={event => setMaxRedemptions(event.target.value)} /><span className="mt-1 block text-xs text-gray-500">Leave unchanged or set a new limit. Existing redemption counts cannot be reduced below the current count.</span></label>
            <div className="flex justify-end gap-3"><button type="button" className="btn-secondary" onClick={() => setEditing(null)}>Cancel</button><button type="button" className="btn-primary" disabled={saving} onClick={() => void save()}>{saving ? 'Saving...' : 'Save changes'}</button></div>
          </div>
        </Modal>
      )}
    </div>
  );
}
