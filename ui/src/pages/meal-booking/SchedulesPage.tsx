import { confirmAction, showError, useDialogAccessibility } from '../../components/shared';
import { useState, useEffect, useRef } from 'react';
import { Link } from 'react-router-dom';
import { ArrowLeft, Plus, Calendar, Edit2, Trash2, Send, X } from 'lucide-react';
import { api } from '../../lib/api';
import type { MealPlanSchedule, MealTypeOption, ScheduleMenuItem } from '../../lib/mealBookingTypes';

function formatCurrency(amount: number, currencyCode: string) {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode }).format(amount);
}

export function SchedulesPage() {
  const [schedules, setSchedules] = useState<MealPlanSchedule[]>([]);
  const [mealTypes, setMealTypes] = useState<MealTypeOption[]>([]);
  const [loading, setLoading] = useState(true);
  const [showForm, setShowForm] = useState(false);
  const [editing, setEditing] = useState<MealPlanSchedule | null>(null);

  useEffect(() => { loadSchedules(); }, []);

  async function loadSchedules() {
    try {
      const [data, options] = await Promise.all([
        api.get<MealPlanSchedule[]>('/meal-booking/schedules'),
        api.get<MealTypeOption[]>('/meal-booking/meal-types'),
      ]);
      setSchedules(data);
      setMealTypes(options);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setLoading(false); }
  }

  async function handleDelete(id: string) {
    if (!await confirmAction('Delete this schedule?')) return;
    try {
      await api.delete(`/meal-booking/schedules/${id}`);
      setSchedules(prev => prev.filter(s => s.id !== id));
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  async function handlePublish(id: string) {
    try {
      await api.post(`/meal-booking/schedules/${id}/publish`);
      loadSchedules();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  const statusColors: Record<string, string> = {
    DRAFT: 'bg-gray-100 text-gray-600',
    PUBLISHED: 'bg-green-100 text-green-800',
    ARCHIVED: 'bg-yellow-100 text-yellow-800',
  };

  if (loading) return <div className="p-6">Loading...</div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div className="flex-1">
          <h1 className="text-2xl font-bold">Meal Plan Schedules</h1>
          <p className="text-gray-500 text-sm">Publish menu matrices for specific days, shifts, and meal types</p>
        </div>
        <button onClick={() => { setEditing(null); setShowForm(true); }} className="bg-blue-600 text-white px-4 py-2 rounded-lg flex items-center gap-2 text-sm hover:bg-blue-700">
          <Plus className="w-4 h-4" /> New Schedule
        </button>
      </div>

      {/* Schedules Grid */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
        {schedules.map(s => (
          <div key={s.id} className="bg-white rounded-lg border p-4 hover:border-blue-300 transition">
            <div className="flex items-start justify-between mb-3">
              <div>
                <h3 className="font-semibold">{s.name}</h3>
                <div className="text-sm text-gray-500">{mealTypes.find(option => option.code === s.mealType)?.displayName || s.mealType} {s.shiftPattern ? `• ${s.shiftPattern}` : ''}</div>
              </div>
              <span className={`px-2 py-0.5 rounded-sm text-xs ${statusColors[s.status] || 'bg-gray-100'}`}>{s.status}</span>
            </div>
            <div className="text-sm space-y-1 mb-3">
              <div className="text-gray-500"><Calendar className="w-3.5 h-3.5 inline mr-1" />{s.validFrom} → {s.validTo}</div>
              <div className="text-gray-500">Days: <span className="font-medium text-gray-700">{s.activeDays}</span></div>
              <div className="text-gray-500">Items: <span className="font-medium text-gray-700">{s.menuItems?.length || 0}</span></div>
            </div>
            {/* Menu Items Preview */}
            {s.menuItems && s.menuItems.length > 0 && (
              <div className="border-t pt-2 mb-3">
                <div className="text-xs text-gray-500 mb-1">Menu Items:</div>
                <div className="flex flex-wrap gap-1">
                  {s.menuItems.slice(0, 5).map((item, i) => (
                    <span key={i} className="px-2 py-0.5 bg-gray-100 rounded-sm text-xs">{item.name} — {formatCurrency(item.price, s.currencyCode)}</span>
                  ))}
                  {s.menuItems.length > 5 && <span className="text-xs text-gray-400">+{s.menuItems.length - 5} more</span>}
                </div>
              </div>
            )}
            <div className="flex gap-2">
              {s.status === 'DRAFT' && (
                <button onClick={() => handlePublish(s.id)} className="flex-1 text-xs bg-green-600 text-white py-1.5 rounded-sm hover:bg-green-700 flex items-center justify-center gap-1">
                  <Send className="w-3 h-3" /> Publish
                </button>
              )}
              <button onClick={() => { setEditing(s); setShowForm(true); }} className="flex-1 text-xs border py-1.5 rounded-sm hover:bg-gray-50 flex items-center justify-center gap-1">
                <Edit2 className="w-3 h-3" /> Edit
              </button>
              <button onClick={() => handleDelete(s.id)} className="text-xs border py-1.5 px-3 rounded-sm hover:bg-red-50 text-red-600">
                <Trash2 className="w-3 h-3" />
              </button>
            </div>
          </div>
        ))}
        {schedules.length === 0 && (
          <div className="col-span-full bg-white rounded-lg border p-8 text-center">
            <Calendar className="w-10 h-10 text-gray-300 mx-auto mb-3" />
            <p className="text-gray-500">No schedules yet. Create a meal plan schedule to get started.</p>
          </div>
        )}
      </div>

      {showForm && <ScheduleFormModal schedule={editing} mealTypes={mealTypes.filter(option => option.isActive)} onClose={() => setShowForm(false)} onSaved={() => { loadSchedules(); setShowForm(false); }} />}
    </div>
  );
}

function ScheduleFormModal({ schedule, mealTypes, onClose, onSaved }: { schedule: MealPlanSchedule | null; mealTypes: MealTypeOption[]; onClose: () => void; onSaved: () => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const [form, setForm] = useState({
    name: schedule?.name || '',
    validFrom: schedule?.validFrom || '',
    validTo: schedule?.validTo || '',
    activeDays: schedule?.activeDays || 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    mealType: schedule?.mealType || mealTypes[0]?.code || '',
    shiftPattern: schedule?.shiftPattern || '',
  });
  const [menuItems, setMenuItems] = useState<ScheduleMenuItem[]>(schedule?.menuItems || []);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  const days = ['MONDAY', 'TUESDAY', 'WEDNESDAY', 'THURSDAY', 'FRIDAY', 'SATURDAY', 'SUNDAY'];
  const activeDaysList = form.activeDays.split(',');

  function toggleDay(day: string) {
    const list = activeDaysList.includes(day) ? activeDaysList.filter(d => d !== day) : [...activeDaysList, day];
    setForm(p => ({ ...p, activeDays: list.join(',') }));
  }

  function addMenuItem() {
    setMenuItems(prev => [...prev, { menuItemId: null, name: '', price: 0, description: '', imageUrl: null }]);
  }

  function updateMenuItem(index: number, field: keyof ScheduleMenuItem, value: ScheduleMenuItem[keyof ScheduleMenuItem]) {
    setMenuItems(prev => prev.map((item, i) => i === index ? { ...item, [field]: value } : item));
  }

  async function uploadMenuImage(index: number, file: File) {
    setError('');
    try {
      const formData = new FormData();
      formData.append('file', file);
      const result = await api.postFormData<{ url: string }>('/files', formData);
      updateMenuItem(index, 'imageUrl', result.url);
    } catch (uploadError) {
      setError(uploadError instanceof Error ? uploadError.message : 'Menu item photo upload failed.');
    }
  }

  function removeMenuItem(index: number) {
    setMenuItems(prev => prev.filter((_, i) => i !== index));
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError('');
    try {
      const body = { ...form, shiftPattern: form.shiftPattern || null, menuItems };
      if (schedule) {
        await api.put(`/meal-booking/schedules/${schedule.id}`, body);
      } else {
        await api.post('/meal-booking/schedules', body);
      }
      onSaved();
    } catch (err: any) { setError(err.message || 'Failed to save'); }
    finally { setSaving(false); }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="schedule-dialog-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-2xl sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="schedule-dialog-title" className="text-xl font-bold mb-4">{schedule ? 'Edit' : 'Create'} Schedule</h2>
        {error && <div role="alert" className="bg-red-50 text-red-700 p-3 rounded-lg mb-4 text-sm">{error}</div>}
        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="grid grid-cols-2 gap-4">
            <div>
              <label className="block text-sm font-medium mb-1">Schedule Name *</label>
              <input required value={form.name} onChange={e => setForm(p => ({ ...p, name: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. Week 34 Lunch Menu" />
            </div>
            <div>
              <label className="block text-sm font-medium mb-1">Meal Type *</label>
              <select required value={form.mealType} onChange={e => setForm(p => ({ ...p, mealType: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm">
                <option value="">Select a meal type</option>
                {mealTypes.map(option => <option key={option.id} value={option.code}>{option.displayName}</option>)}
              </select>
            </div>
          </div>

          <div className="grid grid-cols-3 gap-4">
            <div>
              <label className="block text-sm font-medium mb-1">Valid From *</label>
              <input type="date" required value={form.validFrom} onChange={e => setForm(p => ({ ...p, validFrom: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" />
            </div>
            <div>
              <label className="block text-sm font-medium mb-1">Valid To *</label>
              <input type="date" required value={form.validTo} onChange={e => setForm(p => ({ ...p, validTo: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" />
            </div>
            <div>
              <label className="block text-sm font-medium mb-1">Shift Pattern</label>
              <input value={form.shiftPattern} onChange={e => setForm(p => ({ ...p, shiftPattern: e.target.value }))}
                className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. DAY_SHIFT" />
            </div>
          </div>

          <div>
            <label className="block text-sm font-medium mb-2">Active Days</label>
            <div className="flex flex-wrap gap-2">
              {days.map(day => (
                <button key={day} type="button" onClick={() => toggleDay(day)}
                  className={`px-3 py-1 rounded-full text-xs font-medium ${
                    activeDaysList.includes(day) ? 'bg-blue-600 text-white' : 'bg-gray-200 text-gray-600 hover:bg-gray-300'
                  }`}>{day.slice(0, 3)}</button>
              ))}
            </div>
          </div>

          {/* Menu Items */}
          <div>
            <div className="flex items-center justify-between mb-2">
              <label className="text-sm font-medium">Menu Items</label>
              <button type="button" onClick={addMenuItem} className="text-sm text-blue-600 hover:underline flex items-center gap-1">
                <Plus className="w-3.5 h-3.5" /> Add Item
              </button>
            </div>
            <div className="space-y-2">
              {menuItems.map((item, i) => (
                <div key={i} className="grid gap-2 rounded-md border border-gray-200 p-3 sm:grid-cols-[1fr_auto]">
                  <div className="grid gap-2 sm:grid-cols-3">
                    <input value={item.name} onChange={e => updateMenuItem(i, 'name', e.target.value)} placeholder="Item name"
                      className="border rounded-lg px-3 py-2 text-sm" />
                    <input type="number" step="0.01" value={item.price} onChange={e => updateMenuItem(i, 'price', +e.target.value)} placeholder="Price"
                      className="border rounded-lg px-3 py-2 text-sm" />
                    <input value={item.description || ''} onChange={e => updateMenuItem(i, 'description', e.target.value)} placeholder="Description"
                      className="border rounded-lg px-3 py-2 text-sm" />
                    <label className="text-xs text-gray-600 sm:col-span-3">Meal photo
                      <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={e => {
                        const file = e.target.files?.[0];
                        if (file) void uploadMenuImage(i, file);
                        e.target.value = '';
                      }} className="mt-1 block w-full text-sm" />
                    </label>
                  </div>
                  <div className="flex items-start gap-2">
                    {item.imageUrl && <img src={item.imageUrl} alt={item.name || 'Meal item'} className="h-16 w-20 rounded object-cover" />}
                    <button type="button" onClick={() => removeMenuItem(i)} className="text-red-400 hover:text-red-600 p-1" aria-label="Remove menu item">
                      <X className="w-4 h-4" />
                    </button>
                  </div>
                </div>
              ))}
              {menuItems.length === 0 && <p className="text-sm text-gray-400 text-center py-4">No menu items added yet</p>}
            </div>
          </div>

          <div className="flex justify-end gap-3 pt-2">
            <button type="button" onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
            <button type="submit" disabled={saving} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
              {saving ? 'Saving...' : schedule ? 'Update Schedule' : 'Create Schedule'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}
