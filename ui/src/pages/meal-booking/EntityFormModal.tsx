import { useEffect, useState } from 'react';
import { api } from '../../lib/api';
import { useDialogAccessibility } from '../../components/shared';
import { useRef } from 'react';
import type { ContractEntity, ContractEntityType, ContractMealPlan } from '../../lib/mealBookingTypes';

interface Props {
  open: boolean;
  onClose: () => void;
  onCreated: (entity: ContractEntity) => void;
  existing?: ContractEntity;
}

function createEntityForm(existing?: ContractEntity) {
  return {
    name: existing?.name || '',
    entityType: existing?.entityType || 'CORPORATE',
    billingMode: existing?.billingMode ?? 'PREPAID',
    creditLimit: existing?.creditLimit ?? 0,
    currency: existing?.currency || '',
    allowanceAmount: existing?.allowanceAmount ?? 0,
    allowancePeriod: existing?.allowancePeriod ?? '',
    allowExcessCopay: existing?.allowExcessCopay ?? false,
    cutoffHoursBefore: existing?.cutoffHoursBefore ?? null,
    mealTimesPerWeek: existing?.mealTimesPerWeek ?? null,
    mealTimesPerMonth: existing?.mealTimesPerMonth ?? null,
    activeDays: existing?.activeDays || '',
    contractMealPlanId: existing?.contractMealPlanId || '',
    adminName: existing?.adminName || '',
    adminEmail: existing?.adminEmail || '',
    adminPhone: existing?.adminPhone || '',
    contactAddress: existing?.contactAddress || '',
    payAsYouEatCollectionDays: existing?.payAsYouEatCollectionDays ?? null,
  };
}

