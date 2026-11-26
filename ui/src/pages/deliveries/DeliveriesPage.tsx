import { useRef, useState } from 'react';
import { Truck, MapPin, UserCheck, Clock, CheckCircle, XCircle, Plus, Eye } from 'lucide-react';
import { deliveriesApi, type DeliveryDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector, useDialogAccessibility } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const statusBadge: Record<string, { bg: string; icon: React.ReactNode }> = {
  Pending: { bg: 'bg-gray-100 text-gray-700', icon: <Clock size={12} /> },
  Assigned: { bg: 'bg-blue-100 text-blue-800', icon: <UserCheck size={12} /> },
  InTransit: { bg: 'bg-amber-100 text-amber-800', icon: <Truck size={12} /> },
  Delivered: { bg: 'bg-green-100 text-green-800', icon: <CheckCircle size={12} /> },
  Failed: { bg: 'bg-red-100 text-red-700', icon: <XCircle size={12} /> },
};

const statusTransitions: Record<string, string[]> = {
  Pending: ['Assigned', 'Failed'],
  Assigned: ['InTransit', 'Failed'],
  InTransit: ['Delivered', 'Failed'],
  Delivered: [],
  Failed: ['Pending'],
};

export function DeliveriesPage() {
  const [venueId, setVenueId] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const { data: deliveries, loading, error, refresh } = useApi(
    () => venueId ? deliveriesApi.list(venueId, statusFilter ? { status: statusFilter } : undefined) : Promise.resolve([]),
    [venueId, statusFilter]
  );

  const [assignModal, setAssignModal] = useState<DeliveryDto | null>(null);
  const assignDialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(assignDialogRef, () => setAssignModal(null), !!assignModal);
  const [driverId, setDriverId] = useState('');
  const [actionLoading, setActionLoading] = useState(false);
  const [msg, setMsg] = useState<string | null>(null);
  const [formError, setFormError] = useState<string | null>(null);
  const [showCreate, setShowCreate] = useState(false);
  const [createForm, setCreateForm] = useState({ orderId: '', deliveryAddress: '' });
  const [detail, setDetail] = useState<DeliveryDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  const handleCreate = async () => {
    if (!venueId || !createForm.orderId.trim()) return;
    setActionLoading(true);
    setFormError(null);
    try {
      await deliveriesApi.create({
        orderId: createForm.orderId.trim(),
        venueId,
        deliveryAddress: createForm.deliveryAddress.trim() || undefined,
      });
      setShowCreate(false);
      setCreateForm({ orderId: '', deliveryAddress: '' });
      setMsg('Delivery created');
      setTimeout(() => setMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create delivery');
    } finally {
      setActionLoading(false);
    }
  };

  const openDetail = async (id: string) => {
    setDetailLoading(true);
    setFormError(null);
    try {
      const d = await deliveriesApi.get(id);
      setDetail(d);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to load delivery details');
    } finally {
      setDetailLoading(false);
    }
  };

  const handleAssignDriver = async () => {
    if (!assignModal || !driverId) return;
    setActionLoading(true);
    setFormError(null);
    try {
      await deliveriesApi.assignDriver(assignModal.id, driverId);
      setAssignModal(null);
      setDriverId('');
      setMsg('Driver assigned successfully');
      setTimeout(() => setMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to assign driver');
    } finally {
      setActionLoading(false);
    }
  };

  const handleStatusChange = async (delivery: DeliveryDto, newStatus: string) => {
    setActionLoading(true);
    setFormError(null);
    try {
      await deliveriesApi.updateStatus(delivery.id, newStatus);
      setMsg(`Delivery status updated to ${newStatus}`);
      setTimeout(() => setMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update status');
    } finally {
      setActionLoading(false);
    }
  };

  const allDeliveries = deliveries ?? [];
  const active = allDeliveries.filter(d => d.status !== 'Delivered' && d.status !== 'Failed');
  const delivered = allDeliveries.filter(d => d.status === 'Delivered').length;

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between flex-wrap gap-3">
        <div className="flex items-center gap-4">
          <label className="text-sm font-medium text-gray-700">Venue:</label>
          <VenueSelector value={venueId} onChange={setVenueId} />
        </div>
        {venueId && <button onClick={() => { setFormError(null); setShowCreate(true); }} className="btn-primary flex items-center gap-2"><Plus size={16} /> New Delivery</button>}
      </div>

      {msg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{msg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading deliveries..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      <div className="grid grid-cols-1 sm:grid-cols-4 gap-4">
        <div className="card p-4"><p className="text-sm text-gray-500">Total</p><p className="text-2xl font-bold">{allDeliveries.length}</p></div>
        <div className="card p-4"><p className="text-sm text-gray-500">Active</p><p className="text-2xl font-bold text-amber-600">{active.length}</p></div>
        <div className="card p-4"><p className="text-sm text-gray-500">Delivered</p><p className="text-2xl font-bold text-green-600">{delivered}</p></div>
        <div className="card p-4"><p className="text-sm text-gray-500">Failed</p><p className="text-2xl font-bold text-red-600">{allDeliveries.filter(d => d.status === 'Failed').length}</p></div>
      </div>

      <div className="flex gap-3 items-center">
        <label className="text-sm text-gray-500">Filter:</label>
        <select value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)} className="input w-auto">
          <option value="">All statuses</option>
          <option value="Pending">Pending</option>
          <option value="Assigned">Assigned</option>
          <option value="InTransit">In Transit</option>
          <option value="Delivered">Delivered</option>
          <option value="Failed">Failed</option>
        </select>
      </div>

      {allDeliveries.length === 0 ? (
        <EmptyState title="No deliveries" description="Delivery orders will appear here for tracking." />
      ) : (
        <div className="space-y-3">
          {allDeliveries.map(d => {
            const badge = statusBadge[d.status] || { bg: 'bg-gray-100', icon: null };
            const transitions = statusTransitions[d.status] || [];

            return (
              <div key={d.id} className="card p-4">
                <div className="flex items-start justify-between">
                  <div className="flex items-center gap-3">
                    <div className="w-10 h-10 bg-brand-100 rounded-full flex items-center justify-center">
                      <Truck size={18} className="text-brand-600" />
                    </div>
                    <div>
                      <p className="font-semibold text-gray-900">Order #{d.orderNumber}</p>
                      {d.deliveryAddress && <p className="text-xs text-gray-500 flex items-center gap-1"><MapPin size={12} /> {d.deliveryAddress}</p>}
                      {d.driverName && <p className="text-xs text-gray-500 flex items-center gap-1"><UserCheck size={12} /> {d.driverName}</p>}
                    </div>
                  </div>
                  <span className={`text-xs px-2 py-1 rounded-full flex items-center gap-1 ${badge.bg}`}>
                    {badge.icon} {d.status}
                  </span>
                </div>
                <div className="mt-3 flex flex-wrap gap-2">
                  <button onClick={() => void openDetail(d.id)} className="text-xs bg-gray-50 text-gray-700 px-3 py-1.5 rounded hover:bg-gray-100 flex items-center gap-1"><Eye size={12} /> Details</button>
                  {d.status === 'Pending' && (
                    <button onClick={() => setAssignModal(d)} className="text-xs bg-blue-50 text-blue-700 px-3 py-1.5 rounded hover:bg-blue-100">
                      Assign Driver
                    </button>
                  )}
                  {transitions.map(s => (
                    <button key={s} onClick={() => handleStatusChange(d, s)} disabled={actionLoading}
                      className={`text-xs px-3 py-1.5 rounded hover:opacity-80 ${s === 'Failed' ? 'bg-red-50 text-red-700 hover:bg-red-100' : 'bg-green-50 text-green-700 hover:bg-green-100'}`}>
                      → {s}
                    </button>
                  ))}
                </div>
                <div className="mt-2 flex gap-4 text-xs text-gray-400 flex-wrap">
                  {d.assignedAt && <span>Assigned: {new Date(d.assignedAt).toLocaleString()}</span>}
                  {d.departedAt && <span>Departed: {new Date(d.departedAt).toLocaleString()}</span>}
                  {d.deliveredAt && <span>Delivered: {new Date(d.deliveredAt).toLocaleString()}</span>}
                  {d.driverNotes && <span>Notes: {d.driverNotes}</span>}
                </div>
              </div>
            );
          })}
        </div>
      )}
      </>}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Delivery">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Order ID *</label><input value={createForm.orderId} onChange={e => setCreateForm({ ...createForm, orderId: e.target.value })} className="input-field" placeholder="Order ID to deliver" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Delivery Address</label><input value={createForm.deliveryAddress} onChange={e => setCreateForm({ ...createForm, deliveryAddress: e.target.value })} className="input-field" placeholder="Street, city, notes..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={actionLoading || !createForm.orderId.trim()} className="btn-primary">{actionLoading ? 'Creating...' : 'Create Delivery'}</button>
            </div>
          </div>
        </Modal>
      )}

      {(detail || detailLoading) && (
        <Modal onClose={() => { if (!detailLoading) setDetail(null); }} title="Delivery Details">
          {detailLoading ? <LoadingSpinner message="Loading delivery..." /> : detail && (
            <div className="space-y-2 text-sm">
              <p><span className="font-medium text-gray-700">Order:</span> #{detail.orderNumber} ({detail.orderId})</p>
              <p><span className="font-medium text-gray-700">Status:</span> {detail.status}</p>
              <p><span className="font-medium text-gray-700">Address:</span> {detail.deliveryAddress || '—'}</p>
              <p><span className="font-medium text-gray-700">Driver:</span> {detail.driverName || detail.assignedDriverId || '—'}</p>
              <p><span className="font-medium text-gray-700">Assigned:</span> {detail.assignedAt ? new Date(detail.assignedAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Departed:</span> {detail.departedAt ? new Date(detail.departedAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Delivered:</span> {detail.deliveredAt ? new Date(detail.deliveredAt).toLocaleString() : '—'}</p>
              <p><span className="font-medium text-gray-700">Notes:</span> {detail.driverNotes || '—'}</p>
              <div className="flex justify-end pt-3"><button onClick={() => setDetail(null)} className="btn-secondary">Close</button></div>
            </div>
          )}
        </Modal>
      )}

      {/* Assign Driver Modal */}
      {assignModal && (
        <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={() => setAssignModal(null)}>
          <div ref={assignDialogRef} role="dialog" aria-modal="true" aria-labelledby="assign-driver-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 shadow-xl sm:max-w-sm sm:rounded-2xl sm:p-6" onClick={(e) => e.stopPropagation()}>
            <h3 id="assign-driver-title" className="text-lg font-semibold mb-4">Assign Driver — Order #{assignModal.orderNumber}</h3>
            <input placeholder="Staff member ID (driver)" value={driverId} onChange={(e) => setDriverId(e.target.value)} className="input mb-3" />
            <div className="flex justify-end gap-2">
              <button onClick={() => setAssignModal(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleAssignDriver} disabled={actionLoading || !driverId} className="btn-primary">
                {actionLoading ? 'Assigning...' : 'Assign'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
