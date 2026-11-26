import { confirmAction, showError, useDialogAccessibility } from '../../components/shared';
import { useState, useEffect, useRef } from 'react';
import { useParams, Link } from 'react-router-dom';
import { ArrowLeft, Plus, Upload, Search, Edit2, Trash2, Save } from 'lucide-react';
import { api } from '../../lib/api';
import type { EntityMember } from '../../lib/mealBookingTypes';

export function EntityMembersPage() {
  const { entityId } = useParams<{ entityId: string }>();
  const [members, setMembers] = useState<EntityMember[]>([]);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [showAddForm, setShowAddForm] = useState(false);
  const [showBulkImport, setShowBulkImport] = useState(false);
  const [editingPrefs, setEditingPrefs] = useState<string | null>(null);

  useEffect(() => { if (entityId) loadMembers(); }, [entityId]);

  async function loadMembers() {
    try {
      const data = await api.get<EntityMember[]>(`/meal-booking/entities/${entityId}/members`);
      setMembers(data);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setLoading(false); }
  }

  async function handleDelete(id: string) {
    if (!await confirmAction('Remove this member?')) return;
    try {
      await api.delete(`/meal-booking/entities/${entityId}/members/${id}`);
      setMembers(prev => prev.filter(m => m.id !== id));
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  const filtered = members.filter(m => {
    const q = search.toLowerCase();
    return !q || m.firstName.toLowerCase().includes(q) || m.lastName.toLowerCase().includes(q) ||
      (m.email?.toLowerCase().includes(q)) || (m.department?.toLowerCase().includes(q)) ||
      (m.externalId?.toLowerCase().includes(q));
  });

  if (loading) return <div className="p-6">Loading...</div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="w-5 h-5" /></Link>
        <div className="flex-1">
          <h1 className="text-2xl font-bold">Members</h1>
          <p className="text-gray-500 text-sm">Manage staff or family members for this contract entity</p>
        </div>
        <button onClick={() => setShowBulkImport(true)} className="border border-gray-300 px-4 py-2 rounded-lg flex items-center gap-2 text-sm hover:bg-gray-50">
          <Upload className="w-4 h-4" /> Bulk Import
        </button>
        <button onClick={() => setShowAddForm(true)} className="bg-blue-600 text-white px-4 py-2 rounded-lg flex items-center gap-2 text-sm hover:bg-blue-700">
          <Plus className="w-4 h-4" /> Add Member
        </button>
      </div>

      {/* Search */}
      <div className="relative">
        <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
        <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search members..."
          className="w-full pl-10 pr-4 py-2 border rounded-lg text-sm" />
      </div>

      {/* Members Table */}
      <div className="bg-white rounded-lg border overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="bg-gray-50 text-left">
            <tr>
              <th className="p-3">Name</th>
              <th className="p-3">Email</th>
              <th className="p-3">Dept / Relationship</th>
              <th className="p-3">Shift</th>
              <th className="p-3">Status</th>
              <th className="p-3">Preferences</th>
              <th className="p-3 text-right">Actions</th>
            </tr>
          </thead>
          <tbody>
            {filtered.map(m => (
              <tr key={m.id} className="border-t hover:bg-gray-50">
                <td className="p-3">
                  <div className="font-medium">{m.firstName} {m.lastName}</div>
                  {m.externalId && <div className="text-xs text-gray-400">ID: {m.externalId}</div>}
                </td>
                <td className="p-3">{m.email || <span className="text-gray-400">—</span>}</td>
                <td className="p-3">{m.department || m.relationship || <span className="text-gray-400">—</span>}</td>
                <td className="p-3">{m.shiftPattern || <span className="text-gray-400">—</span>}</td>
                <td className="p-3">
                  <span className={`px-2 py-0.5 rounded-sm text-xs ${m.isActive ? 'bg-green-100 text-green-800' : 'bg-gray-100 text-gray-600'}`}>
                    {m.isActive ? 'Active' : 'Inactive'}
                  </span>
                </td>
                <td className="p-3">
                  {m.preferences ? (
                    <div className="flex flex-wrap gap-1">
                      {m.preferences.isVegetarian && <Tag>Veg</Tag>}
                      {m.preferences.isVegan && <Tag>Vegan</Tag>}
                      {m.preferences.isHalal && <Tag>Halal</Tag>}
                      {m.preferences.noOnions && <Tag>No Onion</Tag>}
                      {m.preferences.noGluten && <Tag>GF</Tag>}
                      {m.preferences.noDairy && <Tag>DF</Tag>}
                      {m.preferences.noNuts && <Tag>NF</Tag>}
                      {m.preferences.extraPortion && <Tag>Extra</Tag>}
                    </div>
                  ) : (
                    <button onClick={() => setEditingPrefs(m.id)} className="text-blue-600 text-xs hover:underline">Set preferences</button>
                  )}
                </td>
                <td className="p-3 text-right">
                  <div className="flex justify-end gap-1">
                    <button onClick={() => setEditingPrefs(m.id)} className="p-1.5 text-gray-400 hover:text-blue-600" title="Edit preferences"><Edit2 className="w-4 h-4" /></button>
                    <button onClick={() => handleDelete(m.id)} className="p-1.5 text-gray-400 hover:text-red-600" title="Remove"><Trash2 className="w-4 h-4" /></button>
                  </div>
                </td>
              </tr>
            ))}
            {filtered.length === 0 && (
              <tr><td colSpan={7} className="p-6 text-center text-gray-500">No members found</td></tr>
            )}
          </tbody>
        </table>
      </div>

      {/* Add Member Modal */}
      {showAddForm && <AddMemberModal entityId={entityId!} onClose={() => setShowAddForm(false)} onCreated={m => { setMembers(prev => [...prev, m]); setShowAddForm(false); }} />}

      {/* Bulk Import Modal */}
      {showBulkImport && <BulkImportModal entityId={entityId!} onClose={() => setShowBulkImport(false)} onImported={() => { loadMembers(); setShowBulkImport(false); }} />}

      {/* Preferences Modal */}
      {editingPrefs && <PreferencesModal memberId={editingPrefs} member={members.find(m => m.id === editingPrefs)} onClose={() => setEditingPrefs(null)} onSaved={loadMembers} />}
    </div>
  );
}

function Tag({ children }: { children: React.ReactNode }) {
  return <span className="px-1.5 py-0.5 bg-blue-50 text-blue-700 rounded-sm text-xs">{children}</span>;
}

function AddMemberModal({ entityId, onClose, onCreated }: { entityId: string; onClose: () => void; onCreated: (m: EntityMember) => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const [form, setForm] = useState({ firstName: '', lastName: '', email: '', phone: '', externalId: '', department: '', shiftPattern: '', relationship: '', ageCategory: '' });
  const [saving, setSaving] = useState(false);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    try {
      const body: any = { ...form };
      Object.keys(body).forEach(k => { if (!body[k]) delete body[k]; });
      const m = await api.post<EntityMember>(`/meal-booking/entities/${entityId}/members`, body);
      onCreated(m);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setSaving(false); }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="add-member-dialog-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-lg sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="add-member-dialog-title" className="text-lg font-bold mb-4">Add Member</h2>
        <form onSubmit={handleSubmit} className="space-y-3">
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">First Name *</label>
              <input required value={form.firstName} onChange={e => setForm(p => ({ ...p, firstName: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
            <div><label className="block text-sm font-medium mb-1">Last Name *</label>
              <input required value={form.lastName} onChange={e => setForm(p => ({ ...p, lastName: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">Email</label>
              <input type="email" value={form.email} onChange={e => setForm(p => ({ ...p, email: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
            <div><label className="block text-sm font-medium mb-1">Phone</label>
              <input value={form.phone} onChange={e => setForm(p => ({ ...p, phone: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">External ID</label>
              <input value={form.externalId} onChange={e => setForm(p => ({ ...p, externalId: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Staff ID" /></div>
            <div><label className="block text-sm font-medium mb-1">Department</label>
              <input value={form.department} onChange={e => setForm(p => ({ ...p, department: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" /></div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-sm font-medium mb-1">Shift Pattern</label>
              <input value={form.shiftPattern} onChange={e => setForm(p => ({ ...p, shiftPattern: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. DAY_SHIFT" /></div>
            <div><label className="block text-sm font-medium mb-1">Relationship</label>
              <input value={form.relationship} onChange={e => setForm(p => ({ ...p, relationship: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. SPOUSE, CHILD" /></div>
          </div>
          <div className="flex justify-end gap-3 pt-2">
            <button type="button" onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
            <button type="submit" disabled={saving} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
              {saving ? 'Adding...' : 'Add Member'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}

function BulkImportModal({ entityId, onClose, onImported }: { entityId: string; onClose: () => void; onImported: () => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const [csv, setCsv] = useState('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  async function handleImport() {
    setSaving(true);
    setError('');
    try {
      const lines = csv.trim().split('\n');
      const headers = lines[0]?.split(',').map(h => h.trim().toLowerCase()) ?? [];
      const members = lines.slice(1).filter(l => l.trim()).map(line => {
        const vals = line.split(',').map(v => v.trim());
        const obj: any = {};
        headers.forEach((h, i) => { obj[h] = vals[i] || ''; });
        return {
          firstName: obj['firstname'] || obj['first_name'] || '',
          lastName: obj['lastname'] || obj['last_name'] || '',
          email: obj.email || null,
          phone: obj.phone || null,
          externalId: obj.externalid || obj.external_id || obj.staffid || null,
          department: obj.department || null,
          shiftPattern: obj.shiftpattern || obj.shift_pattern || null,
        };
      });
      await api.post(`/meal-booking/entities/${entityId}/members/bulk-import`, members);
      onImported();
    } catch (err: any) {
      setError(err.message || 'Import failed');
    } finally { setSaving(false); }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="bulk-import-dialog-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-lg sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="bulk-import-dialog-title" className="text-lg font-bold mb-2">Bulk Import Members</h2>
        <p className="text-sm text-gray-500 mb-4">Paste CSV data with headers: firstName, lastName, email, phone, externalId, department, shiftPattern</p>
        {error && <div role="alert" className="bg-red-50 text-red-700 p-3 rounded-lg mb-4 text-sm">{error}</div>}
        <textarea value={csv} onChange={e => setCsv(e.target.value)} rows={10}
          className="w-full border rounded-lg px-3 py-2 text-sm font-mono"
          placeholder={"firstName,lastName,email,department\nJohn,Doe,john@example.com,Engineering\nJane,Smith,jane@example.com,Marketing"} />
        <div className="flex justify-end gap-3 mt-4">
          <button onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
          <button onClick={handleImport} disabled={saving || !csv.trim()} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
            {saving ? 'Importing...' : 'Import'}
          </button>
        </div>
      </div>
    </div>
  );
}

function PreferencesModal({ memberId, member, onClose, onSaved }: { memberId: string; member?: EntityMember; onClose: () => void; onSaved: () => void }) {
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(dialogRef, onClose);
  const prefs = member?.preferences;
  const [form, setForm] = useState({
    isVegetarian: prefs?.isVegetarian ?? false,
    isVegan: prefs?.isVegan ?? false,
    isHalal: prefs?.isHalal ?? false,
    saltLevel: prefs?.saltLevel || 'NORMAL',
    pepperLevel: prefs?.pepperLevel || 'NORMAL',
    noOnions: prefs?.noOnions ?? false,
    noGarlic: prefs?.noGarlic ?? false,
    noDairy: prefs?.noDairy ?? false,
    noGluten: prefs?.noGluten ?? false,
    noNuts: prefs?.noNuts ?? false,
    extraPortion: prefs?.extraPortion ?? false,
    allergies: prefs?.allergies || '',
    notes: prefs?.notes || '',
  });
  const [saving, setSaving] = useState(false);

  async function handleSave() {
    setSaving(true);
    try {
      await api.put(`/meal-booking/entities/${member?.contractEntityId}/members/${memberId}/preferences`, {
        ...form,
        allergies: form.allergies || null,
        notes: form.notes || null,
      });
      onSaved();
      onClose();
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
    finally { setSaving(false); }
  }

  const toggleFields: { key: keyof typeof form; label: string }[] = [
    { key: 'isVegetarian', label: 'Vegetarian' },
    { key: 'isVegan', label: 'Vegan' },
    { key: 'isHalal', label: 'Halal' },
    { key: 'noOnions', label: 'No Onions' },
    { key: 'noGarlic', label: 'No Garlic' },
    { key: 'noDairy', label: 'No Dairy' },
    { key: 'noGluten', label: 'Gluten-Free' },
    { key: 'noNuts', label: 'No Nuts' },
    { key: 'extraPortion', label: 'Extra Portion' },
  ];

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={onClose}>
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="preferences-dialog-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 sm:max-w-lg sm:rounded-2xl sm:p-6" onClick={e => e.stopPropagation()}>
        <h2 id="preferences-dialog-title" className="text-lg font-bold mb-4">Dietary Preferences{member ? ` — ${member.firstName} ${member.lastName}` : ''}</h2>
        <div className="space-y-4">
          <div className="grid grid-cols-3 gap-2">
            {toggleFields.map(f => (
              <label key={f.key} className="flex items-center gap-2 text-sm cursor-pointer">
                <input type="checkbox" checked={form[f.key] as boolean} onChange={e => setForm(p => ({ ...p, [f.key]: e.target.checked }))} className="rounded-sm" />
                {f.label}
              </label>
            ))}
          </div>
          <div className="grid grid-cols-2 gap-4">
            <div>
              <label className="block text-sm font-medium mb-1">Salt Level</label>
              <select value={form.saltLevel} onChange={e => setForm(p => ({ ...p, saltLevel: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm">
                <option value="NONE">None</option><option value="LOW">Low</option><option value="NORMAL">Normal</option><option value="HIGH">High</option>
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium mb-1">Pepper Level</label>
              <select value={form.pepperLevel} onChange={e => setForm(p => ({ ...p, pepperLevel: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm">
                <option value="NONE">None</option><option value="LOW">Low</option><option value="MEDIUM">Medium</option><option value="HIGH">High</option>
              </select>
            </div>
          </div>
          <div>
            <label className="block text-sm font-medium mb-1">Allergies</label>
            <textarea value={form.allergies} onChange={e => setForm(p => ({ ...p, allergies: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" rows={2} placeholder="List any allergies..." />
          </div>
          <div>
            <label className="block text-sm font-medium mb-1">Notes</label>
            <textarea value={form.notes} onChange={e => setForm(p => ({ ...p, notes: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" rows={2} placeholder="Additional notes..." />
          </div>
        </div>
        <div className="flex justify-end gap-3 mt-4">
          <button onClick={onClose} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Cancel</button>
          <button onClick={handleSave} disabled={saving} className="px-4 py-2 bg-blue-600 text-white rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50 flex items-center gap-2">
            <Save className="w-4 h-4" /> {saving ? 'Saving...' : 'Save Preferences'}
          </button>
        </div>
      </div>
    </div>
  );
}
