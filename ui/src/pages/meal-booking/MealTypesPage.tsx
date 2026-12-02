import { showError } from '../../components/shared';
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { ArrowLeft, Plus } from 'lucide-react';
import { api } from '../../lib/api';
import type { MealTypeOption } from '../../lib/mealBookingTypes';

export function MealTypesPage() {
  const [mealTypes, setMealTypes] = useState<MealTypeOption[]>([]);
  const [name, setName] = useState('');
  const [draftNames, setDraftNames] = useState<Record<string, string>>({});
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);

  useEffect(() => { void loadMealTypes(); }, []);

  async function loadMealTypes() {
    try {
      setMealTypes(await api.get<MealTypeOption[]>('/meal-booking/meal-types'));
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not load meal types.');
    } finally {
      setLoading(false);
    }
  }

  async function addMealType(event: React.FormEvent) {
    event.preventDefault();
    setSaving(true);
    try {
      await api.post('/meal-booking/meal-types', {
        displayName: name,
        sortOrder: (Math.max(0, ...mealTypes.map(option => option.sortOrder)) + 10),
      });
      setName('');
      await loadMealTypes();
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not add the meal type.');
    } finally {
      setSaving(false);
    }
  }

  async function updateMealType(option: MealTypeOption, updates: Partial<Pick<MealTypeOption, 'displayName' | 'sortOrder' | 'isActive'>>) {
    try {
      const updated = await api.put<MealTypeOption>(`/meal-booking/meal-types/${option.id}`, {
        displayName: updates.displayName ?? option.displayName,
        sortOrder: updates.sortOrder ?? option.sortOrder,
        isActive: updates.isActive ?? option.isActive,
      });
      setMealTypes(current => current.map(item => item.id === updated.id ? updated : item)
        .sort((left, right) => left.sortOrder - right.sortOrder || left.displayName.localeCompare(right.displayName)));
      setDraftNames(current => {
        const next = { ...current };
        delete next[option.id];
        return next;
      });
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not update the meal type.');
      await loadMealTypes();
    }
  }

  if (loading) return <div className="p-6">Loading...</div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div>
          <h1 className="text-2xl font-bold">Meal Type Catalog</h1>
          <p className="text-sm text-gray-500">Configure the meal types used by schedules and ordering links.</p>
        </div>
      </div>

      <form onSubmit={addMealType} className="flex max-w-xl gap-2 rounded-lg border bg-white p-4">
        <input
          required
          maxLength={80}
          value={name}
          onChange={event => setName(event.target.value)}
          className="min-w-0 flex-1 rounded-lg border px-3 py-2 text-sm"
          placeholder="e.g. Brunch"
          aria-label="New meal type name"
        />
        <button type="submit" disabled={saving || !name.trim()} className="flex items-center gap-2 rounded-lg bg-blue-600 px-4 py-2 text-sm text-white hover:bg-blue-700 disabled:opacity-50">
          <Plus className="h-4 w-4" /> Add
        </button>
      </form>

      <div className="overflow-x-auto rounded-lg border bg-white">
        <table className="w-full text-sm">
          <thead className="bg-gray-50 text-left">
            <tr>
              <th className="p-3">Name</th>
              <th className="p-3">Code</th>
              <th className="p-3">Display order</th>
              <th className="p-3">Active</th>
            </tr>
          </thead>
          <tbody>
            {mealTypes.map(option => (
              <tr key={option.id} className="border-t">
                <td className="p-3">
                  <input
                    value={draftNames[option.id] ?? option.displayName}
                    maxLength={80}
                    onChange={event => setDraftNames(current => ({ ...current, [option.id]: event.target.value }))}
                    onBlur={() => {
                      const displayName = draftNames[option.id]?.trim();
                      if (displayName && displayName !== option.displayName)
                        void updateMealType(option, { displayName });
                      else setDraftNames(current => {
                        const next = { ...current };
                        delete next[option.id];
                        return next;
                      });
                    }}
                    className="w-full max-w-xs rounded border px-2 py-1 font-medium"
                    aria-label={`Meal type name for ${option.displayName}`}
                  />
                </td>
                <td className="p-3 font-mono text-xs text-gray-500">{option.code}</td>
                <td className="p-3">
                  <input
                    type="number"
                    defaultValue={option.sortOrder}
                    onBlur={event => {
                      const sortOrder = Number(event.currentTarget.value);
                      if (Number.isInteger(sortOrder) && sortOrder !== option.sortOrder)
                        void updateMealType(option, { sortOrder });
                    }}
                    className="w-24 rounded border px-2 py-1"
                    aria-label={`Display order for ${option.displayName}`}
                  />
                </td>
                <td className="p-3">
                  <label className="flex items-center gap-2">
                    <input
                      type="checkbox"
                      checked={option.isActive}
                      onChange={event => void updateMealType(option, { isActive: event.target.checked })}
                    />
                    <span>{option.isActive ? 'Active' : 'Inactive'}</span>
                  </label>
                </td>
              </tr>
            ))}
            {mealTypes.length === 0 && <tr><td colSpan={4} className="p-6 text-center text-gray-500">No meal types are configured.</td></tr>}
          </tbody>
        </table>
      </div>
      <p className="text-xs text-gray-500">Inactive types remain on historical orders, but cannot be used for new schedules or orders.</p>
    </div>
  );
}
