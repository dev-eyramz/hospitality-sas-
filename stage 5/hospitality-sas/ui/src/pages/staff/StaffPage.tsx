import { useState } from 'react';
import { Plus, Search, Edit2, UserX } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { staffApi, type StaffMemberDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';

const statusBadge: Record<string, string> = {
  Active: 'bg-green-100 text-green-800',
  OnLeave: 'bg-amber-100 text-amber-800',
  Terminated: 'bg-red-100 text-red-700',
};

export function StaffPage() {
  const { data: staff, loading, error, refresh } = useApi(() => staffApi.list());
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('all');
  const [showModal, setShowModal] = useState(false);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [newStaff, setNewStaff] = useState({ firstName: '', lastName: '', email: '', employmentType: 'FullTime' });
  const [editMember, setEditMember] = useState<StaffMemberDto | null>(null);
  const [editForm, setEditForm] = useState({ firstName: '', lastName: '', email: '', employmentType: '' });
  const [saving, setSaving] = useState(false);
  const [terminateMember, setTerminateMember] = useState<StaffMemberDto | null>(null);
  const [terminateForm, setTerminateForm] = useState({ terminationDate: '', reason: '' });

  const filtered = (staff ?? []).filter(s => {
    const matchesSearch = `${s.firstName} ${s.lastName} ${s.email ?? ''}`.toLowerCase().includes(search.toLowerCase());
    const matchesStatus = statusFilter === 'all' || s.employmentStatus === statusFilter;
    return matchesSearch && matchesStatus;
  });

  const handleCreate = async () => {
    if (!newStaff.firstName.trim() || !newStaff.lastName.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await staffApi.create({
        venueId: '00000000-0000-0000-0000-000000000000',
        staffRoleId: '00000000-0000-0000-0000-000000000000',
        firstName: newStaff.firstName,
        lastName: newStaff.lastName,
        email: newStaff.email || undefined,
        employmentType: newStaff.employmentType,
      });
      setShowModal(false);
      setNewStaff({ firstName: '', lastName: '', email: '', employmentType: 'FullTime' });
      setSuccessMsg('Staff member added');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create staff member');
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editMember || !editForm.firstName.trim() || !editForm.lastName.trim()) return;
    setSaving(true);
    setFormError(null);
    try {
      await staffApi.update(editMember.id, {
        firstName: editForm.firstName,
        lastName: editForm.lastName,
        email: editForm.email || undefined,
        employmentType: editForm.employmentType,
      });
      setEditMember(null);
      setSuccessMsg('Staff member updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update staff member');
    } finally {
      setSaving(false);
    }
  };

  const handleTerminate = async () => {
    if (!terminateMember || !terminateForm.terminationDate || !terminateForm.reason.trim()) return;
    setSaving(true);
    setFormError(null);
    try {
      await staffApi.terminate(terminateMember.id, {
        terminationDate: terminateForm.terminationDate,
        reason: terminateForm.reason,
      });
      setTerminateMember(null);
      setTerminateForm({ terminationDate: '', reason: '' });
      setSuccessMsg('Staff member terminated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to terminate staff member');
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading staff..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex items-center gap-3 flex-1">
          <div className="relative flex-1 max-w-sm">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search staff..." className="input-field pl-10" />
          </div>
          <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="input-field w-auto">
            <option value="all">All Status</option>
            <option value="Active">Active</option>
            <option value="OnLeave">On Leave</option>
            <option value="Terminated">Terminated</option>
          </select>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Staff</button>
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {filtered.length === 0 ? (
        <EmptyState title="No staff members found" description={search || statusFilter !== 'all' ? 'Try adjusting your filters' : 'Add your first staff member'} />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead>
              <tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Name</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Email</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Type</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Status</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Hire Date</th>
                <th className="px-6 py-3"></th>
              </tr>
            </thead>
            <tbody className="divide-y divide-gray-100">
              {filtered.map(s => (
                <tr key={s.id} className="hover:bg-gray-50 transition-colors">
                  <td className="px-6 py-4">
                    <div className="flex items-center gap-3">
                      <div className="w-9 h-9 bg-brand-100 rounded-full flex items-center justify-center text-sm font-medium text-brand-700">
                        {s.firstName[0]}{s.lastName[0]}
                      </div>
                      <div>
                        <p className="font-medium text-gray-900">{s.firstName} {s.lastName}</p>
                      </div>
                    </div>
                  </td>
                  <td className="px-6 py-4 text-sm text-gray-500">{s.email || 'No email'}</td>
                  <td className="px-6 py-4 text-sm text-gray-700">{s.employmentType}</td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[s.employmentStatus] ?? 'bg-gray-100 text-gray-700'}`}>{s.employmentStatus}</span></td>
                  <td className="px-6 py-4 text-sm text-gray-500">{s.hireDate ? new Date(s.hireDate).toLocaleDateString() : '—'}</td>
                  <td className="px-6 py-4 flex gap-1">
                    <button onClick={() => { setEditMember(s); setEditForm({ firstName: s.firstName, lastName: s.lastName, email: s.email ?? '', employmentType: s.employmentType }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-1"><Edit2 size={12} /> Edit</button>
                    {s.employmentStatus === 'Active' && (
                      <button onClick={() => { setTerminateMember(s); setTerminateForm({ terminationDate: '', reason: '' }); setFormError(null); }} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1"><UserX size={12} /> Terminate</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Staff Member">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">First Name</label><input value={newStaff.firstName} onChange={e => setNewStaff({ ...newStaff, firstName: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Last Name</label><input value={newStaff.lastName} onChange={e => setNewStaff({ ...newStaff, lastName: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Email</label><input type="email" value={newStaff.email} onChange={e => setNewStaff({ ...newStaff, email: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Employment Type</label>
              <select value={newStaff.employmentType} onChange={e => setNewStaff({ ...newStaff, employmentType: e.target.value })} className="input-field">
                <option>FullTime</option><option>PartTime</option><option>Seasonal</option><option>Contractor</option>
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Adding...' : 'Add Staff Member'}</button>
            </div>
          </div>
        </Modal>
      )}

      {editMember && (
        <Modal onClose={() => setEditMember(null)} title="Edit Staff Member">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">First Name</label><input value={editForm.firstName} onChange={e => setEditForm({ ...editForm, firstName: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Last Name</label><input value={editForm.lastName} onChange={e => setEditForm({ ...editForm, lastName: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Email</label><input type="email" value={editForm.email} onChange={e => setEditForm({ ...editForm, email: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Employment Type</label>
              <select value={editForm.employmentType} onChange={e => setEditForm({ ...editForm, employmentType: e.target.value })} className="input-field">
                <option>FullTime</option><option>PartTime</option><option>Seasonal</option><option>Contractor</option>
              </select>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setEditMember(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleEdit} disabled={saving || !editForm.firstName.trim() || !editForm.lastName.trim()} className="btn-primary">{saving ? 'Saving...' : 'Save Changes'}</button>
            </div>
          </div>
        </Modal>
      )}

      {terminateMember && (
        <Modal onClose={() => setTerminateMember(null)} title={`Terminate — ${terminateMember.firstName} ${terminateMember.lastName}`}>
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">
              This will set the staff member's status to Terminated. They will no longer be able to be assigned shifts or clock in.
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Termination Date</label><input type="date" value={terminateForm.terminationDate} onChange={e => setTerminateForm({ ...terminateForm, terminationDate: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reason</label><textarea value={terminateForm.reason} onChange={e => setTerminateForm({ ...terminateForm, reason: e.target.value })} className="input-field" rows={2} placeholder="Reason for termination..." /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setTerminateMember(null)} className="btn-secondary">Cancel</button>
              <button onClick={handleTerminate} disabled={saving || !terminateForm.terminationDate || !terminateForm.reason.trim()} className="btn-primary bg-red-600 hover:bg-red-700">{saving ? 'Processing...' : 'Confirm Termination'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
