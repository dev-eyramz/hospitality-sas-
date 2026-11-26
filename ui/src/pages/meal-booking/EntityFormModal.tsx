import { useState } from 'react';
import { api } from '../../lib/api';
import { useDialogAccessibility } from '../../components/shared';
import { useRef } from 'react';
import type { ContractEntity } from '../../lib/mealBookingTypes';

interface Props {
  open: boolean;
  onClose: () => void;
  onCreated: (entity: ContractEntity) => void;
  existing?: ContractEntity;
}

export function EntityFormModal({ open, onClose, onCreated, existing }: Props) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose, open);
  const [form, setForm] = useState({
    name: existing?.name || '',
    entityType: existing?.entityType || 'CORPORATE',
    billingMode: existing?.billingMode || 'PREPAID',
    creditLimit: existing?.creditLimit ?? 5000,
    currency: existing?.currency || 'GHS',
    allowanceAmount: existing?.allowanceAmount ?? 25,
    allowancePeriod: existing?.allowancePeriod || 'DAILY',
    allowExcessCopay: existing?.allowExcessCopay ?? false,
    cutoffHoursBefore: existing?.cutoffHoursBefore ?? 14,
    mealTimesPerWeek: existing?.mealTimesPerWeek ?? null,
    mealTimesPerMonth: existing?.mealTimesPerMonth ?? null,
    activeDays: existing?.activeDays || 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    adminName: existing?.adminName || '',
    adminEmail: existing?.adminEmail || '',
    adminPhone: existing?.adminPhone || '',
  });
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  if (!open) return null;

  function update<K extends keyof typeof form>(key: K, value: (typeof form)[K]) {
    setForm(prev => ({ ...prev, [key]: value }));
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError('');
    try {
      const body = {
        ...form,
        mealTimesPerWeek: form.mealTimesPerWeek || null,
        mealTimesPerMonth: form.mealTimesPerMonth || null,
        adminName: form.adminName || null,
        adminEmail: form.adminEmail || null,
        adminPhone: form.adminPhone || null,
      };
      if (existing) {
        const updated = await api.put<ContractEntity>(`/meal-booking/entities/${existing.id}`, body);
        onCreated(updated);
      } else {
        const created = await api.post<ContractEntity>('/meal-booking/entities', body);
        onCreated(created);
      }
    } catch (err: any) {
      setError(err.message || 'Failed to save');
    } finally {
      setSaving(false);
    }
  }

  const days = ['MONDAY', 'TUESDAY', 'WEDNESDAY', 'THURSDAY', 'FRIDAY', 'SATURDAY', 'SUNDAY'];
  const activeDaysList = form.activeDays.split(',');

  function toggleDay(day: string) {
    const list = activeDaysList.includes(day)
      ? activeDaysList.filter(d => d !== day)
      : [...activeDaysList, day];
    update('activeDays', list.join(','));
  }

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="entity-dialog-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-2xl sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="entity-dialog-title" className="text-xl font-bold mb-4">{existing ? 'Edit' : 'Create'} Contract Entity</h2>
        {error && <div role="alert" className="bg-red-50 text-red-700 p-3 rounded-lg mb-4 text-sm">{error}</div>}
        <form onSubmit={handleSubmit} className="space-y-4">
          {/* Basic Info */}
          <div className="grid grid-cols-2 gap-4">
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Entity Name *</label>
              <input required value={form.name} onChange={e => update('name', e.target.value)}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. Hubtel Ghana" />
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Entity Type *</label>
              <select value={form.entityType} onChange={e => update('entityType', e.target.value as 'CORPORATE' | 'FAMILY')}
                className="w-full border rounded-lg px-3 py-2 text-sm">
                <option value="CORPORATE">Corporate / Institutional</option>
                <option value="FAMILY">Family / Individual</option>
              </select>
            </div>
          </div>

          {/* Billing */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Billing Configuration</h3>
            <div className="grid grid-cols-3 gap-4">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Billing Mode</label>
                <select value={form.billingMode} onChange={e => update('billingMode', e.target.value as 'PREPAID' | 'POSTPAID' | 'PAY_AS_YOU_EAT')}
                  className="w-full border rounded-lg px-3 py-2 text-sm">
                  <option value="PREPAID">Prepaid</option>
                  <option value="POSTPAID">Postpaid / Invoiced</option>
                  <option value="PAY_AS_YOU_EAT">Pay-As-You-Eat</option>
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Credit Limit</label>
                <input type="number" value={form.creditLimit} onChange={e => update('creditLimit', +e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Currency</label>
                <input value={form.currency} onChange={e => update('currency', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
            </div>
            <div className="grid grid-cols-3 gap-4">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Allowance Amount</label>
                <input type="number" step="0.01" value={form.allowanceAmount} onChange={e => update('allowanceAmount', +e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Allowance Period</label>
                <select value={form.allowancePeriod} onChange={e => update('allowancePeriod', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm">
                  <option value="">None</option>
                  <option value="DAILY">Daily</option>
                  <option value="WEEKLY">Weekly</option>
                  <option value="MONTHLY">Monthly</option>
                </select>
              </div>
              <div className="flex items-end">
                <label className="flex items-center gap-2 text-sm">
                  <input type="checkbox" checked={form.allowExcessCopay} onChange={e => update('allowExcessCopay', e.target.checked)}
                    className="rounded" />
                  Allow excess co-pay
                </label>
              </div>
            </div>
          </div>

          {/* Ordering Config */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Ordering Configuration</h3>
            <div className="grid grid-cols-3 gap-4">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Cut-off (hours before)</label>
                <input type="number" value={form.cutoffHoursBefore} onChange={e => update('cutoffHoursBefore', +e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Meals / Week (cap)</label>
                <input type="number" value={form.mealTimesPerWeek ?? ''} onChange={e => update('mealTimesPerWeek', e.target.value ? +e.target.value : null)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Unlimited" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Meals / Month (cap)</label>
                <input type="number" value={form.mealTimesPerMonth ?? ''} onChange={e => update('mealTimesPerMonth', e.target.value ? +e.target.value : null)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Unlimited" />
              </div>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-2">Active Days</label>
              <div className="flex flex-wrap gap-2">
                {days.map(day => (
                  <button key={day} type="button" onClick={() => toggleDay(day)}
                    className={`px-3 py-1 rounded-full text-xs font-medium ${
                      activeDaysList.includes(day) ? 'bg-blue-600 text-white' : 'bg-gray-200 text-gray-600 hover:bg-gray-300'
                    }`}>{day.slice(0, 3)}</button>
                ))}
              </div>
            </div>
          </div>

          {/* Admin Contact */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Admin Contact</h3>
            <div className="grid grid-cols-3 gap-4">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Admin Name</label>
                <input value={form.adminName} onChange={e => update('adminName', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Optional" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Admin Email</label>
                <input type="email" value={form.adminEmail} onChange={e => update('adminEmail', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Optional" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Admin Phone</label>
                <input value={form.adminPhone} onChange={e => update('adminPhone', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Optional" />
              </div>
            </div>
          </div>

          {/* Actions */}
          <div className="flex justify-end gap-3 pt-2">
            <button type="button" onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
            <button type="submit" disabled={saving} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
              {saving ? 'Saving...' : existing ? 'Update Entity' : 'Create Entity'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}