export function EntityFormModal({ open, onClose, onCreated, existing }: Props) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose, open);
  const [form, setForm] = useState(() => createEntityForm(existing));
  const [plans, setPlans] = useState<ContractMealPlan[]>([]);
  const [planError, setPlanError] = useState('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    if (!open) return;
    setForm(createEntityForm(existing));
    setError('');
    setPlanError('');
    api.get<ContractMealPlan[]>('/meal-booking/plans')
      .then(data => setPlans(data.filter(plan => plan.isActive)))
      .catch(err => setPlanError(err instanceof Error ? err.message : 'Unable to load contract plans.'));
  }, [open, existing?.id]);

  if (!open) return null;

  function update<K extends keyof typeof form>(key: K, value: (typeof form)[K]) {
    setForm(prev => ({ ...prev, [key]: value }));
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!existing && !form.contractMealPlanId
      && (form.cutoffHoursBefore === null || !form.activeDays)) {
      setError('Set an order cut-off and select at least one ordering day.');
      return;
    }
    setSaving(true);
    setError('');
    try {
      const body = {
        ...form,
        contractMealPlanId: form.contractMealPlanId || null,
        allowancePeriod: form.allowancePeriod || null,
        mealTimesPerWeek: form.mealTimesPerWeek || null,
        mealTimesPerMonth: form.mealTimesPerMonth || null,
        adminName: form.adminName || null,
        adminEmail: form.adminEmail || null,
        adminPhone: form.adminPhone || null,
        contactAddress: form.contactAddress.trim() || null,
        payAsYouEatCollectionDays: form.billingMode === 'PAY_AS_YOU_EAT'
          ? form.payAsYouEatCollectionDays
          : null,
      };
      if (existing) {
        const updated = await api.put<ContractEntity>(`/meal-booking/entities/${existing.id}`, {
          ...body,
          clearContractMealPlan: !form.contractMealPlanId && Boolean(existing.contractMealPlanId),
          clearAllowancePeriod: !form.allowancePeriod && Boolean(existing.allowancePeriod),
          clearMealTimesPerWeek: form.mealTimesPerWeek === null && existing.mealTimesPerWeek !== null,
          clearMealTimesPerMonth: form.mealTimesPerMonth === null && existing.mealTimesPerMonth !== null,
          clearContactAddress: !form.contactAddress.trim() && Boolean(existing.contactAddress),
        });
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

  function applyPlan(planId: string) {
    const plan = plans.find(candidate => candidate.id === planId);
    if (!plan) {
      update('contractMealPlanId', '');
      return;
    }
    setForm(current => ({
      ...current,
      contractMealPlanId: plan.id,
      entityType: plan.entityType,
      billingMode: plan.billingMode,
      creditLimit: plan.creditLimit,
      currency: plan.currency,
      allowanceAmount: plan.allowanceAmount,
      allowancePeriod: plan.allowancePeriod ?? '',
      allowExcessCopay: plan.allowExcessCopay,
      cutoffHoursBefore: plan.cutoffHoursBefore,
      mealTimesPerWeek: plan.mealTimesPerWeek,
      mealTimesPerMonth: plan.mealTimesPerMonth,
      activeDays: plan.activeDays,
    }));
  }

  function changeEntityType(entityType: ContractEntityType) {
    setForm(current => ({
      ...current,
      entityType,
      contractMealPlanId: plans.some(plan =>
        plan.id === current.contractMealPlanId && plan.entityType === entityType)
        ? current.contractMealPlanId
        : '',
    }));
  }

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
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Entity Name *</label>
              <input required value={form.name} onChange={e => update('name', e.target.value)}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. Hubtel Ghana" />
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Entity Type *</label>
                <select value={form.entityType} onChange={e => changeEntityType(e.target.value as ContractEntityType)}
                className="w-full border rounded-lg px-3 py-2 text-sm">
                <option value="CORPORATE">Corporate / Institutional</option>
                  <option value="FAMILY">Family / Group</option>
                  <option value="OTHER">Other dedicated customer</option>
              </select>
            </div>
          </div>

          <div className="rounded-lg border border-blue-100 bg-blue-50 p-4">
            <label className="block text-sm font-medium text-gray-700 mb-1">Start from a contract plan</label>
            <select value={form.contractMealPlanId} onChange={e => applyPlan(e.target.value)}
              className="w-full border rounded-lg px-3 py-2 text-sm">
              <option value="">Set terms manually</option>
              {plans.filter(plan => plan.entityType === form.entityType).map(plan => (
                <option key={plan.id} value={plan.id}>{plan.name} · {plan.billingMode}</option>
              ))}
            </select>
            <p className="mt-1 text-xs text-gray-600">Plan terms are copied into this contract. Future plan edits will not change this contract.</p>
            {planError && <p role="alert" className="mt-1 text-xs text-amber-700">Could not load plans: {planError}</p>}
          </div>

          {/* Billing */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Billing Configuration</h3>
            <p className="text-xs text-amber-700">Allowance and co-pay are saved as contract terms but do not currently change order charges. The entity is billed the full order total; member co-pay is not collected.</p>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Billing Mode</label>
                <select value={form.billingMode} onChange={e => update('billingMode', e.target.value as 'PREPAID' | 'POSTPAID' | 'PAY_AS_YOU_EAT')}
                  className="w-full border rounded-lg px-3 py-2 text-sm">
                  <option value="PREPAID">Prepaid credit</option>
                  <option value="POSTPAID">Postpaid / Invoiced</option>
                  <option value="PAY_AS_YOU_EAT">Pay as you eat</option>
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Credit Limit</label>
                <input type="number" min={form.billingMode === 'POSTPAID' ? 0.01 : 0} step="0.01" required={form.billingMode === 'POSTPAID'} value={form.creditLimit} onChange={e => update('creditLimit', +e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Currency</label>
                <input maxLength={3} value={form.currency} onChange={e => update('currency', e.target.value.toUpperCase())}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
                {!existing && !form.contractMealPlanId && <p className="mt-1 text-xs text-gray-500">Leave blank to use the tenant’s configured currency.</p>}
              </div>
            </div>
            {form.billingMode === 'POSTPAID' && <p className="text-xs text-amber-700">Orders accumulate against the credit limit. Invoices are generated and marked paid manually; no automatic payment is taken.</p>}
            {form.billingMode === 'PAY_AS_YOU_EAT' && (
              <label className="block text-sm font-medium text-gray-700">
                Payment due window (days) *
                <input required type="number" min={1} max={365} value={form.payAsYouEatCollectionDays ?? ''}
                  onChange={event => update('payAsYouEatCollectionDays', event.target.value ? Number(event.target.value) : null)}
                  className="mt-1 block w-full rounded-lg border px-3 py-2 text-sm" />
                <span className="mt-1 block text-xs font-normal text-gray-600">The tenant sets this period. Orders not paid by then remain as outstanding debt.</span>
              </label>
            )}
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">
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
                    className="rounded-sm" />
                  Allow excess co-pay
                </label>
              </div>
            </div>
          </div>

          {/* Ordering Config */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Ordering Configuration</h3>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Cut-off (hours before)</label>
                <input type="number" min={0} max={168} required={!existing && !form.contractMealPlanId}
                  value={form.cutoffHoursBefore ?? ''}
                  onChange={e => update('cutoffHoursBefore', e.target.value === '' ? null : Number(e.target.value))}
                  className="w-full border rounded-lg px-3 py-2 text-sm" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Meals / Member / Week (cap)</label>
                <input type="number" value={form.mealTimesPerWeek ?? ''} onChange={e => update('mealTimesPerWeek', e.target.value ? +e.target.value : null)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Unlimited" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Meals / Member / Month (cap)</label>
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
              {!existing && !form.contractMealPlanId && !form.activeDays && (
                <p className="mt-2 text-xs text-amber-700">Select at least one ordering day when setting terms manually.</p>
              )}
            </div>
          </div>

          {/* Admin Contact */}
          <div className="bg-gray-50 rounded-lg p-4 space-y-4">
            <h3 className="font-semibold text-sm text-gray-900">Admin Contact</h3>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-3">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Admin Name</label>
                <input value={form.adminName} onChange={e => update('adminName', e.target.value)}
                  className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Optional" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1">Contact Address</label>
                <textarea value={form.contactAddress} onChange={event => update('contactAddress', event.target.value)}
                  maxLength={500} rows={2} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Optional" />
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
