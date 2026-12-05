import { useEffect, useState } from 'react';
import { Plus, Search, Edit2, UserX, Eye, DollarSign, RotateCcw, Upload } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { authApi, staffApi, userAccessApi, venuesApi, type StaffMemberDto, type StaffMemberDetailDto, type VenueDto, type CompensationRecord } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { useAuth } from '../../hooks/useAuth';

const statusBadge: Record<string, string> = {
  Active: 'bg-green-100 text-green-800',
  OnLeave: 'bg-amber-100 text-amber-800',
  Terminated: 'bg-red-100 text-red-700',
};

const createEmptyStaffForm = (venueId = '') => ({
  venueId,
  firstName: '',
  lastName: '',
  email: '',
  employmentType: 'FullTime',
  positionTitle: '',
  operationalRoleIds: [] as string[],
  accountJobRoleKey: 'GeneralStaff',
  accountMode: 'invite' as 'manual' | 'invite',
  initialPassword: '',
});

export function StaffPage() {
  const { user } = useAuth();
  const canAssignJobRoles = user?.role === 'Owner';
  const { data: staff, loading, error, refresh } = useApi(() => staffApi.list());
  const { data: venues, loading: venuesLoading, error: venuesError } = useApi(() => venuesApi.list());
  const { data: operationalRoles, loading: operationalRolesLoading, error: operationalRolesError, refresh: refreshOperationalRoles } =
    useApi(() => staffApi.operationalRoles());
  const { data: jobRoles, loading: jobRolesLoading, error: jobRolesError } =
    useApi(() => userAccessApi.roles(), [], canAssignJobRoles);
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('all');
  const [showModal, setShowModal] = useState(false);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [newStaff, setNewStaff] = useState(createEmptyStaffForm);
  const [editMember, setEditMember] = useState<StaffMemberDto | null>(null);
  const [editForm, setEditForm] = useState({
    firstName: '', lastName: '', email: '', employmentType: '', positionTitle: '', operationalRoleIds: [] as string[],
  });
  const [customRoleName, setCustomRoleName] = useState('');
  const [creatingRole, setCreatingRole] = useState(false);
  const [saving, setSaving] = useState(false);
  const [terminateMember, setTerminateMember] = useState<StaffMemberDto | null>(null);
  const [terminateForm, setTerminateForm] = useState({ terminationDate: '', reason: '' });

  const [detailId, setDetailId] = useState<string | null>(null);
  const [detail, setDetail] = useState<StaffMemberDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [compHistory, setCompHistory] = useState<CompensationRecord[]>([]);
  const [compLoading, setCompLoading] = useState(false);
  const [compError, setCompError] = useState<string | null>(null);
  const [compForm, setCompForm] = useState({ payType: 'Hourly' as 'Hourly' | 'Salary', hourlyRate: '', annualSalary: '', effectiveFrom: new Date().toISOString().slice(0, 10) });
  const [rehireDate, setRehireDate] = useState(new Date().toISOString().slice(0, 10));
  const [photoFile, setPhotoFile] = useState<File | null>(null);
  const [detailSaving, setDetailSaving] = useState(false);

  useEffect(() => {
    setNewStaff(current => ({
      ...current,
      venueId: current.venueId || venues?.[0]?.id || '',
    }));
  }, [venues]);

  const filtered = (staff ?? []).filter(s => {
    const matchesSearch = `${s.firstName} ${s.lastName} ${s.email ?? ''}`.toLowerCase().includes(search.toLowerCase());
    const matchesStatus = statusFilter === 'all' || s.employmentStatus === statusFilter;
    return matchesSearch && matchesStatus;
  });

  const flash = (msg: string) => { setSuccessMsg(msg); setTimeout(() => setSuccessMsg(null), 3000); };

  const loadDetail = async (id: string) => {
    setDetailLoading(true); setDetailError(null); setCompError(null);
    try {
      const d = await staffApi.get(id);
      setDetail(d);
      setCompLoading(true);
      try {
        const h = await staffApi.getCompensationHistory(id);
        setCompHistory(h ?? []);
      } catch (e) {
        setCompHistory([]);
        setCompError(e instanceof Error ? e.message : 'Failed to load compensation history');
      } finally {
        setCompLoading(false);
      }
    } catch (e) {
      setDetailError(e instanceof Error ? e.message : 'Failed to load staff details');
    } finally {
      setDetailLoading(false);
    }
  };

  useEffect(() => { if (detailId) void loadDetail(detailId); else { setDetail(null); setCompHistory([]); setCompError(null); setDetailError(null); } }, [detailId]);

  const handleCreate = async () => {
    if (!newStaff.firstName.trim() || !newStaff.lastName.trim()) return;
    if (!newStaff.venueId) {
      setFormError('Choose a venue before adding this member.');
      return;
    }
    if (!newStaff.email.trim()) {
      setFormError('An email address is required to create the staff login.');
      return;
    }
    if (newStaff.accountMode === 'manual' && newStaff.initialPassword.length < 12) {
      setFormError('The initial password must be at least 12 characters.');
      return;
    }
    if (newStaff.accountMode === 'manual' && canAssignJobRoles && !newStaff.accountJobRoleKey) {
      setFormError('Choose the application permission role for this account.');
      return;
    }
    setCreating(true);
    setFormError(null);
    try {
      const createdStaff = await staffApi.create({
        venueId: newStaff.venueId,
        positionTitle: newStaff.positionTitle.trim() || undefined,
        operationalRoleIds: newStaff.operationalRoleIds,
        firstName: newStaff.firstName,
        lastName: newStaff.lastName,
        email: newStaff.email.trim(),
        employmentType: newStaff.employmentType,
      });
      try {
        if (newStaff.accountMode === 'manual') {
          await authApi.createManualUser({
            email: newStaff.email.trim(),
            password: newStaff.initialPassword,
            staffMemberId: createdStaff.id,
            jobRoles: [newStaff.accountJobRoleKey],
          });
        } else {
          const invitedUser = await authApi.inviteUser(newStaff.email.trim(), createdStaff.id);
          if (canAssignJobRoles && !jobRolesError) await authApi.updateJobRoles(invitedUser.id, [newStaff.accountJobRoleKey]);
        }
      } catch (accountError) {
        setShowModal(false);
        setNewStaff(createEmptyStaffForm(venues?.[0]?.id ?? ''));
        setFormError(
          `Staff member was added, but login setup failed: ${accountError instanceof Error ? accountError.message : 'Please finish setup from User Access.'}`
        );
        refresh();
        return;
      }
      setShowModal(false);
      setNewStaff(createEmptyStaffForm(venues?.[0]?.id ?? ''));
      flash(newStaff.accountMode === 'manual'
        ? 'Staff member and login created'
        : 'Staff member added and invitation sent');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create staff member');
    } finally {
      setCreating(false);
    }
  };

  const createOperationalRole = async () => {
    if (!customRoleName.trim()) return;
    setCreatingRole(true);
    setFormError(null);
    try {
      const role = await staffApi.createOperationalRole(customRoleName.trim());
      setNewStaff(current => ({
        ...current,
        operationalRoleIds: [...new Set([...current.operationalRoleIds, role.id])],
      }));
      setCustomRoleName('');
      await refreshOperationalRoles();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create operational role');
    } finally {
      setCreatingRole(false);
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
        positionTitle: editForm.positionTitle,
        operationalRoleIds: editForm.operationalRoleIds,
      });
      setEditMember(null);
      flash('Staff member updated');
      refresh();
      if (detailId === editMember.id) await loadDetail(editMember.id);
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
      flash('Staff member terminated');
      refresh();
      if (detailId === terminateMember.id) await loadDetail(terminateMember.id);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to terminate staff member');
    } finally {
      setSaving(false);
    }
  };

  const handleSetCompensation = async () => {
    if (!detail) return;
    setDetailSaving(true); setCompError(null);
    try {
      const payload: any = { payType: compForm.payType, effectiveFrom: compForm.effectiveFrom };
      if (compForm.payType === 'Hourly') payload.hourlyRate = Number(compForm.hourlyRate || 0);
      else payload.annualSalary = Number(compForm.annualSalary || 0);
      await staffApi.setCompensation(detail.id, payload);
      flash('Compensation updated');
      await loadDetail(detail.id);
    } catch (e) {
      setCompError(e instanceof Error ? e.message : 'Failed to set compensation');
    } finally {
      setDetailSaving(false);
    }
  };

  const handleRehire = async () => {
    if (!detail) return;
    setDetailSaving(true); setDetailError(null);
    try {
      await staffApi.rehire(detail.id, rehireDate);
      flash('Staff member rehired');
      refresh();
      await loadDetail(detail.id);
    } catch (e) {
      setDetailError(e instanceof Error ? e.message : 'Failed to rehire staff member');
    } finally {
      setDetailSaving(false);
    }
  };

  const handleUploadPhoto = async () => {
    if (!detail || !photoFile) return;
    setDetailSaving(true); setDetailError(null);
    try {
      await staffApi.uploadPhoto(detail.id, photoFile);
      setPhotoFile(null);
      flash('Photo uploaded');
      await loadDetail(detail.id);
    } catch (e) {
      setDetailError(e instanceof Error ? e.message : 'Failed to upload photo');
    } finally {
      setDetailSaving(false);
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
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {filtered.length === 0 ? (
        <EmptyState title="No staff members found" description={search || statusFilter !== 'all' ? 'Try adjusting your filters' : 'Add your first staff member'} />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead>
              <tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Name</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Email</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase tracking-wider px-6 py-3">Position / qualifications</th>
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
                  <td className="px-6 py-4 text-sm text-gray-700">
                    <div className="font-medium">{s.positionTitle || '—'}</div>
                    <div className="mt-1 text-xs text-gray-500">
                      {s.operationalRoles.map(role => role.name).join(', ') || 'No operational roles'}
                    </div>
                  </td>
                  <td className="px-6 py-4 text-sm text-gray-700">{s.employmentType}</td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[s.employmentStatus] ?? 'bg-gray-100 text-gray-700'}`}>{s.employmentStatus}</span></td>
                  <td className="px-6 py-4 text-sm text-gray-500">{s.hireDate ? new Date(`${s.hireDate}T00:00:00`).toLocaleDateString() : '—'}</td>
                  <td className="px-6 py-4 flex gap-1 flex-wrap">
                    <button onClick={() => setDetailId(s.id)} className="btn-ghost text-xs py-1.5 flex items-center gap-1"><Eye size={12} /> View</button>
                    <button onClick={() => { setEditMember(s); setEditForm({ firstName: s.firstName, lastName: s.lastName, email: s.email ?? '', employmentType: s.employmentType, positionTitle: s.positionTitle ?? '', operationalRoleIds: s.operationalRoles.map(role => role.id) }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-1"><Edit2 size={12} /> Edit</button>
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
          <form
            className="space-y-4"
            onSubmit={event => {
              event.preventDefault();
              void handleCreate();
            }}
          >
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            {venuesError && <ErrorBanner error={venuesError} />}
            {operationalRolesError && <ErrorBanner error={operationalRolesError} />}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Venue</label>
                <select value={newStaff.venueId} onChange={e => setNewStaff({ ...newStaff, venueId: e.target.value })} className="input-field" disabled={venuesLoading || !venues?.length}>
                  <option value="">Select a venue</option>
                  {venues?.map((venue: VenueDto) => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
                </select>
              </div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Business position / title</label>
                <input maxLength={120} value={newStaff.positionTitle} onChange={e => setNewStaff({ ...newStaff, positionTitle: e.target.value })} className="input-field" placeholder="e.g. Head Chef, CFO, Branch Manager" />
              </div>
            </div>
            <fieldset className="space-y-2">
              <legend className="text-sm font-medium text-gray-700">Operational qualifications</legend>
              <p className="text-xs text-gray-500">Select the work this person is qualified to do. These qualifications do not grant application access.</p>
              {operationalRolesLoading ? <p className="text-sm text-gray-500">Loading operational roles…</p> : (
                <div className="grid gap-2 sm:grid-cols-2">
                  {(operationalRoles ?? []).map(role => (
                    <label key={role.id} className="flex items-center gap-2 text-sm text-gray-700">
                      <input
                        type="checkbox"
                        checked={newStaff.operationalRoleIds.includes(role.id)}
                        onChange={event => setNewStaff(current => ({
                          ...current,
                          operationalRoleIds: event.target.checked
                            ? [...current.operationalRoleIds, role.id]
                            : current.operationalRoleIds.filter(id => id !== role.id),
                        }))}
                      />
                      {role.name}{role.isCustom && <span className="text-xs text-gray-500">Custom</span>}
                    </label>
                  ))}
                </div>
              )}
              <div className="flex flex-col gap-2 sm:flex-row">
                <input value={customRoleName} onChange={event => setCustomRoleName(event.target.value)} maxLength={100} className="input-field" placeholder="Add a custom operational role" />
                <button type="button" className="btn-secondary shrink-0" disabled={creatingRole || !customRoleName.trim()} onClick={() => void createOperationalRole()}>
                  {creatingRole ? 'Adding…' : 'Add role'}
                </button>
              </div>
            </fieldset>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">First Name</label><input required value={newStaff.firstName} onChange={e => setNewStaff({ ...newStaff, firstName: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Last Name</label><input required value={newStaff.lastName} onChange={e => setNewStaff({ ...newStaff, lastName: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Email</label><input type="email" required value={newStaff.email} onChange={e => setNewStaff({ ...newStaff, email: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Employment Type</label>
              <select value={newStaff.employmentType} onChange={e => setNewStaff({ ...newStaff, employmentType: e.target.value })} className="input-field">
                <option>FullTime</option><option>PartTime</option><option>Seasonal</option><option>Contractor</option>
              </select>
            </div>
            <fieldset className="space-y-3">
              <legend className="mb-1.5 text-sm font-medium text-gray-700">Login setup</legend>
              <p className="text-xs text-gray-500">Application permissions are configured separately from staff position and qualifications.</p>
              <div className="flex flex-wrap gap-4">
                {canAssignJobRoles && (
                  <label className="flex items-center gap-2 text-sm text-gray-700">
                    <input type="radio" name="accountMode" value="manual" checked={newStaff.accountMode === 'manual'} onChange={() => setNewStaff({ ...newStaff, accountMode: 'manual' })} disabled={jobRolesLoading || !!jobRolesError} />
                    Create login now
                  </label>
                )}
                <label className="flex items-center gap-2 text-sm text-gray-700">
                  <input type="radio" name="accountMode" value="invite" checked={newStaff.accountMode === 'invite'} onChange={() => setNewStaff({ ...newStaff, accountMode: 'invite' })} />
                  Send invitation link
                </label>
              </div>
              {newStaff.accountMode === 'manual' ? (
                <div>
                  <label className="block text-sm font-medium text-gray-700 mb-1.5">Initial Password</label>
                  <input type="password" required minLength={12} autoComplete="new-password" value={newStaff.initialPassword} onChange={e => setNewStaff({ ...newStaff, initialPassword: e.target.value })} className="input-field" />
                  <p className="mt-1 text-xs text-gray-500">Use at least 12 characters.</p>
                </div>
              ) : (
                <p className="text-xs text-gray-500">The staff member will receive an invitation to set their password.</p>
              )}
              {canAssignJobRoles && (
                <label className="block text-sm font-medium text-gray-700">
                  Application permission role
                  <select
                    className="input-field mt-1"
                    value={newStaff.accountJobRoleKey}
                    onChange={event => setNewStaff({ ...newStaff, accountJobRoleKey: event.target.value })}
                    disabled={jobRolesLoading || !!jobRolesError}
                  >
                    {(jobRoles ?? []).filter(role => role.isAssignable).map(role => (
                      <option key={role.roleKey} value={role.roleKey}>{role.name}</option>
                    ))}
                  </select>
                  {jobRolesError && <span role="alert" className="mt-1 block text-xs text-red-700">{jobRolesError}</span>}
                </label>
              )}
            </fieldset>
            <div className="flex justify-end gap-3 pt-2">
              <button type="button" onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button type="submit" disabled={creating || venuesLoading || !venues?.length} className="btn-primary">{creating ? 'Adding...' : 'Add Staff Member'}</button>
            </div>
          </form>
        </Modal>
      )}

      {editMember && (
        <Modal onClose={() => setEditMember(null)} title="Edit Staff Member">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">First Name</label><input value={editForm.firstName} onChange={e => setEditForm({ ...editForm, firstName: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Last Name</label><input value={editForm.lastName} onChange={e => setEditForm({ ...editForm, lastName: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Email</label><input type="email" value={editForm.email} onChange={e => setEditForm({ ...editForm, email: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Business position / title</label><input maxLength={120} value={editForm.positionTitle} onChange={e => setEditForm({ ...editForm, positionTitle: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Employment Type</label>
              <select value={editForm.employmentType} onChange={e => setEditForm({ ...editForm, employmentType: e.target.value })} className="input-field">
                <option>FullTime</option><option>PartTime</option><option>Seasonal</option><option>Contractor</option>
              </select>
            </div>
            <fieldset className="space-y-2">
              <legend className="text-sm font-medium text-gray-700">Operational qualifications</legend>
              {operationalRolesError && <p role="alert" className="text-sm text-red-700">{operationalRolesError}</p>}
              <div className="grid gap-2 sm:grid-cols-2">
                {(operationalRoles ?? []).map(role => (
                  <label key={role.id} className="flex items-center gap-2 text-sm text-gray-700">
                    <input
                      type="checkbox"
                      checked={editForm.operationalRoleIds.includes(role.id)}
                      onChange={event => setEditForm(current => ({
                        ...current,
                        operationalRoleIds: event.target.checked
                          ? [...current.operationalRoleIds, role.id]
                          : current.operationalRoleIds.filter(id => id !== role.id),
                      }))}
                    />
                    {role.name}
                  </label>
                ))}
              </div>
            </fieldset>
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
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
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

      {detailId && (
        <Modal onClose={() => setDetailId(null)} title={detail ? `${detail.firstName} ${detail.lastName} — Staff Details` : 'Staff Details'}>
          <div className="space-y-5">
            {detailLoading ? <LoadingSpinner message="Loading staff details..." /> : detailError ? <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{detailError}</div> : !detail ? null : (
              <>
                <div className="flex items-start gap-4">
                  <div className="w-16 h-16 rounded-full bg-brand-100 flex items-center justify-center overflow-hidden text-brand-700 font-semibold">
                    {detail.photoUrl ? <img src={detail.photoUrl} alt="Staff photo" className="w-full h-full object-cover" /> : <>{detail.firstName[0]}{detail.lastName[0]}</>}
                  </div>
                  <div className="flex-1 grid grid-cols-2 gap-x-4 gap-y-2 text-sm">
                    <div><span className="text-gray-500">Status:</span> <span className={`badge ${statusBadge[detail.employmentStatus] ?? 'bg-gray-100 text-gray-700'}`}>{detail.employmentStatus}</span></div>
                    <div><span className="text-gray-500">Type:</span> {detail.employmentType}</div>
                    <div><span className="text-gray-500">Email:</span> {detail.email || '—'}</div>
                    <div><span className="text-gray-500">Phone:</span> {detail.phone || '—'}</div>
                    <div><span className="text-gray-500">Position:</span> {detail.positionTitle || '—'}</div>
                    <div className="col-span-2"><span className="text-gray-500">Operational qualifications:</span> {detail.operationalRoles.map(role => role.name).join(', ') || 'None assigned'}</div>
                    <div><span className="text-gray-500">Hire Date:</span> {detail.hireDate || '—'}</div>
                    <div><span className="text-gray-500">Venue:</span> <span className="font-mono text-xs">{detail.venueId}</span></div>
                    {detail.terminationDate && <div className="col-span-2"><span className="text-gray-500">Termination:</span> {detail.terminationDate}{detail.terminationReason ? ` — ${detail.terminationReason}` : ''}</div>}
                    {(detail.addressLine1 || detail.city || detail.region) && <div className="col-span-2"><span className="text-gray-500">Address:</span> {[detail.addressLine1, detail.addressLine2, detail.city, detail.region, detail.postalCode].filter(Boolean).join(', ')}</div>}
                  </div>
                </div>

                <div className="border-t pt-4 space-y-3">
                  <h4 className="font-medium flex items-center gap-2"><Upload size={14} /> Photo</h4>
                  <div className="flex items-center gap-2">
                    <input type="file" accept="image/*" onChange={e => setPhotoFile(e.target.files?.[0] || null)} className="text-sm" />
                    <button onClick={handleUploadPhoto} disabled={!photoFile || detailSaving} className="btn-secondary text-sm">{detailSaving ? 'Uploading...' : 'Upload Photo'}</button>
                  </div>
                </div>

                {detail.employmentStatus === 'Terminated' && (
                  <div className="border-t pt-4 space-y-3">
                    <h4 className="font-medium flex items-center gap-2"><RotateCcw size={14} /> Rehire</h4>
                    <div className="flex items-end gap-2">
                      <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Rehire Date</label><input type="date" value={rehireDate} onChange={e => setRehireDate(e.target.value)} className="input-field" /></div>
                      <button onClick={handleRehire} disabled={detailSaving || !rehireDate} className="btn-primary">{detailSaving ? 'Processing...' : 'Rehire'}</button>
                    </div>
                  </div>
                )}

                <div className="border-t pt-4 space-y-3">
                  <h4 className="font-medium flex items-center gap-2"><DollarSign size={14} /> Compensation</h4>
                  {compError && <div role="alert" className="bg-amber-50 border border-amber-200 rounded-lg p-3 text-sm text-amber-800">{compError} (Compensation actions/history may be restricted to Owners.)</div>}
                  <div className="grid grid-cols-2 gap-3">
                    <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Pay Type</label><select value={compForm.payType} onChange={e => setCompForm({ ...compForm, payType: e.target.value as 'Hourly' | 'Salary' })} className="input-field"><option value="Hourly">Hourly</option><option value="Salary">Salary</option></select></div>
                    <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Effective From</label><input type="date" value={compForm.effectiveFrom} onChange={e => setCompForm({ ...compForm, effectiveFrom: e.target.value })} className="input-field" /></div>
                    {compForm.payType === 'Hourly' ? (
                      <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Hourly Rate</label><input type="number" min="0" step="0.01" value={compForm.hourlyRate} onChange={e => setCompForm({ ...compForm, hourlyRate: e.target.value })} className="input-field" /></div>
                    ) : (
                      <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Annual Salary</label><input type="number" min="0" step="0.01" value={compForm.annualSalary} onChange={e => setCompForm({ ...compForm, annualSalary: e.target.value })} className="input-field" /></div>
                    )}
                    <div className="flex items-end"><button onClick={handleSetCompensation} disabled={detailSaving || !compForm.effectiveFrom} className="btn-primary">Set Compensation</button></div>
                  </div>
                  <div>
                    <p className="text-sm font-medium text-gray-700 mb-2">Compensation History</p>
                    {compLoading ? <LoadingSpinner message="Loading compensation..." /> : compHistory.length === 0 ? <p className="text-sm text-gray-500">No compensation records available.</p> : (
                      <div className="overflow-x-auto border rounded-lg">
                        <table className="w-full text-sm">
                          <thead><tr className="border-b bg-gray-50 text-left text-gray-500"><th className="px-3 py-2">Type</th><th className="px-3 py-2">Rate/Salary</th><th className="px-3 py-2">From</th><th className="px-3 py-2">To</th></tr></thead>
                          <tbody>
                            {compHistory.map(c => (
                              <tr key={c.id} className="border-b border-gray-100 last:border-b-0">
                                <td className="px-3 py-2">{c.payType}</td>
                                <td className="px-3 py-2">{c.payType === 'Hourly' ? (c.hourlyRate != null ? `GHS ${c.hourlyRate}` : '—') : (c.annualSalary != null ? `GHS ${c.annualSalary}` : '—')}</td>
                                <td className="px-3 py-2">{c.effectiveFrom}</td>
                                <td className="px-3 py-2">{c.effectiveTo || 'Current'}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                  </div>
                </div>
              </>
            )}
          </div>
        </Modal>
      )}
    </div>
  );
}
