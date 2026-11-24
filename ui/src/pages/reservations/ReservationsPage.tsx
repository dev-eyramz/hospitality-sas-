import { useState } from 'react';
import { Plus, Users, Eye, Edit2, Armchair } from 'lucide-react';
import { reservationsApi, diningTablesApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const statusBadge: Record<string, string> = {
  Requested: 'bg-gray-100 text-gray-800', Confirmed: 'bg-blue-100 text-blue-800',
  Seated: 'bg-green-100 text-green-800', Completed: 'bg-gray-100 text-gray-700',
  Cancelled: 'bg-red-100 text-red-700', NoShow: 'bg-amber-100 text-amber-800',
};

export function ReservationsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: reservations, loading, error, refresh } = useApi(
    () => venueId ? reservationsApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );
  const { data: tables } = useApi(
    () => venueId ? diningTablesApi.list(venueId) : Promise.resolve([]),
    [venueId]
  );
  const [showCreate, setShowCreate] = useState(false);
  const [form, setForm] = useState({ customerName: '', customerPhone: '', partySize: '2', reservationTime: '', notes: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [detailId, setDetailId] = useState<string | null>(null);
  const { data: detail, loading: detailLoading } = useApi(
    () => detailId ? reservationsApi.get(detailId) : Promise.resolve(null),
    [detailId]
  );
  const [editRes, setEditRes] = useState<{ id: string; customerName: string; customerPhone: string; partySize: number; reservationTime: string; notes: string } | null>(null);
  const [editForm, setEditForm] = useState({ customerName: '', customerPhone: '', partySize: '', reservationTime: '', notes: '' });
  const [saving, setSaving] = useState(false);
  const [seatRes, setSeatRes] = useState<{ id: string; customerName: string } | null>(null);
  const [seatTableId, setSeatTableId] = useState('');

  const handleCreate = async () => {
    if (!venueId || !form.customerName.trim() || !form.reservationTime) return;
    setCreating(true);
    setFormError(null);
    try {
      await reservationsApi.create({
        venueId, customerName: form.customerName, customerPhone: form.customerPhone || undefined,
        partySize: parseInt(form.partySize) || 2, reservationTime: new Date(form.reservationTime).toISOString(), notes: form.notes || undefined,
      });
      setShowCreate(false);
      setForm({ customerName: '', customerPhone: '', partySize: '2', reservationTime: '', notes: '' });
      setSuccessMsg('Reservation created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create reservation');
    } finally {
      setCreating(false);
    }
  };

  const handleAction = async (id: string, action: 'confirm' | 'complete' | 'noShow' | 'cancel') => {
    try {
      if (action === 'confirm') await reservationsApi.confirm(id);
      else if (action === 'complete') await reservationsApi.complete(id);
      else if (action === 'noShow') await reservationsApi.noShow(id);
      else if (action === 'cancel') await reservationsApi.cancel(id);
      refresh();
    } catch { /* refresh handles errors */ }
  };

  const handleUpdate = async () => {
    if (!editRes) return;
    setSaving(true);
    setFormError(null);
    try {
      await reservationsApi.update(editRes.id, {
        customerName: editForm.customerName || undefined,
        customerPhone: editForm.customerPhone || undefined,
        partySize: parseInt(editForm.partySize) || undefined,
        reservationTime: editForm.reservationTime ? new Date(editForm.reservationTime).toISOString() : undefined,
        notes: editForm.notes || undefined,
      });
      setEditRes(null);
      setSuccessMsg('Reservation updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update');
    } finally {
      setSaving(false);
    }
  };

  const handleSeat = async () => {
    if (!seatRes || !seatTableId) return;
    setSaving(true);
    setFormError(null);
    try {
      await reservationsApi.seat(seatRes.id, seatTableId);
      setSeatRes(null);
      setSeatTableId('');
      setSuccessMsg('Reservation seated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to seat reservation');
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading reservations..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="flex justify-between items-center">
        <h3 className="text-lg font-semibold">Reservations</h3>
        {venueId && <button onClick={() => setShowCreate(true)} className="btn-primary"><Plus size={16} className="mr-2" /> New Reservation</button>}
      </div>

      {(reservations ?? []).length === 0 ? (
        <EmptyState title="No reservations" description="Reservations will appear here when customers book" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Customer</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Party</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Time</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Phone</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {(reservations ?? []).map(r => (
                <tr key={r.id} className="hover:bg-gray-50">
                  <td className="px-6 py-4 font-medium">{r.customerName}</td>
                  <td className="px-6 py-4 text-sm"><Users size={14} className="inline mr-1" />{r.partySize}</td>
                  <td className="px-6 py-4 text-sm">{new Date(r.reservationTime).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[r.status] ?? 'bg-gray-100 text-gray-700'}`}>{r.status}</span></td>
                  <td className="px-6 py-4 text-sm text-gray-500">{r.customerPhone || '—'}</td>
                  <td className="px-6 py-4 flex gap-1">
                    <button onClick={() => setDetailId(r.id)} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Eye size={10} /></button>
                    {!['Completed', 'Cancelled', 'NoShow'].includes(r.status) && (
                      <button onClick={() => { setEditRes({ id: r.id, customerName: r.customerName, customerPhone: r.customerPhone ?? '', partySize: r.partySize, reservationTime: r.reservationTime, notes: r.notes ?? '' }); setEditForm({ customerName: r.customerName, customerPhone: r.customerPhone ?? '', partySize: String(r.partySize), reservationTime: r.reservationTime.slice(0, 16), notes: r.notes ?? '' }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Edit2 size={10} /> Edit</button>
                    )}
                    {r.status === 'Requested' && <button onClick={() => handleAction(r.id, 'confirm')} className="btn-primary text-xs py-1.5">Confirm</button>}
                    {r.status === 'Confirmed' && <button onClick={() => { setFormError(null); setSeatRes({ id: r.id, customerName: r.customerName }); setSeatTableId(''); }} className="btn-primary text-xs py-1.5 flex items-center gap-1"><Armchair size={12} /> Seat</button>}
                    {r.status === 'Seated' && <button onClick={() => handleAction(r.id, 'complete')} className="btn-primary text-xs py-1.5">Complete</button>}
                    {r.status === 'Confirmed' && <button onClick={() => handleAction(r.id, 'noShow')} className="btn-ghost text-xs py-1.5 text-amber-600">No-Show</button>}
                    {!['Completed', 'Cancelled', 'NoShow'].includes(r.status) && <button onClick={() => handleAction(r.id, 'cancel')} className="btn-ghost text-xs py-1.5 text-red-600">Cancel</button>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Reservation">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name *</label><input value={form.customerName} onChange={e => setForm({ ...form, customerName: e.target.value })} className="input-field" placeholder="John Smith" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone</label><input value={form.customerPhone} onChange={e => setForm({ ...form, customerPhone: e.target.value })} className="input-field" placeholder="+1 (555) 123-4567" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min="1" max="20" value={form.partySize} onChange={e => setForm({ ...form, partySize: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Date & Time *</label><input type="datetime-local" value={form.reservationTime} onChange={e => setForm({ ...form, reservationTime: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><textarea value={form.notes} onChange={e => setForm({ ...form, notes: e.target.value })} className="input-field" rows={2} placeholder="Allergies, special occasions, seating preferences..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating || !form.customerName.trim() || !form.reservationTime} className="btn-primary">{creating ? 'Creating...' : 'Create Reservation'}</button>
            </div>
          </div>
        </Modal>
      )}

      {detailId && (
        <Modal onClose={() => setDetailId(null)} title="Reservation Detail">
          {detailLoading ? <LoadingSpinner message="Loading..." /> : detail ? (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-4">
                <div><p className="text-xs text-gray-500 mb-1">Customer</p><p className="text-sm font-medium">{detail.customerName}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Phone</p><p className="text-sm">{detail.customerPhone || '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Party Size</p><p className="text-sm">{detail.partySize}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Status</p><span className={`badge ${statusBadge[detail.status] ?? 'bg-gray-100 text-gray-700'}`}>{detail.status}</span></div>
                <div><p className="text-xs text-gray-500 mb-1">Reservation Time</p><p className="text-sm">{new Date(detail.reservationTime).toLocaleString()}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Table</p><p className="text-sm">{detail.diningTableId ? detail.diningTableId.slice(0, 8) : '—'}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Created</p><p className="text-sm">{new Date(detail.createdAt).toLocaleString()}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Seated</p><p className="text-sm">{detail.seatedAt ? new Date(detail.seatedAt).toLocaleString() : '—'}</p></div>
              </div>
              {detail.notes && <div><p className="text-xs text-gray-500 mb-1">Notes</p><p className="text-sm bg-gray-50 p-3 rounded-lg">{detail.notes}</p></div>}
              <div className="flex justify-end pt-2"><button onClick={() => setDetailId(null)} className="btn-secondary">Close</button></div>
            </div>
          ) : (
            <EmptyState title="Not found" description="Reservation details could not be loaded" />
          )}
        </Modal>
      )}

      {seatRes && (
        <Modal onClose={() => setSeatRes(null)} title={`Seat ${seatRes.customerName}`}>
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Dining table</label>
              <select value={seatTableId} onChange={e => setSeatTableId(e.target.value)} className="input-field">
                <option value="">Select a table...</option>
                {(tables ?? []).filter(t => t.status === 'Available').map(t => <option key={t.id} value={t.id}>{t.label} (capacity {t.seatCapacity})</option>)}
                {(tables ?? []).filter(t => t.status !== 'Available').map(t => <option key={t.id} value={t.id}>{t.label} ({t.status}, capacity {t.seatCapacity})</option>)}
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setSeatRes(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleSeat} disabled={saving || !seatTableId} className="btn-primary">{saving ? 'Seating...' : 'Seat Reservation'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editRes && (
        <Modal onClose={() => setEditRes(null)} title="Edit Reservation">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Customer Name</label><input value={editForm.customerName} onChange={e => setEditForm({ ...editForm, customerName: e.target.value })} className="input-field" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Phone</label><input value={editForm.customerPhone} onChange={e => setEditForm({ ...editForm, customerPhone: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Party Size</label><input type="number" min="1" max="20" value={editForm.partySize} onChange={e => setEditForm({ ...editForm, partySize: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Date & Time</label><input type="datetime-local" value={editForm.reservationTime} onChange={e => setEditForm({ ...editForm, reservationTime: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><textarea value={editForm.notes} onChange={e => setEditForm({ ...editForm, notes: e.target.value })} className="input-field" rows={2} /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditRes(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleUpdate} disabled={saving} className="btn-primary">{saving ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
