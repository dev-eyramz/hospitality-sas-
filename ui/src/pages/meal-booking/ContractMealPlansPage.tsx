import { useEffect, useState } from 'react';
import { CheckCircle, Edit2, Plus, RefreshCw, XCircle } from 'lucide-react';
import { confirmAction } from '../../components/shared';
import { api } from '../../lib/api';
import type { ContractMealPlan } from '../../lib/mealBookingTypes';

type PlanForm = Omit<ContractMealPlan, 'id' | 'tenantId' | 'createdAt' | 'updatedAt' | 'cutoffHoursBefore'> & {
  cutoffHoursBefore: number | '';
};

const days = ['MONDAY', 'TUESDAY', 'WEDNESDAY', 'THURSDAY', 'FRIDAY', 'SATURDAY', 'SUNDAY'];
const emptyForm: PlanForm = {
  name: '',
  description: '',
  entityType: 'CORPORATE',
  billingMode: 'PREPAID',
  creditLimit: 0,
  currency: '',
  allowanceAmount: 0,
  allowancePeriod: '',
  allowExcessCopay: false,
  cutoffHoursBefore: '',
  mealTimesPerWeek: null,
  mealTimesPerMonth: null,
  activeDays: '',
  isActive: true,
};

export function ContractMealPlansPage() {
  const [plans, setPlans] = useState<ContractMealPlan[]>([]);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [showForm, setShowForm] = useState(false);
  const [editing, setEditing] = useState<ContractMealPlan | null>(null);
  const [form, setForm] = useState<PlanForm>(emptyForm);

  async function loadPlans() {
    setLoading(true);
    setError('');
    try {
      setPlans(await api.get<ContractMealPlan[]>('/meal-booking/plans'));
    } catch (loadError) {
      setError(loadError instanceof Error ? loadError.message : 'Failed to load contract plans.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => { void loadPlans(); }, []);

  function startCreate() {
    setEditing(null);
    setShowForm(true);
    setForm({ ...emptyForm });
    setError('');
    setMessage('');
  }

  function startEdit(plan: ContractMealPlan) {
    setEditing(plan);
    setShowForm(true);
    setForm({
      name: plan.name,
      description: plan.description ?? '',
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
      isActive: plan.isActive,
    });
    setError('');
    setMessage('');
  }

  function update<K extends keyof PlanForm>(key: K, value: PlanForm[K]) {
    setForm(current => ({ ...current, [key]: value }));
  }

  async function savePlan(event: React.FormEvent) {
    event.preventDefault();
    if (form.cutoffHoursBefore === '' || !form.activeDays) {
      setError('Set an order cut-off and select at least one active day.');
      return;
    }
    setSaving(true);
    setError('');
    setMessage('');
    const body = {
      ...form,
      cutoffHoursBefore: Number(form.cutoffHoursBefore),
      name: form.name.trim(),
      description: form.description?.trim() || null,
      allowancePeriod: form.allowancePeriod || null,
      mealTimesPerWeek: form.mealTimesPerWeek || null,
      mealTimesPerMonth: form.mealTimesPerMonth || null,
    };
    try {
      if (editing) await api.put(`/meal-booking/plans/${editing.id}`, body);
      else await api.post('/meal-booking/plans', body);
      setMessage(editing ? 'Contract plan updated.' : 'Contract plan created.');
      setEditing(null);
      setShowForm(false);
      await loadPlans();
    } catch (saveError) {
      setError(saveError instanceof Error ? saveError.message : 'Failed to save contract plan.');
    } finally {
      setSaving(false);
    }
  }

  async function setPlanActive(plan: ContractMealPlan, isActive: boolean) {
    if (!isActive && !await confirmAction(`Deactivate "${plan.name}"? Existing contracts keep their copied terms.`)) return;
    setError('');
    setMessage('');
    try {
      if (isActive) {
        await api.put(`/meal-booking/plans/${plan.id}`, { ...plan, isActive: true });
      } else {
        await api.post(`/meal-booking/plans/${plan.id}/deactivate`);
      }
      setMessage(isActive ? 'Contract plan reactivated.' : 'Contract plan deactivated.');
      await loadPlans();
    } catch (saveError) {
      setError(saveError instanceof Error ? saveError.message : 'Failed to update contract plan.');
    }
  }

  function toggleDay(day: string) {
    const current = form.activeDays.split(',').filter(Boolean);
    const next = current.includes(day) ? current.filter(item => item !== day) : [...current, day];
    update('activeDays', days.filter(item => next.includes(item)).join(','));
  }

  return (
    <div className="space-y-5">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-gray-900">Group &amp; Institution Plans</h1>
          <p className="text-sm text-gray-500 mt-1">
            Save reusable terms for institutions, groups, families, and other dedicated customers. Applying a plan copies its settings; later edits do not change existing contracts.
          </p>
        </div>
        {!showForm && (
          <button type="button" onClick={startCreate} className="flex items-center gap-2 rounded-lg bg-blue-600 px-4 py-2 text-sm font-medium text-white hover:bg-blue-700">
            <Plus size={16} /> New Plan
          </button>
        )}
      </div>

      {error && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}
      {message && <div role="status" className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-700">{message}</div>}

      {showForm ? (
        <form onSubmit={savePlan} className="space-y-4 rounded-xl border bg-white p-5">
          <div className="flex items-center justify-between">
            <h2 className="font-semibold">{editing ? `Edit ${editing.name}` : 'Create Contract Plan'}</h2>
            <button type="button" onClick={() => setShowForm(false)} className="text-sm text-gray-500 hover:text-gray-800">Close</button>
          </div>
          <div className="grid gap-4 md:grid-cols-2">
            <label className="text-sm font-medium text-gray-700">
              Plan name *
              <input required maxLength={100} value={form.name} onChange={event => update('name', event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="e.g. Staff Lunch - Weekdays" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Contract type *
              <select value={form.entityType} onChange={event => update('entityType', event.target.value as PlanForm['entityType'])} className="mt-1 w-full rounded-lg border px-3 py-2">
                <option value="CORPORATE">Corporate / Institution</option>
                <option value="FAMILY">Family / Group</option>
                <option value="OTHER">Other dedicated customer</option>
              </select>
            </label>
            <label className="text-sm font-medium text-gray-700 md:col-span-2">
              Description
              <textarea maxLength={1000} value={form.description ?? ''} onChange={event => update('description', event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" rows={2} placeholder="Optional notes about this contract offer" />
            </label>
          </div>

          <div className="grid gap-4 rounded-lg bg-gray-50 p-4 md:grid-cols-3">
            <label className="text-sm font-medium text-gray-700">
              Billing mode
              <select value={form.billingMode} onChange={event => update('billingMode', event.target.value as PlanForm['billingMode'])} className="mt-1 w-full rounded-lg border px-3 py-2">
                <option value="PREPAID">Prepaid credit</option>
                <option value="POSTPAID">Postpaid / invoice</option>
                <option value="PAY_AS_YOU_EAT">Pay as you eat</option>
              </select>
            </label>
            <label className="text-sm font-medium text-gray-700">
              Credit limit {form.billingMode === 'POSTPAID' && '*'}
              <input required={form.billingMode === 'POSTPAID'} min={form.billingMode === 'POSTPAID' ? 0.01 : 0} step="0.01" type="number" value={form.creditLimit} onChange={event => update('creditLimit', +event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Currency *
              <input required minLength={3} maxLength={3} value={form.currency} onChange={event => update('currency', event.target.value.toUpperCase())} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="ISO 4217 code" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Member allowance
              <input min={0} step="0.01" type="number" value={form.allowanceAmount} onChange={event => update('allowanceAmount', +event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Allowance period
              <select value={form.allowancePeriod ?? ''} onChange={event => update('allowancePeriod', event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2">
                <option value="">None</option><option value="DAILY">Daily</option><option value="WEEKLY">Weekly</option><option value="MONTHLY">Monthly</option>
              </select>
            </label>
            <label className="flex items-center gap-2 self-end pb-2 text-sm text-gray-700">
              <input type="checkbox" checked={form.allowExcessCopay} onChange={event => update('allowExcessCopay', event.target.checked)} />
              Allow excess co-pay
            </label>
            <label className="text-sm font-medium text-gray-700">
              Meal cut-off (hours) *
              <input required min={0} max={168} type="number" value={form.cutoffHoursBefore} onChange={event => update('cutoffHoursBefore', event.target.value === '' ? '' : Number(event.target.value))} className="mt-1 w-full rounded-lg border px-3 py-2" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Meals per member / week
              <input min={1} type="number" value={form.mealTimesPerWeek ?? ''} onChange={event => update('mealTimesPerWeek', event.target.value ? +event.target.value : null)} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="No limit" />
            </label>
            <label className="text-sm font-medium text-gray-700">
              Meals per member / month
              <input min={1} type="number" value={form.mealTimesPerMonth ?? ''} onChange={event => update('mealTimesPerMonth', event.target.value ? +event.target.value : null)} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="No limit" />
            </label>
            <div className="md:col-span-3">
              <span className="block text-sm font-medium text-gray-700 mb-2">Active days</span>
              <div className="flex flex-wrap gap-2">
                {days.map(day => (
                  <label key={day} className={`cursor-pointer rounded-full px-3 py-1 text-xs font-medium ${form.activeDays.split(',').includes(day) ? 'bg-blue-600 text-white' : 'bg-gray-200 text-gray-700'}`}>
                    <input type="checkbox" className="sr-only" checked={form.activeDays.split(',').includes(day)} onChange={() => toggleDay(day)} />
                    {day.slice(0, 3)}
                  </label>
                ))}
              </div>
              {!form.activeDays && <p className="mt-2 text-xs text-amber-700">Select at least one day for this plan.</p>}
            </div>
          </div>
          {form.billingMode === 'POSTPAID' && <p className="text-xs text-amber-700">Postpaid orders accrue against this credit limit. Invoices are generated and marked paid manually; no automatic payment is taken.</p>}
          {form.billingMode === 'PAY_AS_YOU_EAT' && <p className="text-xs text-gray-600">Orders add to the group’s outstanding balance. Set the payment window on each entity; unpaid amounts remain as debt after the due date.</p>}
          <p className="text-xs text-amber-700">Allowance and co-pay are stored as contract terms but do not currently change order charges. The entity is billed the full order total; member co-pay is not collected.</p>
          {editing && <label className="flex items-center gap-2 text-sm text-gray-700"><input type="checkbox" checked={form.isActive} onChange={event => update('isActive', event.target.checked)} /> Plan is active for new contracts</label>}
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setShowForm(false)} className="rounded-lg border px-4 py-2 text-sm">Cancel</button>
            <button type="submit" disabled={saving || form.cutoffHoursBefore === '' || !form.activeDays} className="rounded-lg bg-blue-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50">{saving ? 'Saving…' : editing ? 'Save Plan' : 'Create Plan'}</button>
          </div>
        </form>
      ) : null}

      {loading ? (
        <div className="flex justify-center py-10"><RefreshCw className="animate-spin text-blue-600" /></div>
      ) : plans.length === 0 ? (
        <div className="rounded-xl border bg-white p-8 text-center text-sm text-gray-500">No contract plans yet. Create one to reuse terms when onboarding an institution or group.</div>
      ) : (
        <div className="overflow-x-auto rounded-xl border bg-white">
          <table className="w-full text-sm">
            <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500"><tr>
              <th className="px-4 py-3">Plan</th><th className="px-4 py-3">Type</th><th className="px-4 py-3">Billing</th><th className="px-4 py-3">Terms</th><th className="px-4 py-3">Status</th><th className="px-4 py-3 text-right">Actions</th>
            </tr></thead>
            <tbody className="divide-y">
              {plans.map(plan => (
                <tr key={plan.id}>
                  <td className="px-4 py-3"><strong>{plan.name}</strong>{plan.description && <span className="block text-xs text-gray-500">{plan.description}</span>}</td>
                  <td className="px-4 py-3">{plan.entityType === 'CORPORATE' ? 'Institution' : plan.entityType === 'FAMILY' ? 'Family / group' : 'Other customer'}</td>
                  <td className="px-4 py-3">{plan.billingMode}</td>
                  <td className="px-4 py-3 text-xs text-gray-600">{plan.billingMode === 'POSTPAID' ? `${plan.currency} ${plan.creditLimit.toFixed(2)} credit` : 'Prepaid'} · {plan.mealTimesPerWeek ? `${plan.mealTimesPerWeek}/week` : 'No weekly cap'}</td>
                  <td className="px-4 py-3"><span className={`rounded-full px-2 py-1 text-xs ${plan.isActive ? 'bg-green-100 text-green-700' : 'bg-gray-100 text-gray-500'}`}>{plan.isActive ? 'Active' : 'Inactive'}</span></td>
                  <td className="px-4 py-3 text-right">
                    <div className="flex justify-end gap-3">
                      <button type="button" onClick={() => startEdit(plan)} className="inline-flex items-center gap-1 text-blue-700 hover:text-blue-900"><Edit2 size={14} /> Edit</button>
                      {plan.isActive ? (
                        <button type="button" onClick={() => setPlanActive(plan, false)} className="inline-flex items-center gap-1 text-red-600 hover:text-red-800"><XCircle size={14} /> Deactivate</button>
                      ) : (
                        <button type="button" onClick={() => setPlanActive(plan, true)} className="inline-flex items-center gap-1 text-green-700 hover:text-green-900"><CheckCircle size={14} /> Reactivate</button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
