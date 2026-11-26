import { confirmAction, promptAction } from '../../components/shared';
import { useState } from 'react';
import { Clock, CheckCircle, Play, SkipForward, XCircle, Plus, Settings, Eye } from 'lucide-react';
import { kitchenApi, type KitchenTicketDto, type KitchenStationDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { useAuth } from '../../hooks/useAuth';

const severityColors = { OnTime: 'border-t-green-500', Warning: 'border-t-amber-500', Late: 'border-t-red-500' };
const nextStatus: Record<string, { label: string; icon: React.ReactNode; color: string; newStatus: string }> = {
  New: { label: 'Start', icon: <Play size={14} />, color: 'btn-primary', newStatus: 'InProgress' },
  InProgress: { label: 'Ready', icon: <CheckCircle size={14} />, color: 'btn-primary', newStatus: 'Ready' },
  Ready: { label: 'Bump', icon: <SkipForward size={14} />, color: 'btn-secondary', newStatus: 'Bumped' },
};

export function KitchenPage() {
  const { user } = useAuth();
  const canManageKitchen = user?.role === 'Owner' || user?.role === 'Manager'
    || user?.jobRoles.includes('KitchenManager') === true;
  const [venueId, setVenueId] = useState('');
  const { data: tickets, loading, error: ticketsError, refresh: refreshTickets } = useApi(
    () => kitchenApi.listTickets({ venueId: venueId || undefined, activeOnly: true }),
    [venueId],
    !!venueId
  );
  const { data: stations, error: stationsError, refresh: refreshStations } = useApi(
    () => kitchenApi.listStations(venueId),
    [venueId],
    !!venueId
  );
  const error = ticketsError || stationsError;
  const refresh = () => Promise.all([refreshTickets(), refreshStations()]);
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );

  const [showStationModal, setShowStationModal] = useState(false);
  const [stationForm, setStationForm] = useState({ name: '', displayOrder: '1' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [editStation, setEditStation] = useState<KitchenStationDto | null>(null);
  const [editStationForm, setEditStationForm] = useState({ name: '', displayOrder: '' });
  const [showManageStations, setShowManageStations] = useState(false);
  const [detailTicket, setDetailTicket] = useState<KitchenTicketDto | null>(null);

  const handleStatusChange = async (ticket: KitchenTicketDto) => {
    const next = nextStatus[ticket.status];
    if (!next) return;
    setFormError(null);
    try {
      await kitchenApi.updateTicketStatus(ticket.id, next.newStatus);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update ticket status.');
    }
  };

  const handleVoidTicket = async (ticket: KitchenTicketDto) => {
    const reason = await promptAction(`Add a reason for voiding kitchen ticket #${ticket.orderNumber}.`, { title: 'Void kitchen ticket', confirmLabel: 'Void ticket', placeholder: 'Reason for voiding', required: true });
    if (reason === null) return;
    const trimmed = reason.trim();
    if (!trimmed) {
      setFormError('A void reason is required.');
      return;
    }
    setFormError(null);
    try {
      await kitchenApi.voidTicket(ticket.id, trimmed);
      setSuccessMsg('Ticket voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void ticket');
    }
  };

  const handleCreateStation = async () => {
    if (!stationForm.name.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await kitchenApi.createStation(venueId, stationForm.name, parseInt(stationForm.displayOrder) || 1);
      setShowStationModal(false);
      setStationForm({ name: '', displayOrder: '1' });
      setSuccessMsg('Station created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create station');
    } finally {
      setCreating(false);
    }
  };

  const handleEditStation = async () => {
    if (!editStation || !editStationForm.name.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await kitchenApi.updateStation(editStation.id, { name: editStationForm.name, displayOrder: parseInt(editStationForm.displayOrder) || 1 });
      setEditStation(null);
      setSuccessMsg('Station updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update station');
    } finally {
      setCreating(false);
    }
  };

  const handleDeactivateStation = async (station: KitchenStationDto) => {
    if (!await confirmAction(`Deactivate station "${station.name}"?`)) return;
    try {
      await kitchenApi.deactivateStation(station.id);
      setSuccessMsg('Station deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate station');
    }
  };

  const handleMoveStation = async (stationId: string, direction: 'up' | 'down') => {
    const ordered = [...(stations ?? [])].sort((a, b) => a.displayOrder - b.displayOrder || a.name.localeCompare(b.name));
    const index = ordered.findIndex(s => s.id === stationId);
    const targetIndex = direction === 'up' ? index - 1 : index + 1;
    if (index < 0 || targetIndex < 0 || targetIndex >= ordered.length) return;
    const swapped = [...ordered];
    const [moved] = swapped.splice(index, 1);
    if (!moved) return;
    swapped.splice(targetIndex, 0, moved);
    try {
      await kitchenApi.reorderStations(swapped.map(s => s.id));
      setSuccessMsg('Station order updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to reorder stations');
    }
  };

  const formatElapsed = (seconds: number) => {
    const m = Math.floor(seconds / 60);
    const s = seconds % 60;
    return `${m}:${s.toString().padStart(2, '0')}`;
  };

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading kitchen display..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const activeTickets = (tickets ?? []).filter(t => t.status !== 'Bumped' && t.status !== 'Voided');
  const allStations = stations ?? [];

  return (
    <div className="space-y-6">
      {venueSelector}

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {/* Station management */}
      {venueId && (
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <Settings size={16} className="text-gray-500" />
            <span className="text-sm font-medium text-gray-700">Stations ({allStations.length})</span>
            <div className="flex gap-1 ml-2">
              {allStations.map(s => (
                <span key={s.id} className="badge bg-gray-100 text-gray-700">{s.name}</span>
              ))}
            </div>
          </div>
          {canManageKitchen && <div className="flex gap-2">
            <button onClick={() => setShowManageStations(!showManageStations)} className="btn-ghost text-xs py-1.5">Manage Stations</button>
            <button onClick={() => { setShowStationModal(true); setFormError(null); }} className="btn-secondary text-xs py-1.5"><Plus size={12} className="mr-1" /> Add Station</button>
          </div>}
        </div>
      )}

      {canManageKitchen && showManageStations && allStations.length > 0 && (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Station</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Order</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {allStations.map(s => (
                <tr key={s.id} className="hover:bg-gray-50">
                  <td className="px-6 py-3 font-medium text-sm">{s.name}</td>
                  <td className="px-6 py-3 text-sm text-gray-600">{s.displayOrder}</td>
                  <td className="px-6 py-3 flex gap-1 justify-end">
                    <button onClick={() => void handleMoveStation(s.id, 'up')} className="btn-ghost text-xs py-1" disabled={allStations[0]?.id === s.id}>Up</button>
                    <button onClick={() => void handleMoveStation(s.id, 'down')} className="btn-ghost text-xs py-1" disabled={allStations[allStations.length - 1]?.id === s.id}>Down</button>
                    <button onClick={() => { setEditStation(s); setEditStationForm({ name: s.name, displayOrder: String(s.displayOrder) }); setFormError(null); }} className="btn-ghost text-xs py-1">Edit</button>
                    <button onClick={() => handleDeactivateStation(s)} className="btn-ghost text-xs py-1 text-red-600">Deactivate</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <div className="flex items-center justify-between">
        <div className="flex items-center gap-4">
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-green-500" /><span className="text-gray-600">On Time</span></div>
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-amber-500" /><span className="text-gray-600">Warning (10m+)</span></div>
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-red-500" /><span className="text-gray-600">Late (15m+)</span></div>
        </div>
        <div className="text-sm text-gray-500">{activeTickets.length} active tickets</div>
      </div>

      {activeTickets.length === 0 ? (
        <EmptyState title="No active tickets" description="Tickets will appear here when orders are confirmed" />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
          {activeTickets.map(ticket => (
            <div key={ticket.id} className={`card border-t-4 ${severityColors[ticket.ageSeverity]} p-4`}>
              <div className="flex items-center justify-between mb-3">
                <span className="text-lg font-bold text-gray-900">#{ticket.orderNumber}</span>
                <div className={`flex items-center gap-1 text-sm font-mono ${ticket.ageSeverity === 'Late' ? 'text-red-600' : ticket.ageSeverity === 'Warning' ? 'text-amber-600' : 'text-gray-600'}`}>
                  <Clock size={14} />{formatElapsed(ticket.elapsedSeconds)}
                </div>
              </div>
              <div className="space-y-2 mb-4">
                {ticket.lines.map((line, i) => (
                  <div key={i} className="flex items-start gap-2">
                    <span className="bg-gray-100 text-gray-700 text-xs font-bold px-1.5 py-0.5 rounded-sm">{line.quantity}x</span>
                    <div>
                      <p className="text-sm font-medium text-gray-900">{line.menuItemName}</p>
                      {line.notes && <p className="text-xs text-amber-600 italic">{line.notes}</p>}
                    </div>
                  </div>
                ))}
              </div>
              <div className="flex gap-2">
                {nextStatus[ticket.status] && (
                  <button onClick={() => handleStatusChange(ticket)} className={`flex-1 ${nextStatus[ticket.status]!.color} text-sm py-2 flex items-center justify-center gap-2`}>
                    {nextStatus[ticket.status]!.icon} {nextStatus[ticket.status]!.label}
                  </button>
                )}
                <button onClick={() => setDetailTicket(ticket)} className="btn-ghost text-xs py-2 flex items-center gap-1">
                  <Eye size={14} /> Details
                </button>
                {canManageKitchen && ticket.status !== 'Bumped' && (
                  <button onClick={() => handleVoidTicket(ticket)} className="btn-ghost text-xs py-2 text-red-600 flex items-center gap-1">
                    <XCircle size={14} /> Void
                  </button>
                )}
              </div>
            </div>
          ))}
        </div>
      )}

      {canManageKitchen && showStationModal && (
        <Modal onClose={() => setShowStationModal(false)} title="Add Kitchen Station">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Station Name</label><input value={stationForm.name} onChange={e => setStationForm({ ...stationForm, name: e.target.value })} className="input-field" placeholder="e.g. Grill, Sauté, Salad" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Display Order</label><input type="number" min={1} value={stationForm.displayOrder} onChange={e => setStationForm({ ...stationForm, displayOrder: e.target.value })} className="input-field" /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowStationModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreateStation} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Station'}</button></div>
          </div>
        </Modal>
      )}

      {canManageKitchen && editStation && (
        <Modal onClose={() => setEditStation(null)} title="Edit Station">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Station Name</label><input value={editStationForm.name} onChange={e => setEditStationForm({ ...editStationForm, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Display Order</label><input type="number" min={1} value={editStationForm.displayOrder} onChange={e => setEditStationForm({ ...editStationForm, displayOrder: e.target.value })} className="input-field" /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setEditStation(null)} className="btn-secondary">Cancel</button><button onClick={handleEditStation} disabled={creating} className="btn-primary">{creating ? 'Saving...' : 'Save Changes'}</button></div>
          </div>
        </Modal>
      )}

      {detailTicket && (
        <Modal onClose={() => setDetailTicket(null)} title={`Ticket #${detailTicket.orderNumber}`}>
          <div className="space-y-4">
            <div className="grid grid-cols-2 gap-3 text-sm">
              <div><p className="text-gray-500">Status</p><p className="font-medium">{detailTicket.status}</p></div>
              <div><p className="text-gray-500">Age</p><p className="font-medium">{formatElapsed(detailTicket.elapsedSeconds)} ({detailTicket.ageSeverity})</p></div>
              <div><p className="text-gray-500">Fired at</p><p className="font-medium">{new Date(detailTicket.firedAt).toLocaleString()}</p></div>
              <div><p className="text-gray-500">Order</p><p className="font-medium font-mono text-xs">{detailTicket.orderId}</p></div>
            </div>
            <div>
              <p className="text-sm font-medium text-gray-700 mb-2">Lines</p>
              <div className="space-y-2">
                {detailTicket.lines.map((line, i) => (
                  <div key={i} className="flex items-start justify-between border border-gray-100 rounded-lg p-2">
                    <div>
                      <p className="text-sm font-medium text-gray-900">{line.menuItemName}</p>
                      {line.notes && <p className="text-xs text-amber-600 italic">{line.notes}</p>}
                    </div>
                    <span className="bg-gray-100 text-gray-700 text-xs font-bold px-2 py-0.5 rounded-sm">{line.quantity}x</span>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
