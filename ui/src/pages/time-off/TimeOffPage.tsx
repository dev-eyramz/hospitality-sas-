import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Calendar, Plus, AlertCircle, CheckCircle, XCircle } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { timeOffApi, staffApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';

const statusBadge: Record<string, string> = {
  Pending: 'bg-amber-100 text-amber-800', Approved: 'bg-green-100 text-green-800',
  Rejected: 'bg-red-100 text-red-700', Cancelled: 'bg-gray-100 text-gray-700',
};

function formatDateOnly(value: string) {
  return new Date(`${value.slice(0, 10)}T00:00:00`).toLocaleDateString();
}

export function TimeOffPage() {
  const { user } = useAuth();
  const [venueId, setVenueId] = useState('');
  const { data: staff, loading, error, refresh } = useApi(
    () => venueId ? staffApi.list({ venueId }) : Promise.resolve([]),
    [venueId]
  );
  const { data: requests, refresh: refreshRequests } = useApi(
    () => timeOffApi.list(),
    []
  );

  const [showModal, setShowModal] = useState(false);
  const [form, setForm] = useState({ staffMemberId: '', startsAt: '', endsAt: '', reason: '' });
  const [submitting, setSubmitting] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [conflictCheck, setConflictCheck] = useState<{ conflicts: string[] } | null>(null);
  const [lastRequestId, setLastRequestId] = useState<string | null>(null);
  const [reviewRequest, setReviewRequest] = useState<{ id: string; staffName: string } | null>(null);
  const [reviewForm, setReviewForm] = useState({ approve: true, notes: '' });
  const [statusFilter, setStatusFilter] = useState('all');

  const handleRequest = async () => {
    if (!form.staffMemberId || !form.startsAt || !form.endsAt) return;
    setSubmitting(true);
    setFormError(null);
    try {
      const result = await timeOffApi.request({
        staffMemberId: form.staffMemberId,
        startsAt: form.startsAt,
        endsAt: form.endsAt,
        reason: form.reason || undefined,
      });
      setLastRequestId(result.id);
      setShowModal(false);
      setForm({ staffMemberId: '', startsAt: '', endsAt: '', reason: '' });
      setSuccessMsg('Time-off request submitted successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshRequests();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to submit request');
    } finally {
      setSubmitting(false);
    }
  };

  const handleCheckConflicts = async (requestId?: string) => {
    const id = requestId ?? lastRequestId;
    if (!id) return;
    try {
      const result = await timeOffApi.getConflicts(id);
      setConflictCheck({ conflicts: result?.conflictingAssignmentIds ?? [] });
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to check conflicts');
    }
  };

  const handleReview = async () => {
    if (!reviewRequest) return;
    if (!user?.staffMemberId) {
      setFormError('In User Access, link your account to your staff profile, then sign out and back in before reviewing time-off requests.');
      return;
    }
    setSubmitting(true);
    setFormError(null);
    try {
      await timeOffApi.review(
        reviewRequest.id,
        reviewForm.approve,
        reviewForm.notes || undefined
      );
      setReviewRequest(null);
      setReviewForm({ approve: true, notes: '' });
      setSuccessMsg(reviewForm.approve ? 'Request approved' : 'Request rejected');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshRequests();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to review request');
    } finally {
      setSubmitting(false);
    }
  };

  const handleCancelRequest = async (id: string) => {
    if (!await confirmAction('Cancel this time-off request?')) return;
    setFormError(null);
    try {
      await timeOffApi.cancel(id);
      setSuccessMsg('Request cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshRequests();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel request');
    }
  };

  const activeStaff = (staff ?? []).filter(s => s.employmentStatus === 'Active');
  const allRequests = requests ?? [];
  const filteredRequests = statusFilter === 'all' ? allRequests : allRequests.filter(r => r.status === statusFilter);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && (
        <div className="bg-green-50 border border-green-200 rounded-lg p-3 text-sm text-green-800 flex items-center justify-between">
          <span>{successMsg}</span>
          {lastRequestId && (
            <button onClick={() => void handleCheckConflicts(lastRequestId)} className="btn-secondary text-xs py-1 ml-3">Check Conflicts</button>
          )}
        </div>
      )}
      {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      <div className="flex justify-between items-center">
        <div>
          <h3 className="text-lg font-semibold">Time-Off Requests</h3>
          <p className="text-sm text-gray-500 mt-1">Submit and review time-off requests for staff</p>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Request Time Off</button>
      </div>

      {/* Request list */}
      {allRequests.length > 0 && (
        <div className="card overflow-hidden">
          <div className="p-4 border-b border-gray-100 flex items-center justify-between">
            <h4 className="font-semibold">All Requests ({allRequests.length})</h4>
            <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="input-field w-auto text-sm py-1.5">
              <option value="all">All Status</option>
              <option value="Pending">Pending</option>
              <option value="Approved">Approved</option>
              <option value="Rejected">Rejected</option>
            </select>
          </div>
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Period</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Reason</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {filteredRequests.map(req => {
                const staffMember = activeStaff.find(s => s.id === req.staffMemberId);
                return (
                  <tr key={req.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4 text-sm font-medium">{staffMember ? `${staffMember.firstName} ${staffMember.lastName}` : req.staffMemberId.slice(0, 8)}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{formatDateOnly(req.startsAt)} &mdash; {formatDateOnly(req.endsAt)}</td>
                    <td className="px-6 py-4 text-sm text-gray-500">{req.reason || '—'}</td>
                    <td className="px-6 py-4"><span className={`badge ${statusBadge[req.status] ?? 'bg-gray-100 text-gray-700'}`}>{req.status}</span></td>
                    <td className="px-6 py-4 text-right">
                      <div className="flex flex-wrap justify-end gap-2">
                        <button onClick={() => void handleCheckConflicts(req.id)} className="btn-ghost text-xs py-1.5">
                          Conflicts
                        </button>
                        {req.status === 'Pending' && (user?.role === 'Owner' || user?.role === 'Manager') && (
                          <button onClick={() => { setReviewRequest({ id: req.id, staffName: staffMember ? `${staffMember.firstName} ${staffMember.lastName}` : 'Unknown' }); setReviewForm({ approve: true, notes: '' }); setFormError(null); }} className="btn-secondary text-xs py-1.5">
                            Review
                          </button>
                        )}
                        {req.status !== 'Cancelled' && (
                          <button onClick={() => handleCancelRequest(req.id)} className="btn-ghost text-xs py-1.5 text-red-600">
                            Cancel
                          </button>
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

      {/* Staff quick actions */}
      <div className="card">
        <div className="p-6 border-b border-gray-100">
          <h3 className="text-lg font-semibold">Active Staff ({activeStaff.length})</h3>
        </div>
        {activeStaff.length === 0 ? (
          <EmptyState title="No active staff" description="Add staff members first" />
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
                  <Calendar size={12} className="mr-1" /> Request
                </button>
              </div>
            ))}
          </div>
        )}
      </div>
      </>}

      {/* Conflict check result */}
      {conflictCheck && (
        <div className="card p-6">
          <div className="flex items-center gap-3 mb-3">
            <AlertCircle size={18} className="text-amber-600" />
            <h4 className="font-medium">Conflict Check Results</h4>
          </div>
          {conflictCheck.conflicts.length === 0 ? (
            <p className="text-sm text-green-700 bg-green-50 p-3 rounded-lg">No scheduling conflicts found</p>
          ) : (
            <div className="space-y-2">
              <p className="text-sm text-amber-700">{conflictCheck.conflicts.length} conflicting shift assignment(s):</p>
              {conflictCheck.conflicts.map(id => (
                <div key={id} className="text-sm bg-amber-50 p-2 rounded-lg font-mono">{id}</div>
              ))}
            </div>
          )}
          <button onClick={() => setConflictCheck(null)} className="btn-ghost text-xs mt-3">Dismiss</button>
        </div>
      )}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Request Time Off">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Staff Member</label>
              <select value={form.staffMemberId} onChange={e => setForm({ ...form, staffMemberId: e.target.value })} className="input-field">
                <option value="">Select staff member...</option>
                {activeStaff.map(s => (<option key={s.id} value={s.id}>{s.firstName} {s.lastName}</option>))}
              </select>
            </div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Start Date</label><input type="date" value={form.startsAt} onChange={e => setForm({ ...form, startsAt: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">End Date</label><input type="date" value={form.endsAt} onChange={e => setForm({ ...form, endsAt: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reason (optional)</label><textarea value={form.reason} onChange={e => setForm({ ...form, reason: e.target.value })} className="input-field" rows={2} placeholder="e.g. Family event, vacation..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleRequest} disabled={submitting || !form.staffMemberId || !form.startsAt || !form.endsAt} className="btn-primary">{submitting ? 'Submitting...' : 'Submit Request'}</button>
            </div>
          </div>
        </Modal>
      )}

      {reviewRequest && (
        <Modal onClose={() => setReviewRequest(null)} title={`Review Request — ${reviewRequest.staffName}`}>
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="flex gap-4">
              <button onClick={() => setReviewForm({ ...reviewForm, approve: true })} className={`flex-1 py-3 rounded-lg border-2 flex items-center justify-center gap-2 transition-colors ${reviewForm.approve ? 'border-green-500 bg-green-50 text-green-700' : 'border-gray-200 text-gray-500'}`}>
                <CheckCircle size={18} /> Approve
              </button>
              <button onClick={() => setReviewForm({ ...reviewForm, approve: false })} className={`flex-1 py-3 rounded-lg border-2 flex items-center justify-center gap-2 transition-colors ${!reviewForm.approve ? 'border-red-500 bg-red-50 text-red-700' : 'border-gray-200 text-gray-500'}`}>
                <XCircle size={18} /> Reject
              </button>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes (optional)</label><textarea value={reviewForm.notes} onChange={e => setReviewForm({ ...reviewForm, notes: e.target.value })} className="input-field" rows={2} placeholder="Add notes..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setReviewRequest(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleReview} disabled={submitting} className={`btn-primary ${!reviewForm.approve ? 'bg-red-600 hover:bg-red-700' : ''}`}>{submitting ? 'Processing...' : reviewForm.approve ? 'Approve' : 'Reject'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
