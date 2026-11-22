import { useState } from 'react';
import { Plus, Armchair, Edit2, Trash2, RefreshCw } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { diningTablesApi, type DiningTableDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';

const statusColors: Record<string, string> = {
  Available: 'bg-green-100 border-green-300 text-green-800',
  Occupied: 'bg-red-100 border-red-300 text-red-800',
  Reserved: 'bg-amber-100 border-amber-300 text-amber-800',
};

export function TablesPage() {
  const [venueId, setVenueId] = useState('');
  const { data: tables, loading, error, refresh } = useApi(
    () => diningTablesApi.list(venueId),
    [venueId]
  );
  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ label: '', seatCapacity: '4' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [editTable, setEditTable] = useState<DiningTableDto | null>(null);
  const [editForm, setEditForm] = useState({ label: '', seatCapacity: '' });
  const [saving, setSaving] = useState(false);

  const handleCreate = async () => {
    if (!form.label.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await diningTablesApi.create(venueId, form.label, parseInt(form.seatCapacity) || 4);
      setShowModal(false);
      setForm({ label: '', seatCapacity: '4' });
      setSuccessMsg('Table created');
      setTimeout(() => setSuccessMsg(null), 3000);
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
      await diningTablesApi.update(editTable.id, { label: editForm.label, seatCapacity: parseInt(editForm.seatCapacity) || 4 });
      setEditTable(null);
      setSuccessMsg('Table updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update table');
    } finally {
      setSaving(false);
    }
  };

  const handleDelete = async (table: DiningTableDto) => {
    if (!confirm(`Delete table "${table.label}"? This cannot be undone.`)) return;
    try {
      await diningTablesApi.delete(table.id);
      setSuccessMsg('Table deleted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete table');
    }
  };

  const handleStatusChange = async (table: DiningTableDto, newStatus: string) => {
    try {
      await diningTablesApi.updateStatus(table.id, newStatus);
      setSuccessMsg(`Table marked as ${newStatus}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update status');
    }
  };

  if (loading) return <LoadingSpinner message="Loading tables..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allTables = tables ?? [];
  const available = allTables.filter(t => t.status === 'Available').length;
  const occupied = allTables.filter(t => t.status === 'Occupied').length;
  const reserved = allTables.filter(t => t.status === 'Reserved').length;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Available</p><p className="text-2xl font-bold text-green-600 mt-1">{available}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Occupied</p><p className="text-2xl font-bold text-red-600 mt-1">{occupied}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Reserved</p><p className="text-2xl font-bold text-amber-600 mt-1">{reserved}</p></div>
      </div>

      <div className="flex justify-between items-center">
        <h3 className="text-lg font-semibold">Floor Plan</h3>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Table</button>
      </div>

      {allTables.length === 0 ? (
        <EmptyState title="No dining tables" description="Add your first table to set up the floor plan" />
      ) : (
        <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 gap-4">
          {allTables.map(table => (
            <div key={table.id} className={`card p-5 text-center border-2 ${statusColors[table.status] ?? 'border-gray-200'} hover:shadow-md transition-all`}>
              <Armchair size={32} className="mx-auto mb-2 opacity-60" />
              <p className="font-semibold text-gray-900">{table.label}</p>
              <p className="text-sm text-gray-600 mt-1">{table.seatCapacity} seats</p>
              <span className={`inline-block mt-2 text-xs font-medium px-2 py-0.5 rounded-full ${statusColors[table.status] ?? 'bg-gray-100 text-gray-700'}`}>{table.status}</span>
              <div className="flex gap-1 mt-3 pt-2 border-t border-gray-100 justify-center">
                <button onClick={() => { setEditTable(table); setEditForm({ label: table.label, seatCapacity: String(table.seatCapacity) }); setFormError(null); }} className="btn-ghost text-xs py-1 flex items-center gap-0.5"><Edit2 size={10} /> Edit</button>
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

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Dining Table">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Label</label><input value={form.label} onChange={e => setForm({ ...form, label: e.target.value })} className="input-field" placeholder="e.g. Table 11" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Seat Capacity</label><input type="number" className="input-field" min={1} value={form.seatCapacity} onChange={e => setForm({ ...form, seatCapacity: e.target.value })} /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Table'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editTable && (
        <Modal onClose={() => setEditTable(null)} title="Edit Table">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Label</label><input value={editForm.label} onChange={e => setEditForm({ ...editForm, label: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Seat Capacity</label><input type="number" className="input-field" min={1} value={editForm.seatCapacity} onChange={e => setEditForm({ ...editForm, seatCapacity: e.target.value })} /></div>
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
