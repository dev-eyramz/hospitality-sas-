import { Modal, confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Plus, Search, Building2, MapPin, Edit2, Trash2 } from 'lucide-react';
import { venuesApi, type VenueDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';

export { Modal } from '../../components/shared';

const venueTypeColors: Record<string, string> = {
  Restaurant: 'bg-blue-100 text-blue-800',
  Bar: 'bg-purple-100 text-purple-800',
  Lounge: 'bg-amber-100 text-amber-800',
  Spot: 'bg-green-100 text-green-800',
};

export function VenuesPage() {
  const { data: venues, loading, error, refresh } = useApi(() => venuesApi.list());
  const { data: timeZones, loading: timeZonesLoading, error: timeZonesError } = useApi(() => venuesApi.timeZones(), []);
  const [showModal, setShowModal] = useState(false);
  const [search, setSearch] = useState('');
  const [newVenue, setNewVenue] = useState({ name: '', venueType: 'Restaurant', timeZone: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [editVenue, setEditVenue] = useState<VenueDto | null>(null);
  const [editForm, setEditForm] = useState({
    name: '',
    venueType: '',
    hotelCheckInTime: '15:00',
    hotelCheckOutTime: '11:00',
    hotelEarlyCheckInMinutes: 0,
    hotelLateCheckOutMinutes: 0,
    timeZone: '',
  });
  const [saving, setSaving] = useState(false);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const filtered = (venues ?? []).filter(v => v.name.toLowerCase().includes(search.toLowerCase()));

  const handleCreate = async () => {
    if (!newVenue.name.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await venuesApi.create({ ...newVenue, timeZone: newVenue.timeZone || undefined });
      setShowModal(false);
      setNewVenue({ name: '', venueType: 'Restaurant', timeZone: '' });
      setSuccessMsg('Venue created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create venue');
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editVenue || !editForm.name.trim()) return;
    setSaving(true);
    setFormError(null);
    try {
      await venuesApi.update(editVenue.id, { ...editForm, timeZone: editForm.timeZone || undefined });
      setEditVenue(null);
      setSuccessMsg('Venue updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update venue');
    } finally {
      setSaving(false);
    }
  };

  const handleDelete = async (venue: VenueDto) => {
    if (!await confirmAction(`Delete venue "${venue.name}"? This action cannot be undone.`)) return;
    try {
      await venuesApi.delete(venue.id);
      setSuccessMsg('Venue deleted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete venue');
    }
  };

  if (loading) return <LoadingSpinner message="Loading venues..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="relative flex-1 max-w-md">
          <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
          <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search venues..." className="input-field pl-10" />
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Venue</button>
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {filtered.length === 0 ? (
        <EmptyState title="No venues found" description={search ? 'Try a different search term' : 'Create your first venue to get started'} />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
          {filtered.map(venue => (
            <div key={venue.id} className="card p-6 hover:shadow-md transition-shadow">
              <div className="flex items-start justify-between mb-4">
                <div className="w-12 h-12 bg-brand-50 rounded-xl flex items-center justify-center">
                  <Building2 size={24} className="text-brand-600" />
                </div>
                <span className={`badge ${venueTypeColors[venue.venueType] ?? 'bg-gray-100 text-gray-700'}`}>{venue.venueType}</span>
              </div>
              <h3 className="text-lg font-semibold text-gray-900">{venue.name}</h3>
              <div className="flex items-center gap-1.5 mt-2 text-sm text-gray-500">
                <MapPin size={14} />
                <span>Created {new Date(venue.createdAt).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })}</span>
              </div>
              {venue.timeZone && <p className="mt-1 text-xs text-gray-500">Time zone: {venue.timeZone}</p>}
              <div className="flex gap-2 mt-4 pt-3 border-t border-gray-100">
                <button onClick={() => { setEditVenue(venue); setEditForm({
                  name: venue.name,
                  venueType: venue.venueType,
                  hotelCheckInTime: venue.hotelCheckInTime?.slice(0, 5) ?? '15:00',
                  hotelCheckOutTime: venue.hotelCheckOutTime?.slice(0, 5) ?? '11:00',
                  hotelEarlyCheckInMinutes: venue.hotelEarlyCheckInMinutes ?? 0,
                  hotelLateCheckOutMinutes: venue.hotelLateCheckOutMinutes ?? 0,
                  timeZone: venue.timeZone ?? '',
                }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-1"><Edit2 size={12} /> Edit</button>
                <button onClick={() => handleDelete(venue)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><Trash2 size={12} /> Delete</button>
              </div>
            </div>
          ))}
        </div>
      )}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add New Venue">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Venue Name</label>
              <input value={newVenue.name} onChange={e => setNewVenue({ ...newVenue, name: e.target.value })} className="input-field" placeholder="e.g. Acme Uptown" />
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Type</label>
              <select value={newVenue.venueType} onChange={e => setNewVenue({ ...newVenue, venueType: e.target.value })} className="input-field">
                <option>Restaurant</option><option>Bar</option><option>Lounge</option><option>Spot</option>
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Venue'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editVenue && (
        <Modal onClose={() => setEditVenue(null)} title="Edit Venue">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Venue Name</label>
              <input value={editForm.name} onChange={e => setEditForm({ ...editForm, name: e.target.value })} className="input-field" />
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Type</label>
              <select value={editForm.venueType} onChange={e => setEditForm({ ...editForm, venueType: e.target.value })} className="input-field">
                <option>Restaurant</option><option>Bar</option><option>Lounge</option><option>Spot</option>
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Venue time zone</label>
              <select value={newVenue.timeZone} onChange={e => setNewVenue({ ...newVenue, timeZone: e.target.value })} className="input-field" disabled={timeZonesLoading}>
                <option value="">Use tenant time zone</option>
                {(timeZones ?? []).map(zone => <option key={zone.id} value={zone.id}>{zone.id} · {zone.displayName}</option>)}
              </select>
              {timeZonesError && <p role="alert" className="mt-1 text-xs text-red-700">Time zones could not be loaded: {timeZonesError}</p>}
            </div>
            <div className="grid grid-cols-2 gap-3">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Hotel check-in time</label>
                <input type="time" value={editForm.hotelCheckInTime} onChange={e => setEditForm({ ...editForm, hotelCheckInTime: e.target.value })} className="input-field" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Venue time zone</label>
                <select value={editForm.timeZone} onChange={e => setEditForm({ ...editForm, timeZone: e.target.value })} className="input-field" disabled={timeZonesLoading}>
                  <option value="">Keep tenant default</option>
                  {(timeZones ?? []).map(zone => <option key={zone.id} value={zone.id}>{zone.id} · {zone.displayName}</option>)}
                </select>
                {timeZonesError && <p role="alert" className="mt-1 text-xs text-red-700">Time zones could not be loaded: {timeZonesError}</p>}
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Hotel check-out time</label>
                <input type="time" value={editForm.hotelCheckOutTime} onChange={e => setEditForm({ ...editForm, hotelCheckOutTime: e.target.value })} className="input-field" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Early check-in allowance (minutes)</label>
                <input type="number" min={0} max={1440} value={editForm.hotelEarlyCheckInMinutes} onChange={e => setEditForm({ ...editForm, hotelEarlyCheckInMinutes: Number(e.target.value) })} className="input-field" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Late check-out allowance (minutes)</label>
                <input type="number" min={0} max={1440} value={editForm.hotelLateCheckOutMinutes} onChange={e => setEditForm({ ...editForm, hotelLateCheckOutMinutes: Number(e.target.value) })} className="input-field" />
              </div>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditVenue(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleEdit} disabled={saving || !editForm.name.trim()} className="btn-primary">{saving ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
