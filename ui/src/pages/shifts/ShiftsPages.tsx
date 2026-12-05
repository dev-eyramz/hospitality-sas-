import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Clock, Plus, ArrowLeftRight, X, CheckCircle, XCircle, UserCheck, Trash2 } from 'lucide-react';
import { Link } from 'react-router-dom';
import { Modal } from '../venues/VenuesPage';
import { operationalShiftsApi, shiftAssignmentsApi, shiftSwapsApi, staffApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';

const assignmentStatusBadge: Record<string, string> = {
  Scheduled: 'bg-blue-100 text-blue-800', Confirmed: 'bg-indigo-100 text-indigo-800', Completed: 'bg-green-100 text-green-800',
  Cancelled: 'bg-red-100 text-red-700', NoShow: 'bg-amber-100 text-amber-800',
};
const swapStatusBadge: Record<string, string> = {
  PendingPeer: 'bg-amber-100 text-amber-800', PendingManager: 'bg-blue-100 text-blue-800',
  Approved: 'bg-green-100 text-green-800', Rejected: 'bg-red-100 text-red-700',
  Cancelled: 'bg-gray-100 text-gray-700', Completed: 'bg-gray-100 text-gray-600',
};

export function ShiftsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: staff, loading: staffLoading, error: staffError, refresh: refreshStaff } = useApi(
    () => staffApi.list({ venueId }),
    [venueId],
    !!venueId
  );
  const { data: assignments, loading: assignmentsLoading, error: assignmentsError, refresh: refreshAssignments } = useApi(
    () => shiftAssignmentsApi.list({ venueId: venueId || undefined }),
    [venueId],
    !!venueId
  );
  const { data: shiftTemplates, loading: shiftsLoading, error: shiftsError, refresh: refreshShifts } = useApi(
    () => venueId ? operationalShiftsApi.list({ venueId }) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const loading = staffLoading || assignmentsLoading || shiftsLoading;
  const error = staffError || assignmentsError || shiftsError;
  const refresh = () => Promise.all([refreshStaff(), refreshAssignments(), refreshShifts()]);
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );

  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ staffMemberId: '', shiftId: '' });
  const [assigning, setAssigning] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const handleAssign = async () => {
    if (!form.staffMemberId || !form.shiftId) return;
    setAssigning(true);
    setFormError(null);
    try {
      const result = await shiftAssignmentsApi.create({ shiftId: form.shiftId, staffMemberId: form.staffMemberId });
      setShowModal(false);
      setForm({ staffMemberId: '', shiftId: '' });
      setSuccessMsg(result?.overtimeWarning ? 'Shift assigned (warning: overtime detected)' : 'Shift assigned successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
      refreshAssignments();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to assign shift');
    } finally {
      setAssigning(false);
    }
  };

  const handleCancel = async (id: string) => {
    if (!await confirmAction('Cancel this shift assignment?')) return;
    try {
      await shiftAssignmentsApi.cancel(id);
      setSuccessMsg('Assignment cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshAssignments();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel assignment');
    }
  };

  const handleUpdateAssignmentStatus = async (id: string, status: string) => {
    try {
      await shiftAssignmentsApi.update(id, status);
      setSuccessMsg(`Assignment marked ${status}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshAssignments();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update assignment status');
    }
  };

  if (!venueId) return <div className="space-y-6">{venueSelector}<p className="text-sm text-gray-500">Select a venue to view shifts. <Link className="text-brand-600 hover:underline" to="/scheduling/templates">Manage shift templates</Link></p></div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading staff..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const activeStaff = (staff ?? []).filter(s => s.employmentStatus === 'Active');
  const allAssignments = assignments ?? [];

  return (
    <div className="space-y-6">
      {venueSelector}

      {successMsg && <div className="bg-green-50 border border-green-200 rounded-lg p-3 text-sm text-green-800">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}

      <div className="flex justify-between items-center">
        <div>
          <h3 className="text-lg font-semibold">Shift Assignments</h3>
          <p className="text-sm text-gray-500 mt-1">Assign staff members to operational shifts</p>
        </div>
        <div className="flex items-center gap-3">
          <Link className="text-sm text-brand-600 hover:underline" to="/scheduling/templates">Manage templates</Link>
          <button onClick={() => setShowModal(true)} disabled={!shiftTemplates?.length} className="btn-primary disabled:opacity-50"><Plus size={18} className="mr-2" /> Assign Shift</button>
        </div>
      </div>
      {shiftTemplates?.length === 0 && <p className="rounded-lg bg-amber-50 p-3 text-sm text-amber-800">Create a shift template before assigning staff.</p>}

      {/* Assignment list */}
      {allAssignments.length > 0 && (
        <div className="card overflow-hidden">
          <div className="p-6 border-b border-gray-100">
            <h4 className="font-semibold">Current Assignments ({allAssignments.length})</h4>
          </div>
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Shift</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Date/Time</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {allAssignments.map(a => {
                const staffMember = activeStaff.find(s => s.id === a.staffMemberId);
                return (
                  <tr key={a.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4 text-sm font-medium">{a.label || 'Shift unavailable'}</td>
                    <td className="px-6 py-4 text-sm">{staffMember ? `${staffMember.firstName} ${staffMember.lastName}` : 'Staff profile unavailable'}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{new Date(a.startsAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                    <td className="px-6 py-4"><span className={`badge ${assignmentStatusBadge[a.status] ?? 'bg-gray-100 text-gray-700'}`}>{a.status}</span></td>
                    <td className="px-6 py-4 text-right">
                      <div className="flex flex-wrap justify-end gap-1">
                        {a.status === 'Scheduled' && (
                          <>
                            <button onClick={() => handleUpdateAssignmentStatus(a.id, 'Completed')} className="btn-ghost text-xs py-1.5 text-green-700">Complete</button>
                            <button onClick={() => handleUpdateAssignmentStatus(a.id, 'NoShow')} className="btn-ghost text-xs py-1.5 text-amber-700">No-show</button>
                            <button onClick={() => handleCancel(a.id)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><X size={12} /> Cancel</button>
                          </>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {/* Staff roster */}
      <div className="card">
        <div className="p-6 border-b border-gray-100">
          <h3 className="text-lg font-semibold">Active Staff ({activeStaff.length})</h3>
        </div>
        {activeStaff.length === 0 ? (
          <EmptyState title="No active staff" description="Add staff members first to assign shifts" />
        ) : (
          <div className="divide-y divide-gray-100">
            {activeStaff.map(s => (
              <div key={s.id} className="p-4 flex items-center justify-between hover:bg-gray-50">
                <div className="flex items-center gap-3">
                  <div className="w-9 h-9 bg-brand-100 rounded-full flex items-center justify-center text-sm font-medium text-brand-700">
                    {s.firstName[0]}{s.lastName[0]}
                  </div>
                  <div>
                    <p className="font-medium text-gray-900">{s.firstName} {s.lastName}</p>
                    <p className="text-sm text-gray-500">{s.employmentType}</p>
                  </div>
                </div>
                <button onClick={() => { setForm({ ...form, staffMemberId: s.id }); setShowModal(true); }} className="btn-secondary text-xs py-1.5">
                  <Clock size={12} className="mr-1" /> Assign
                </button>
              </div>
            ))}
          </div>
        )}
      </div>

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Assign Shift">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Staff Member</label>
              <select value={form.staffMemberId} onChange={e => setForm({ ...form, staffMemberId: e.target.value })} className="input-field">
                <option value="">Select staff member...</option>
                {activeStaff.map(s => (<option key={s.id} value={s.id}>{s.firstName} {s.lastName}</option>))}
              </select>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Shift Template</label>
              <select value={form.shiftId} onChange={e => setForm({ ...form, shiftId: e.target.value })} className="input-field">
                <option value="">Select a shift...</option>
                {(shiftTemplates ?? []).map(shift => <option key={shift.id} value={shift.id}>{shift.label} — {new Date(shift.startsAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</option>)}
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleAssign} disabled={assigning || !form.staffMemberId || !form.shiftId} className="btn-primary">{assigning ? 'Assigning...' : 'Assign Shift'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}

export function ShiftSwapsPage() {
  const { user } = useAuth();
  const [venueId, setVenueId] = useState('');
  const { data: staff, loading: staffLoading, error: staffError, refresh: refreshStaff } = useApi(
    () => staffApi.list({ venueId }),
    [venueId],
    !!venueId
  );
  const { data: assignments, loading: assignmentsLoading, error: assignmentsError, refresh: refreshAssignments } = useApi(
    () => shiftAssignmentsApi.list({ venueId, from: new Date().toISOString(), pageSize: 100 }),
    [venueId],
    !!venueId
  );
  const { data: swaps, refresh: refreshSwaps } = useApi(
    () => shiftSwapsApi.list(),
    []
  );
  const loading = staffLoading || assignmentsLoading;
  const error = staffError || assignmentsError;
  const refresh = () => Promise.all([refreshStaff(), refreshAssignments()]);

  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ shiftAssignmentId: '', requestingStaffId: '', targetStaffId: '' });
  const [requesting, setRequesting] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [rejectSwap, setRejectSwap] = useState<{ id: string } | null>(null);
  const [rejectNotes, setRejectNotes] = useState('');

  const requireManagerStaffId = () => {
    if (!user?.staffMemberId) {
      setFormError('Your account must be linked to a staff member profile before taking this manager action.');
      return null;
    }
    return user.staffMemberId;
  };

  const handleRequest = async () => {
    if (!form.shiftAssignmentId || !form.requestingStaffId) return;
    setRequesting(true);
    setFormError(null);
    try {
      await shiftSwapsApi.initiate(form.shiftAssignmentId, form.requestingStaffId, form.targetStaffId || undefined);
      setShowModal(false);
      setForm({ shiftAssignmentId: '', requestingStaffId: '', targetStaffId: '' });
      setSuccessMsg('Swap request submitted successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to request swap');
    } finally {
      setRequesting(false);
    }
  };

  const handleCancel = async (swapId: string) => {
    if (!await confirmAction('Cancel this swap request?')) return;
    try {
      await shiftSwapsApi.cancel(swapId);
      setSuccessMsg('Swap cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel swap');
    }
  };

  const handlePeerAccept = async (swapId: string, acceptingStaffId: string) => {
    if (!acceptingStaffId) {
      setFormError('A staff member profile is required to accept a swap.');
      return;
    }
    try {
      await shiftSwapsApi.peerAccept(swapId, acceptingStaffId);
      setSuccessMsg('Swap accepted by peer');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to accept swap');
    }
  };

  const handleApprove = async (swapId: string) => {
    const managerId = requireManagerStaffId();
    if (!managerId) return;
    try {
      await shiftSwapsApi.approve(swapId, managerId);
      setSuccessMsg('Swap approved');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to approve swap');
    }
  };

  const handleReject = async () => {
    if (!rejectSwap) return;
    const managerId = requireManagerStaffId();
    if (!managerId) return;
    try {
      await shiftSwapsApi.reject(rejectSwap.id, managerId, rejectNotes || undefined);
      setRejectSwap(null);
      setRejectNotes('');
      setSuccessMsg('Swap rejected');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to reject swap');
    }
  };

  const handleDelete = async (swapId: string) => {
    if (!await confirmAction('Delete this swap request? This cannot be undone.')) return;
    try {
      await shiftSwapsApi.delete(swapId);
      setSuccessMsg('Swap deleted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSwaps();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to delete swap');
    }
  };

  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading..." /></div>;
  if (error) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const activeStaff = (staff ?? []).filter(s => s.employmentStatus === 'Active');
  const now = Date.now();
  const eligibleAssignments = (assignments ?? []).filter(assignment =>
    (assignment.status === 'Scheduled' || assignment.status === 'Confirmed')
    && new Date(assignment.startsAt).getTime() > now
    && activeStaff.some(member => member.id === assignment.staffMemberId)
  );
  const allSwaps = swaps ?? [];
  const selectedRequester = activeStaff.find(member => member.id === form.requestingStaffId);

  return (
    <div className="space-y-6">
      {venueSelector}

      {successMsg && <div className="bg-green-50 border border-green-200 rounded-lg p-3 text-sm text-green-800">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}

      <div className="flex justify-between items-center">
        <div>
          <h3 className="text-lg font-semibold">Shift Swap Requests</h3>
          <p className="text-sm text-gray-500 mt-1">Request or approve shift swaps between staff members</p>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><ArrowLeftRight size={18} className="mr-2" /> Request Swap</button>
      </div>

      {/* Swap list */}
      {allSwaps.length > 0 && (
        <div className="card overflow-hidden">
          <div className="p-6 border-b border-gray-100">
            <h4 className="font-semibold">All Swap Requests ({allSwaps.length})</h4>
          </div>
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Requester</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Target</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Shift</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Created</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {allSwaps.map(swap => {
                const requester = activeStaff.find(s => s.id === swap.requestingStaffId);
                const target = activeStaff.find(s => s.id === swap.targetStaffId);
                const assignment = (assignments ?? []).find(item => item.id === swap.shiftAssignmentId);
                return (
                  <tr key={swap.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4 text-sm">
                      <div className="font-medium">{requester ? `${requester.firstName} ${requester.lastName}` : 'Staff profile unavailable'}</div>
                    </td>
                    <td className="px-6 py-4 text-sm">{swap.targetStaffId === null ? 'Any staff' : target ? `${target.firstName} ${target.lastName}` : 'Staff profile unavailable'}</td>
                    <td className="px-6 py-4 text-sm">
                      {assignment
                        ? `${assignment.label || 'Shift'} · ${new Date(assignment.startsAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}`
                        : 'Shift details unavailable'}
                    </td>
                    <td className="px-6 py-4"><span className={`badge ${swapStatusBadge[swap.status] ?? 'bg-gray-100 text-gray-700'}`}>{swap.status}</span></td>
                    <td className="px-6 py-4 text-sm text-gray-500">{new Date(swap.createdAt).toLocaleDateString()}</td>
                    <td className="px-6 py-4">
                      <div className="flex flex-wrap justify-end gap-1">
                        {swap.status === 'PendingPeer' && user?.staffMemberId && (swap.targetStaffId === null || swap.targetStaffId === user.staffMemberId) && (
                          <button onClick={() => handlePeerAccept(swap.id, user.staffMemberId!)} className="btn-ghost text-xs py-1.5 text-blue-700 flex items-center gap-1"><UserCheck size={12} /> Accept as me</button>
                        )}
                        {(swap.status === 'PendingPeer' || swap.status === 'PendingManager') && (
                          <button onClick={() => handleCancel(swap.id)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><X size={12} /> Cancel</button>
                        )}
                        {swap.status === 'PendingManager' && (user?.role === 'Owner' || user?.role === 'Manager') && (
                          <>
                            <button onClick={() => handleApprove(swap.id)} className="btn-ghost text-xs py-1.5 text-green-600 flex items-center gap-1"><CheckCircle size={12} /> Approve</button>
                            <button onClick={() => { setRejectSwap({ id: swap.id }); setRejectNotes(''); setFormError(null); }} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><XCircle size={12} /> Reject</button>
                          </>
                        )}
                        {(user?.role === 'Owner' || user?.role === 'Manager') && (
                          <button onClick={() => handleDelete(swap.id)} className="btn-ghost text-xs py-1.5 text-gray-600 flex items-center gap-1"><Trash2 size={12} /> Delete</button>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {/* Swap workflow info */}
      <div className="card p-6">
        <h4 className="text-sm font-semibold text-gray-700 mb-3">Swap Workflow</h4>
        <div className="flex items-center gap-4 text-sm text-gray-500">
          <div className="flex items-center gap-2">
            <div className="w-6 h-6 bg-amber-100 rounded-full flex items-center justify-center text-xs font-bold text-amber-700">1</div>
            <span>Request Swap</span>
          </div>
          <div className="text-gray-300">&rarr;</div>
          <div className="flex items-center gap-2">
            <div className="w-6 h-6 bg-blue-100 rounded-full flex items-center justify-center text-xs font-bold text-blue-700">2</div>
            <span>Peer Accepts</span>
          </div>
          <div className="text-gray-300">&rarr;</div>
          <div className="flex items-center gap-2">
            <div className="w-6 h-6 bg-green-100 rounded-full flex items-center justify-center text-xs font-bold text-green-700">3</div>
            <span>Manager Approves</span>
          </div>
        </div>
      </div>

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Request Shift Swap">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Scheduled Shift</label>
              <select
                value={form.shiftAssignmentId}
                onChange={event => {
                  const assignment = eligibleAssignments.find(item => item.id === event.target.value);
                  setForm(current => ({
                    ...current,
                    shiftAssignmentId: assignment?.id ?? '',
                    requestingStaffId: assignment?.staffMemberId ?? '',
                    targetStaffId: assignment?.staffMemberId === current.targetStaffId ? '' : current.targetStaffId,
                  }));
                }}
                className="input-field"
                disabled={eligibleAssignments.length === 0}
              >
                <option value="">Select a scheduled shift...</option>
                {eligibleAssignments.map(assignment => {
                  const member = activeStaff.find(item => item.id === assignment.staffMemberId);
                  const date = new Date(assignment.startsAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
                  return (
                    <option key={assignment.id} value={assignment.id}>
                      {assignment.label || 'Shift'} — {member ? `${member.firstName} ${member.lastName}` : 'Staff'} · {date}
                    </option>
                  );
                })}
              </select>
              {eligibleAssignments.length === 0 && <p className="mt-1 text-sm text-gray-500">No upcoming scheduled or confirmed shifts with active staff are available to swap.</p>}
            </div>
            <div>
              <span className="block text-sm font-medium text-gray-700 mb-1.5">Requesting Staff</span>
              <p className="text-sm text-gray-700">{selectedRequester ? `${selectedRequester.firstName} ${selectedRequester.lastName}` : 'Choose a scheduled shift first.'}</p>
            </div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Target Staff (optional)</label>
              <select value={form.targetStaffId} onChange={e => setForm({ ...form, targetStaffId: e.target.value })} className="input-field">
                <option value="">Any available staff</option>
                {activeStaff.filter(s => s.id !== form.requestingStaffId).map(s => (<option key={s.id} value={s.id}>{s.firstName} {s.lastName}</option>))}
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleRequest} disabled={requesting || !form.shiftAssignmentId || !form.requestingStaffId} className="btn-primary">{requesting ? 'Submitting...' : 'Submit Request'}</button>
            </div>
          </div>
        </Modal>
      )}

      {rejectSwap && (
        <Modal onClose={() => setRejectSwap(null)} title="Reject Swap">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Manager Notes (optional)</label><textarea value={rejectNotes} onChange={e => setRejectNotes(e.target.value)} className="input-field" rows={3} placeholder="Reason for rejection..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setRejectSwap(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleReject} className="btn-primary bg-red-600 hover:bg-red-700">Confirm Reject</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
