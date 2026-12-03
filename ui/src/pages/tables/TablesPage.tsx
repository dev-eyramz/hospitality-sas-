import { confirmAction } from '../../components/shared';
import { useMemo, useState } from 'react';
import { Plus, Armchair, Edit2, Trash2, RefreshCw, Layers, Users, Link2, Unlink } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import {
  diningTablesApi,
  diningSectionsApi,
  staffApi,
  type DiningTableDto,
  type DiningSectionDto,
  type ServerSectionAssignmentDto,
  type StaffMemberDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';

const statusColors: Record<string, string> = {
  Available: 'bg-green-100 border-green-300 text-green-800',
  Occupied: 'bg-red-100 border-red-300 text-red-800',
  Reserved: 'bg-amber-100 border-amber-300 text-amber-800',
};

function todayIsoDate() {
  return new Date().toISOString().slice(0, 10);
}

export function TablesPage() {
  const [venueId, setVenueId] = useState('');
  const [assignmentDate, setAssignmentDate] = useState(todayIsoDate());
  const [sectionFilter, setSectionFilter] = useState<string>('all');

  const { data: tables, loading, error, refresh } = useApi(
    () => diningTablesApi.list(venueId),
    [venueId],
    !!venueId
  );
  const { data: sections, loading: sectionsLoading, refresh: refreshSections } = useApi(
    () => diningSectionsApi.list(venueId),
    [venueId],
    !!venueId
  );
  const { data: assignments, refresh: refreshAssignments } = useApi(
    () => diningSectionsApi.listAssignments(venueId, assignmentDate),
    [venueId, assignmentDate],
    !!venueId
  );
  const { data: staff } = useApi(() => staffApi.list(), [], !!venueId);

  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ label: '', seatCapacity: '4', sectionId: '' });
  const [newPhoto, setNewPhoto] = useState<File | null>(null);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [editTable, setEditTable] = useState<DiningTableDto | null>(null);
  const [editForm, setEditForm] = useState({ label: '', seatCapacity: '', sectionId: '' });
  const [editPhoto, setEditPhoto] = useState<File | null>(null);
  const [saving, setSaving] = useState(false);

  const [sectionForm, setSectionForm] = useState({ name: '' });
  const [editingSection, setEditingSection] = useState<DiningSectionDto | null>(null);
  const [assignmentForm, setAssignmentForm] = useState({ sectionId: '', staffMemberId: '' });

  const [combineSelection, setCombineSelection] = useState<string[]>([]);
  const [combining, setCombining] = useState(false);
  const [activeCombinations, setActiveCombinations] = useState<{ id: string; tableIds: string[]; capacity: number }[]>([]);

  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={(id) => { setVenueId(id); setCombineSelection([]); setActiveCombinations([]); }} />
    </div>
  );

  const sectionById = useMemo(() => {
    const map = new Map<string, DiningSectionDto>();
    for (const s of sections ?? []) map.set(s.id, s);
    return map;
  }, [sections]);

  const assignmentBySection = useMemo(() => {
    const map = new Map<string, ServerSectionAssignmentDto>();
    for (const a of assignments ?? []) map.set(a.diningSectionId, a);
    return map;
  }, [assignments]);

  const allTables = tables ?? [];
  const filteredTables = sectionFilter === 'all'
    ? allTables
    : sectionFilter === 'none'
      ? allTables.filter(t => !t.sectionId)
      : allTables.filter(t => t.sectionId === sectionFilter);

  const available = allTables.filter(t => t.status === 'Available').length;
  const occupied = allTables.filter(t => t.status === 'Occupied').length;
  const reserved = allTables.filter(t => t.status === 'Reserved').length;

  const flashSuccess = (msg: string) => {
    setSuccessMsg(msg);
    setTimeout(() => setSuccessMsg(null), 3000);
  };

  const handleCreate = async () => {
    if (!form.label.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      const created = await diningTablesApi.create({
        venueId,
        label: form.label.trim(),
        seatCapacity: parseInt(form.seatCapacity, 10) || 4,
        sectionId: form.sectionId || null,
      });
      if (newPhoto) {
        try {
          await diningTablesApi.uploadPhoto(created.id, newPhoto);
        } catch (photoError) {
          setShowModal(false);
          setNewPhoto(null);
          setFormError(`Table created, but its photo could not be uploaded: ${photoError instanceof Error ? photoError.message : 'Photo upload failed.'}`);
          refresh();
          return;
        }
      }
      setShowModal(false);
      setNewPhoto(null);
      setForm({ label: '', seatCapacity: '4', sectionId: '' });
      flashSuccess('Table created');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create table');
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editTable || !editForm.label.trim()) return;
    setSaving(true);
    setFormError(null);
    try {
      await diningTablesApi.update(editTable.id, {
        label: editForm.label.trim(),
        seatCapacity: parseInt(editForm.seatCapacity, 10) || 4,
        sectionId: editForm.sectionId || null,
      });
      if (editPhoto) await diningTablesApi.uploadPhoto(editTable.id, editPhoto);
      setEditTable(null);
      setEditPhoto(null);
      flashSuccess('Table updated');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update table');
    } finally {
      setSaving(false);
    }
  };

  const handleDelete = async (table: DiningTableDto) => {
    if (!await confirmAction(`Delete table "${table.label}"? This cannot be undone.`)) return;
    setFormError(null);
    try {
      await diningTablesApi.delete(table.id);
      setCombineSelection(s => s.filter(id => id !== table.id));
      flashSuccess('Table deleted');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete table');
    }
  };

  const handleStatusChange = async (table: DiningTableDto, newStatus: string) => {
    setFormError(null);
    try {
      await diningTablesApi.updateStatus(table.id, newStatus);
      flashSuccess(`Table marked as ${newStatus}`);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update status');
    }
  };

  const saveSection = async () => {
    if (!venueId || !sectionForm.name.trim()) return;
    setFormError(null);
    try {
      if (editingSection) {
        await diningSectionsApi.update(editingSection.id, sectionForm.name.trim());
        flashSuccess('Section updated');
      } else {
        await diningSectionsApi.create(venueId, sectionForm.name.trim());
        flashSuccess('Section created');
      }
      setSectionForm({ name: '' });
      setEditingSection(null);
      refreshSections();
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save section');
    }
  };

  const deleteSection = async (section: DiningSectionDto) => {
    if (!await confirmAction(`Delete section "${section.name}"? Tables in this section will become unassigned.`)) return;
    setFormError(null);
    try {
      await diningSectionsApi.delete(section.id);
      if (editingSection?.id === section.id) { setEditingSection(null); setSectionForm({ name: '' }); }
      flashSuccess('Section deleted');
      refreshSections();
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete section');
    }
  };

  const assignServer = async () => {
    if (!assignmentForm.sectionId || !assignmentForm.staffMemberId || !assignmentDate) return;
    setFormError(null);
    try {
      await diningSectionsApi.assignServer(assignmentForm.sectionId, assignmentForm.staffMemberId, assignmentDate);
      flashSuccess('Server assigned to section');
      setAssignmentForm({ sectionId: '', staffMemberId: '' });
      refreshAssignments();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to assign server');
    }
  };

  const toggleCombine = (id: string) => {
    setCombineSelection(curr => curr.includes(id) ? curr.filter(x => x !== id) : [...curr, id]);
  };

  const combineTables = async () => {
    if (combineSelection.length < 2 || !venueId) return;
    setCombining(true);
    setFormError(null);
    try {
      const result = await diningTablesApi.combine(venueId, combineSelection);
      setActiveCombinations(prev => [{ id: result.id, tableIds: [...combineSelection], capacity: result.combinedCapacity }, ...prev]);
      flashSuccess(`Tables combined (${result.combinedCapacity} seats total)`);
      setCombineSelection([]);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to combine tables');
    } finally {
      setCombining(false);
    }
  };

  const releaseCombination = async (combinationId: string) => {
    setFormError(null);
    try {
      await diningTablesApi.releaseCombination(combinationId);
      setActiveCombinations(prev => prev.filter(c => c.id !== combinationId));
      flashSuccess('Combination released (table statuses unchanged)');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to release combination');
    }
  };

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading tables..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const staffMembers = (staff ?? []) as StaffMemberDto[];

  return (
    <div className="space-y-6">
      {venueSelector}

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-1 gap-3 min-[420px]:grid-cols-3 sm:gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Available</p><p className="text-2xl font-bold text-green-600 mt-1">{available}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Occupied</p><p className="text-2xl font-bold text-red-600 mt-1">{occupied}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Reserved</p><p className="text-2xl font-bold text-amber-600 mt-1">{reserved}</p></div>
      </div>

      {/* Floor plan */}
      <div className="card p-5 space-y-4">
        <div className="flex flex-wrap justify-between items-center gap-3">
          <h3 className="text-lg font-semibold flex items-center gap-2"><Armchair size={18} /> Floor Plan</h3>
          <div className="flex flex-wrap items-center gap-2">
            <select className="input-field w-auto text-sm" value={sectionFilter} onChange={e => setSectionFilter(e.target.value)}>
              <option value="all">All sections</option>
              <option value="none">Unassigned</option>
              {(sections ?? []).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
            <button onClick={() => combineTables()} disabled={combining || combineSelection.length < 2} className="btn-secondary text-sm flex items-center gap-1 disabled:opacity-50">
              <Link2 size={14} /> {combining ? 'Combining...' : `Combine (${combineSelection.length})`}
            </button>
            <button onClick={() => { setForm({ label: '', seatCapacity: '4', sectionId: sectionFilter !== 'all' && sectionFilter !== 'none' ? sectionFilter : '' }); setFormError(null); setShowModal(true); }} className="btn-primary"><Plus size={18} className="mr-2" /> Add Table</button>
          </div>
        </div>
        <p className="text-xs text-gray-500">Select 2+ tables to combine them for one party. Releasing a combination does not change table status.</p>

        {filteredTables.length === 0 ? (
          <EmptyState title="No dining tables" description="Add tables or change the section filter" />
        ) : (
          <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 gap-4">
            {filteredTables.map(table => (
              <div key={table.id} className={`card p-4 text-center border-2 ${statusColors[table.status] ?? 'border-gray-200'} hover:shadow-md transition-all`}>
                <label className="flex items-center justify-center gap-2 text-xs text-gray-500 mb-1 cursor-pointer">
                  <input type="checkbox" checked={combineSelection.includes(table.id)} onChange={() => toggleCombine(table.id)} /> combine
                </label>
                {table.photoUrl
                  ? <img src={table.photoUrl} alt={`${table.label} dining table`} className="mb-2 h-28 w-full rounded-md object-cover" />
                  : <Armchair size={28} className="mx-auto mb-1 opacity-60" />}
                <p className="font-semibold text-gray-900">{table.label}</p>
                <p className="text-sm text-gray-600">{table.seatCapacity} seats</p>
                <p className="text-xs text-gray-500 mt-0.5">{table.sectionId ? (sectionById.get(table.sectionId)?.name ?? 'Section') : 'No section'}</p>
                <span className={`inline-block mt-2 text-xs font-medium px-2 py-0.5 rounded-full ${statusColors[table.status] ?? 'bg-gray-100 text-gray-700'}`}>{table.status}</span>
                <div className="flex gap-1 mt-3 pt-2 border-t border-gray-100 justify-center">
                  <button onClick={() => { setEditTable(table); setEditPhoto(null); setEditForm({ label: table.label, seatCapacity: String(table.seatCapacity), sectionId: table.sectionId ?? '' }); setFormError(null); }} className="btn-ghost text-xs py-1 flex items-center gap-0.5"><Edit2 size={10} /> Edit</button>
                  <button onClick={() => handleDelete(table)} className="btn-ghost text-xs py-1 text-red-600 flex items-center gap-0.5"><Trash2 size={10} /></button>
                </div>
                <div className="flex gap-1 mt-1 justify-center flex-wrap">
                  {table.status !== 'Available' && <button onClick={() => handleStatusChange(table, 'Available')} className="btn-ghost text-[10px] py-0.5 text-green-600 flex items-center gap-0.5"><RefreshCw size={8} /> Free</button>}
                  {table.status !== 'Occupied' && <button onClick={() => handleStatusChange(table, 'Occupied')} className="btn-ghost text-[10px] py-0.5 text-red-600">Seat</button>}
                  {table.status !== 'Reserved' && <button onClick={() => handleStatusChange(table, 'Reserved')} className="btn-ghost text-[10px] py-0.5 text-amber-600">Reserve</button>}
                </div>
              </div>
            ))}
          </div>
        )}

        {activeCombinations.length > 0 && (
          <div className="border-t pt-4">
            <h4 className="font-medium text-sm text-gray-800 mb-2">Active combinations created in this session</h4>
            <div className="space-y-2">
              {activeCombinations.map(c => (
                <div key={c.id} className="flex items-center justify-between bg-gray-50 rounded-lg p-3 text-sm">
                  <span>{c.tableIds.map(id => allTables.find(t => t.id === id)?.label ?? id.slice(0, 8)).join(' + ')} · {c.capacity} seats</span>
                  <button onClick={() => releaseCombination(c.id)} className="btn-secondary text-xs flex items-center gap-1"><Unlink size={12} /> Release</button>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>

      {/* Sections & server assignments */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <div className="card p-5 space-y-4">
          <h3 className="text-lg font-semibold flex items-center gap-2"><Layers size={18} /> Sections / Zones</h3>
          {sectionsLoading ? <LoadingSpinner message="Loading sections..." /> : (
            <>
              <div className="flex gap-2">
                <input className="input-field flex-1" placeholder="Section name (e.g. Patio, Bar)" value={sectionForm.name} onChange={e => setSectionForm({ name: e.target.value })} />
                <button onClick={saveSection} disabled={!sectionForm.name.trim()} className="btn-primary text-sm">{editingSection ? 'Update' : 'Add'}</button>
                {editingSection && <button onClick={() => { setEditingSection(null); setSectionForm({ name: '' }); }} className="btn-secondary text-sm">Cancel</button>}
              </div>
              {(sections ?? []).length === 0 ? (
                <p className="text-sm text-gray-500">No sections yet. Create sections to organize tables and assign servers.</p>
              ) : (
                <div className="space-y-2">
                  {(sections ?? []).map(s => (
                    <div key={s.id} className="flex items-center justify-between p-3 bg-gray-50 rounded-lg">
                      <div>
                        <p className="font-medium text-sm">{s.name}</p>
                        <p className="text-xs text-gray-500">{allTables.filter(t => t.sectionId === s.id).length} tables · {assignmentBySection.get(s.id)?.staffName ? `Server: ${assignmentBySection.get(s.id)!.staffName}` : 'No server assigned for selected date'}</p>
                      </div>
                      <div className="flex gap-1">
                        <button onClick={() => { setEditingSection(s); setSectionForm({ name: s.name }); }} className="btn-ghost text-xs py-1"><Edit2 size={12} /></button>
                        <button onClick={() => deleteSection(s)} className="btn-ghost text-xs py-1 text-red-600"><Trash2 size={12} /></button>
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </>
          )}
        </div>

        <div className="card p-5 space-y-4">
          <h3 className="text-lg font-semibold flex items-center gap-2"><Users size={18} /> Server Section Assignments</h3>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Date</label>
              <input type="date" className="input-field" value={assignmentDate} onChange={e => setAssignmentDate(e.target.value)} />
            </div>
          </div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Section</label>
              <select className="input-field" value={assignmentForm.sectionId} onChange={e => setAssignmentForm(f => ({ ...f, sectionId: e.target.value }))}>
                <option value="">Select section</option>
                {(sections ?? []).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1">Server (staff member)</label>
              <select className="input-field" value={assignmentForm.staffMemberId} onChange={e => setAssignmentForm(f => ({ ...f, staffMemberId: e.target.value }))}>
                <option value="">Select staff</option>
                {staffMembers.map(m => <option key={m.id} value={m.id}>{m.firstName} {m.lastName} {m.employmentStatus ? `(${m.employmentStatus})` : ''}</option>)}
              </select>
            </div>
          </div>
          <button onClick={assignServer} disabled={!assignmentForm.sectionId || !assignmentForm.staffMemberId} className="btn-primary text-sm disabled:opacity-50">Assign / Replace for Date</button>
          <p className="text-xs text-gray-500">Assigning a section for a date replaces any previous server for that section and date.</p>

          <div className="border-t pt-3 space-y-2">
            <h4 className="font-medium text-sm text-gray-800">Assignments for {assignmentDate}</h4>
            {(assignments ?? []).length === 0 ? (
              <p className="text-sm text-gray-500">No server assignments for this date.</p>
            ) : (assignments ?? []).map(a => (
              <div key={a.id} className="flex items-center justify-between p-3 bg-gray-50 rounded-lg text-sm">
                <span className="font-medium">{a.sectionName}</span>
                <span className="text-gray-700">{a.staffName}</span>
              </div>
            ))}
          </div>
        </div>
      </div>

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Dining Table">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Label</label><input value={form.label} onChange={e => setForm({ ...form, label: e.target.value })} className="input-field" placeholder="e.g. Table 11" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Seat Capacity</label><input type="number" className="input-field" min={1} value={form.seatCapacity} onChange={e => setForm({ ...form, seatCapacity: e.target.value })} /></div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Section (optional)</label>
              <select className="input-field" value={form.sectionId} onChange={e => setForm({ ...form, sectionId: e.target.value })}>
                <option value="">No section</option>
                {(sections ?? []).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Table photo</label>
              <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={event => setNewPhoto(event.target.files?.[0] ?? null)} className="input-field" />
              {newPhoto && <p className="mt-1 text-xs text-gray-500">{newPhoto.name}</p>}
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating || !form.label.trim()} className="btn-primary">{creating ? 'Creating...' : 'Create Table'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editTable && (
        <Modal onClose={() => setEditTable(null)} title="Edit Table">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Label</label><input value={editForm.label} onChange={e => setEditForm({ ...editForm, label: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Seat Capacity</label><input type="number" className="input-field" min={1} value={editForm.seatCapacity} onChange={e => setEditForm({ ...editForm, seatCapacity: e.target.value })} /></div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Section</label>
              <select className="input-field" value={editForm.sectionId} onChange={e => setEditForm({ ...editForm, sectionId: e.target.value })}>
                <option value="">No section</option>
                {(sections ?? []).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Table photo</label>
              <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={event => setEditPhoto(event.target.files?.[0] ?? null)} className="input-field" />
              {editPhoto && <p className="mt-1 text-xs text-gray-500">{editPhoto.name}</p>}
              {!editPhoto && editTable.photoUrl && <img src={editTable.photoUrl} alt={editTable.label} className="mt-2 h-28 w-40 rounded-md object-cover" />}
              {editTable.photoUrl && <button type="button" onClick={async () => {
                setFormError(null);
                try {
                  await diningTablesApi.deletePhoto(editTable.id);
                  setEditTable({ ...editTable, photoUrl: null });
                  setEditPhoto(null);
                  refresh();
                } catch (deleteError) {
                  setFormError(deleteError instanceof Error ? deleteError.message : 'Could not remove the table photo.');
                }
              }} className="mt-2 text-sm text-red-700 hover:underline">Remove photo</button>}
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditTable(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleEdit} disabled={saving || !editForm.label.trim()} className="btn-primary">{saving ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
