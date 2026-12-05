import { useEffect, useState } from 'react';
import { Save, ShieldCheck } from 'lucide-react';
import { useAuth } from '../../hooks/useAuth';
import { useApi } from '../../hooks/useApi';
import { authApi, staffApi, userAccessApi, type JobRoleOptionDto } from '../../lib/services';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';
import { api } from '../../lib/api';
import { useMyPermissions } from '../../hooks/useMyPermissions';

type PermissionItem = {
  controller: string;
  action: string;
  httpMethod: string;
  defaultAllowed: boolean;
  overrideAllowed: boolean | null;
};

const BUILT_IN_JOB_ROLES: JobRoleOptionDto[] = [
  { roleKey: 'GeneralStaff', name: 'General staff', isCustom: false, isAssignable: true },
  { roleKey: 'FrontDesk', name: 'Front desk', isCustom: false, isAssignable: true },
  { roleKey: 'Housekeeping', name: 'Housekeeping', isCustom: false, isAssignable: true },
  { roleKey: 'Finance', name: 'Finance', isCustom: false, isAssignable: true },
  { roleKey: 'PayrollHr', name: 'Payroll / HR', isCustom: false, isAssignable: true },
  { roleKey: 'RestaurantOperations', name: 'Restaurant operations', isCustom: false, isAssignable: true },
  { roleKey: 'KitchenManager', name: 'Kitchen manager', isCustom: false, isAssignable: true },
  { roleKey: 'KitchenStaff', name: 'Kitchen staff', isCustom: false, isAssignable: true },
  { roleKey: 'InventoryPurchasing', name: 'Inventory / purchasing', isCustom: false, isAssignable: true },
  { roleKey: 'Server', name: 'Server', isCustom: false, isAssignable: true },
  { roleKey: 'Host', name: 'Host', isCustom: false, isAssignable: true },
  { roleKey: 'Bartender', name: 'Bartender', isCustom: false, isAssignable: true },
  { roleKey: 'Cashier', name: 'Cashier', isCustom: false, isAssignable: true },
];

export function UserAccessPage() {
  const { user } = useAuth();
  const { canAccessAction } = useMyPermissions();
  const isOwner = user?.role === 'Owner';
  const canManageRoles = isOwner || canAccessAction('TenantJobRolePermissions', 'ListRoles');
  const canReadRolePermissions = isOwner || canAccessAction('TenantJobRolePermissions', 'Get');
  const canCreateRole = isOwner || canAccessAction('TenantJobRolePermissions', 'CreateRole', 'POST');
  const canRenameRole = isOwner || canAccessAction('TenantJobRolePermissions', 'RenameRole', 'PUT');
  const canDeleteRole = isOwner || canAccessAction('TenantJobRolePermissions', 'DeleteRole', 'DELETE');
  const canUpdatePermissions = isOwner || canAccessAction('TenantJobRolePermissions', 'Update', 'PUT');
  const canInviteUsers = isOwner || canAccessAction('Auth', 'InviteUser', 'POST');
  const canViewUsers = isOwner || canAccessAction('Auth', 'ListUsers');
  const { data: accounts, loading, error, refresh } = useApi(() => authApi.listUsers(), [], canViewUsers);
  const { data: staffProfiles, loading: staffProfilesLoading, error: staffProfilesError } = useApi(
    () => staffApi.listAll(),
    [],
    isOwner && canViewUsers,
  );
  const [activeTab, setActiveTab] = useState<'users' | 'permissions'>('users');
  const [selectedRoles, setSelectedRoles] = useState<Record<string, string[]>>({});
  const [selectedStaffLinks, setSelectedStaffLinks] = useState<Record<string, string>>({});
  const [savingId, setSavingId] = useState<string | null>(null);
  const [savingStaffLinkId, setSavingStaffLinkId] = useState<string | null>(null);
  const [message, setMessage] = useState<{ userId: string; text: string; success: boolean } | null>(null);
  const [permissionRole, setPermissionRole] = useState('');
  const [permissions, setPermissions] = useState<PermissionItem[]>([]);
  const [originalPermissions, setOriginalPermissions] = useState<PermissionItem[]>([]);
  const [permissionLoading, setPermissionLoading] = useState(false);
  const [permissionSaving, setPermissionSaving] = useState(false);
  const [permissionSearch, setPermissionSearch] = useState('');
  const [permissionMessage, setPermissionMessage] = useState('');
  const [roleOptions, setRoleOptions] = useState<JobRoleOptionDto[]>(BUILT_IN_JOB_ROLES);
  const [rolesError, setRolesError] = useState('');
  const [rolesLoading, setRolesLoading] = useState(false);
  const [newRoleName, setNewRoleName] = useState('');
  const [roleNameEdit, setRoleNameEdit] = useState('');
  const [roleSaving, setRoleSaving] = useState(false);
  const [inviteEmail, setInviteEmail] = useState('');
  const [inviteRoles, setInviteRoles] = useState<string[]>([]);
  const [inviteMessage, setInviteMessage] = useState('');
  const [inviting, setInviting] = useState(false);

  useEffect(() => {
    if (accounts) {
      setSelectedRoles(Object.fromEntries(accounts.map(account => [account.id, account.jobRoles])));
      setSelectedStaffLinks(Object.fromEntries(accounts.map(account => [account.id, account.staffMemberId ?? ''])));
    }
  }, [accounts]);

  useEffect(() => {
    if (!isOwner && canManageRoles && !canViewUsers) setActiveTab('permissions');
  }, [canManageRoles, canViewUsers, isOwner]);

  useEffect(() => {
    if (!canManageRoles && !(isOwner && canInviteUsers)) return;
    let cancelled = false;
    setRolesLoading(true);
    userAccessApi.roles()
      .then(roles => {
        if (cancelled) return;
        setRoleOptions(roles);
        setRolesError('');
        setPermissionRole(current => roles.some(role => role.roleKey === current)
          ? current
          : roles.find(role => role.isAssignable)?.roleKey ?? roles[0]?.roleKey ?? '');
      })
      .catch(loadError => {
        if (!cancelled) {
          setRoleOptions(BUILT_IN_JOB_ROLES);
          setRolesError(loadError instanceof Error ? loadError.message : 'Failed to load tenant roles.');
          setPermissionMessage(loadError instanceof Error ? loadError.message : 'Failed to load tenant roles.');
        }
      })
      .finally(() => {
        if (!cancelled) setRolesLoading(false);
      });
    return () => { cancelled = true; };
  }, [canManageRoles, canInviteUsers, isOwner]);

  useEffect(() => {
    setRoleNameEdit(roleOptions.find(role => role.roleKey === permissionRole)?.name ?? '');
  }, [permissionRole, roleOptions]);

  useEffect(() => {
    if (activeTab !== 'permissions' || !canManageRoles) return;
    if (!canReadRolePermissions) {
      setPermissionMessage('Your owner has not granted permission to view role permissions.');
      return;
    }
    let cancelled = false;
    setPermissionLoading(true);
    setPermissionMessage('');
    api.get<PermissionItem[]>(`/user-access/role-permissions/${permissionRole}`)
      .then(items => {
        if (cancelled) return;
        setPermissions(items);
        setOriginalPermissions(items);
      })
      .catch(loadError => {
        if (!cancelled) setPermissionMessage(loadError instanceof Error ? loadError.message : 'Failed to load permissions.');
      })
      .finally(() => {
        if (!cancelled) setPermissionLoading(false);
      });
    return () => { cancelled = true; };
  }, [activeTab, canManageRoles, canReadRolePermissions, permissionRole]);

  const toggleRole = (userId: string, role: string) => {
    setSelectedRoles(current => {
      const currentRoles = current[userId] ?? [];
      const nextRoles = currentRoles.includes(role)
        ? currentRoles.filter(value => value !== role)
        : [...currentRoles, role];
      return { ...current, [userId]: nextRoles };
    });
    setMessage(null);
  };

  const inviteUser = async (event: React.FormEvent) => {
    event.preventDefault();
    setInviting(true);
    setInviteMessage('');
    try {
      if (isOwner && inviteRoles.length === 0) {
        setInviteMessage('Select at least one operational role for this user.');
        return;
      }
      const invitation = await authApi.inviteUser(inviteEmail);
      if (isOwner && inviteRoles.length > 0) {
        try {
          await authApi.updateJobRoles(invitation.id, inviteRoles);
        } catch (roleError) {
          if (canViewUsers) refresh();
          setInviteMessage(`Invitation sent, but the role assignment failed: ${roleError instanceof Error ? roleError.message : 'Please assign roles from the user list.'}`);
          return;
        }
      }
      setInviteEmail('');
      setInviteRoles([]);
      setInviteMessage('Invitation sent. The user can set a password from the email link.');
      if (canViewUsers) refresh();
    } catch (inviteError) {
      setInviteMessage(inviteError instanceof Error ? inviteError.message : 'Failed to invite user.');
    } finally {
      setInviting(false);
    }
  };

  const saveRoles = async (userId: string) => {
    const roles = selectedRoles[userId] ?? [];
    const account = accounts?.find(candidate => candidate.id === userId);
    if (account?.role === 'Staff' && roles.length === 0) {
      setMessage({ userId, text: 'Assign at least one role to a staff account.', success: false });
      return;
    }

    setSavingId(userId);
    setMessage(null);
    try {
      const result = await authApi.updateJobRoles(userId, roles);
      setSelectedRoles(current => ({ ...current, [userId]: result.jobRoles }));
      setMessage({ userId, text: 'Job roles saved. Server permissions apply immediately; the user should sign in again to refresh navigation.', success: true });
      refresh();
    } catch (saveError) {
      setMessage({
        userId,
        text: saveError instanceof Error ? saveError.message : 'Failed to save job roles.',
        success: false,
      });
    } finally {
      setSavingId(null);
    }
  };

  const saveStaffLink = async (userId: string) => {
    setSavingStaffLinkId(userId);
    setMessage(null);
    try {
      await authApi.linkStaffMember(userId, selectedStaffLinks[userId] || null);
      setMessage({
        userId,
        text: 'Staff profile link saved. The user must sign out and back in for the staff link to apply to their current session.',
        success: true,
      });
      await refresh();
    } catch (saveError) {
      setMessage({
        userId,
        text: saveError instanceof Error ? saveError.message : 'Failed to save staff profile link.',
        success: false,
      });
    } finally {
      setSavingStaffLinkId(null);
    }
  };

  const updatePermission = (key: string, allowed: boolean | null) => {
    setPermissions(current => current.map(item =>
      permissionKey(item) === key ? { ...item, overrideAllowed: allowed } : item));
  };

  const savePermissions = async () => {
    const originalByKey = new Map(originalPermissions.map(item => [permissionKey(item), item.overrideAllowed]));
    const changes = permissions
      .filter(item => originalByKey.get(permissionKey(item)) !== item.overrideAllowed)
      .map(item => ({
        controller: item.controller,
        action: item.action,
        httpMethod: item.httpMethod,
        allowed: item.overrideAllowed,
      }));
    if (!changes.length) return;

    setPermissionSaving(true);
    setPermissionMessage('');
    try {
      await api.put(`/user-access/role-permissions/${permissionRole}`, changes);
      const saved = permissions.map(item => ({ ...item }));
      setPermissions(saved);
      setOriginalPermissions(saved);
      setPermissionMessage('Role permissions saved and enforced immediately.');
    } catch (saveError) {
      setPermissionMessage(saveError instanceof Error ? saveError.message : 'Failed to save role permissions.');
    } finally {
      setPermissionSaving(false);
    }
  };

  const createRole = async (event: React.FormEvent) => {
    event.preventDefault();
    setRoleSaving(true);
    setPermissionMessage('');
    try {
      const created = await api.post<JobRoleOptionDto>('/user-access/role-permissions/roles', { name: newRoleName });
      setRoleOptions(current => [...current, created].sort((a, b) => a.name.localeCompare(b.name)));
      setPermissionRole(created.roleKey);
      setNewRoleName('');
    } catch (saveError) {
      setPermissionMessage(saveError instanceof Error ? saveError.message : 'Failed to create role.');
    } finally {
      setRoleSaving(false);
    }
  };

  const deleteRole = async (role: JobRoleOptionDto) => {
    if (!window.confirm(`Delete the "${role.name}" role? It must not be assigned to any user.`)) return;
    setPermissionMessage('');
    try {
      await api.delete(`/user-access/role-permissions/roles/${encodeURIComponent(role.roleKey)}`);
      setRoleOptions(current => current.filter(option => option.roleKey !== role.roleKey));
      setPermissionRole(current => current === role.roleKey
        ? roleOptions.find(option => option.roleKey !== role.roleKey)?.roleKey ?? ''
        : current);
      setPermissions([]);
      setOriginalPermissions([]);
    } catch (deleteError) {
      setPermissionMessage(deleteError instanceof Error ? deleteError.message : 'Failed to delete role.');
    }
  };

  const renameRole = async () => {
    const role = roleOptions.find(option => option.roleKey === permissionRole);
    if (!role?.isCustom || !roleNameEdit.trim()) return;
    setPermissionMessage('');
    try {
      await api.put(`/user-access/role-permissions/roles/${encodeURIComponent(role.roleKey)}`, { name: roleNameEdit });
      setRoleOptions(current => current.map(option => option.roleKey === role.roleKey ? { ...option, name: roleNameEdit.trim() } : option));
      setPermissionMessage('Role name updated.');
    } catch (saveError) {
      setPermissionMessage(saveError instanceof Error ? saveError.message : 'Failed to rename role.');
    }
  };

  if (!canManageRoles && !canInviteUsers) {
    return <div className="card p-6 text-sm text-gray-600">Your account is not permitted to manage tenant users or roles.</div>;
  }
  if (canViewUsers && loading) return <LoadingSpinner message="Loading user accounts..." />;
  if (canViewUsers && error) return <ErrorBanner error={error} onRetry={refresh} />;

  const filteredPermissions = permissions.filter(item =>
    `${item.controller} ${item.action} ${item.httpMethod}`.toLowerCase().includes(permissionSearch.toLowerCase()));
  const groupedPermissions = filteredPermissions.reduce<Record<string, PermissionItem[]>>((groups, item) => {
    (groups[item.controller] ??= []).push(item);
    return groups;
  }, {});

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-xl font-semibold text-gray-900">User Access</h2>
        <p className="mt-1 text-sm text-gray-600">
          Tenant accounts only. Owners control role assignments and permission grants. Staff invitations can be delegated by granting the InviteUser permission to a tenant role.
        </p>
      </header>

      {canInviteUsers && <form onSubmit={inviteUser} className="card flex flex-col gap-3 sm:flex-row sm:items-end">
        <label className="block flex-1 text-sm font-medium text-gray-700">
          Invite staff member
          <input
            type="email"
            required
            maxLength={254}
            autoComplete="email"
            value={inviteEmail}
            onChange={event => setInviteEmail(event.target.value)}
            placeholder="staff@example.com"
            className="input-field mt-1"
          />
        </label>
        {isOwner && <fieldset className="min-w-0 flex-1">
          <legend className="mb-1 text-sm font-medium text-gray-700">Operational roles</legend>
          {rolesLoading ? <p className="text-sm text-gray-500">Loading tenant roles…</p>
            : <div className="flex flex-wrap gap-2">
                {roleOptions.filter(role => role.isAssignable).map(role => (
                  <label key={role.roleKey} className="flex items-center gap-2 rounded-md border border-gray-200 px-3 py-2 text-sm text-gray-700">
                    <input
                      type="checkbox"
                      checked={inviteRoles.includes(role.roleKey)}
                      onChange={() => setInviteRoles(current => current.includes(role.roleKey)
                        ? current.filter(value => value !== role.roleKey)
                        : [...current, role.roleKey])}
                      className="rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500"
                    />
                    {role.name}
                  </label>
                ))}
              </div>}
          {rolesError && <p role="alert" className="mt-2 text-sm text-amber-700">Custom tenant roles could not be loaded; built-in operational roles are available. {rolesError}</p>}
        </fieldset>}
        <button type="submit" disabled={inviting || !inviteEmail.trim() || rolesLoading || (isOwner && !roleOptions.some(role => role.isAssignable))} className="btn-primary shrink-0">
          {inviting ? 'Sending invite...' : 'Send invitation'}
        </button>
        {inviteMessage && <p role="status" className="text-sm text-gray-600 sm:basis-full">{inviteMessage}</p>}
      </form>}

      {(canManageRoles || canViewUsers) && <div className="workspace-tabs" role="tablist" aria-label="User access sections">
        {canViewUsers && <button id="user-access-tab-users" type="button" role="tab" aria-selected={activeTab === 'users'} aria-controls="user-access-tabpanel" tabIndex={activeTab === 'users' ? 0 : -1}
          onClick={() => setActiveTab('users')} onKeyDown={event => {
            if (canManageRoles && (event.key === 'ArrowRight' || event.key === 'ArrowLeft')) { event.preventDefault(); setActiveTab('permissions'); document.getElementById('user-access-tab-permissions')?.focus(); }
          }} className="workspace-tab">
          User roles
        </button>}
        {canManageRoles && <button id="user-access-tab-permissions" type="button" role="tab" aria-selected={activeTab === 'permissions'} aria-controls="user-access-tabpanel" tabIndex={activeTab === 'permissions' ? 0 : -1}
          onClick={() => setActiveTab('permissions')} onKeyDown={event => {
            if (canViewUsers && (event.key === 'ArrowRight' || event.key === 'ArrowLeft')) { event.preventDefault(); setActiveTab('users'); document.getElementById('user-access-tab-users')?.focus(); }
          }} className="workspace-tab">
          Roles & permissions
        </button>}
      </div>}

      {(canManageRoles || canViewUsers) && <div id="user-access-tabpanel" role="tabpanel" aria-labelledby={`user-access-tab-${activeTab}`} tabIndex={0} className="min-w-0">
      {activeTab === 'users' && canViewUsers && <>
      {(accounts ?? []).map(account => {
        const selected = selectedRoles[account.id] ?? [];
        return (
          <section key={account.id} className="card p-5 space-y-4">
            <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
              <div>
                <div className="flex items-center gap-2">
                  <div className="flex h-9 w-9 shrink-0 items-center justify-center overflow-hidden rounded-full bg-brand-50 text-sm font-medium text-brand-700">
                    {account.profilePhotoUrl
                      ? <img src={account.profilePhotoUrl} alt="" className="h-full w-full object-cover" />
                      : account.email[0]?.toUpperCase()}
                  </div>
                  <ShieldCheck size={17} className="text-brand-600" />
                  <h3 className="font-medium text-gray-900">{account.email}</h3>
                </div>
                <p className="mt-1 text-xs text-gray-500">
                  Account access: {account.role}{account.isActive ? '' : ' · inactive'}
                </p>
              </div>
              {isOwner && <button
                type="button"
                onClick={() => saveRoles(account.id)}
                disabled={savingId === account.id || !account.isActive}
                className="btn-primary shrink-0"
              >
                <Save size={15} className="mr-2" />
                {savingId === account.id ? 'Saving...' : 'Save roles'}
              </button>}
            </div>

            {isOwner && <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
              {roleOptions.map(role => (
                <label key={role.roleKey} className="flex items-center gap-2 rounded-md border border-gray-200 px-3 py-2 text-sm text-gray-700">
                  <input
                    type="checkbox"
                    checked={selected.includes(role.roleKey)}
                    onChange={() => toggleRole(account.id, role.roleKey)}
                    disabled={!account.isActive || !role.isAssignable}
                    className="rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500"
                  />
                  {role.name}{role.isAssignable ? '' : ' · permission profile only'}
                </label>
              ))}
            </div>}

            {isOwner && (
              <div className="flex flex-wrap items-end gap-3 border-t border-gray-100 pt-4">
                <label className="min-w-64 flex-1 text-sm font-medium text-gray-700">
                  Linked staff profile
                  <select
                    className="input-field mt-1"
                    value={selectedStaffLinks[account.id] ?? account.staffMemberId ?? ''}
                    disabled={staffProfilesLoading || !!staffProfilesError || savingStaffLinkId === account.id}
                    onChange={event => setSelectedStaffLinks(current => ({
                      ...current,
                      [account.id]: event.target.value,
                    }))}
                  >
                    <option value="">Not linked</option>
                    {(staffProfiles ?? [])
                      .filter(profile => !accounts?.some(other =>
                        other.id !== account.id
                        && (selectedStaffLinks[other.id] ?? other.staffMemberId) === profile.id))
                      .map(profile => (
                        <option key={profile.id} value={profile.id}>
                          {profile.firstName} {profile.lastName}
                          {profile.positionTitle ? ` · ${profile.positionTitle}` : ''}
                          {!profile.positionTitle && profile.operationalRoles.length > 0
                            ? ` · ${profile.operationalRoles.map(role => role.name).join(', ')}`
                            : ''}
                        </option>
                      ))}
                  </select>
                  {staffProfilesError && <span role="alert" className="mt-1 block text-xs text-red-700">{staffProfilesError}</span>}
                </label>
                <button
                  type="button"
                  className="btn-secondary"
                  disabled={staffProfilesLoading || !!staffProfilesError || savingStaffLinkId === account.id
                    || (selectedStaffLinks[account.id] ?? account.staffMemberId ?? '') === (account.staffMemberId ?? '')}
                  onClick={() => void saveStaffLink(account.id)}
                >
                  {savingStaffLinkId === account.id ? 'Saving…' : 'Save staff link'}
                </button>
              </div>
            )}

            {message?.userId === account.id && (
              <div className={`rounded-md p-3 text-sm ${message.success ? 'bg-green-50 text-green-800' : 'bg-red-50 text-red-700'}`}>
                {message.text}
              </div>
            )}
          </section>
        );
      })}

      {accounts?.length === 0 && (
        <div className="card p-6 text-sm text-gray-600">No tenant user accounts have been created yet.</div>
      )}
      </>}

      {activeTab === 'permissions' && canManageRoles && (
        <section className="card p-5 space-y-4">
          <div className="flex flex-col gap-3 md:flex-row md:items-end md:justify-between">
            {canCreateRole && <form onSubmit={createRole} className="flex flex-1 items-end gap-2">
              <label className="block flex-1 text-sm font-medium text-gray-700">
                Create tenant role
                <input required maxLength={80} value={newRoleName} onChange={event => setNewRoleName(event.target.value)} placeholder="e.g. Night Auditor" className="mt-1 block w-full rounded-md border-gray-300 text-sm" />
              </label>
              <button type="submit" disabled={roleSaving || !newRoleName.trim()} className="btn-secondary">
                {roleSaving ? 'Creating...' : 'Add role'}
              </button>
            </form>}
            {roleOptions.find(role => role.roleKey === permissionRole)?.isCustom && (
              <div className="flex items-end gap-2">
                <label className="block text-sm font-medium text-gray-700">
                  Selected role name
                  <input value={roleNameEdit} onChange={event => setRoleNameEdit(event.target.value)} maxLength={80} className="mt-1 block w-full rounded-md border-gray-300 text-sm" />
                </label>
                {canRenameRole && <button type="button" onClick={renameRole} disabled={!roleNameEdit.trim()} className="btn-secondary">Rename</button>}
                {canDeleteRole && <button type="button" onClick={() => {
                  const role = roleOptions.find(option => option.roleKey === permissionRole);
                  if (role) void deleteRole(role);
                }} className="text-sm font-medium text-red-600 hover:text-red-700">Delete</button>}
              </div>
            )}
          </div>
          <div className="flex flex-col gap-3 md:flex-row md:items-end md:justify-between">
            <div className="grid gap-3 sm:grid-cols-2 flex-1">
              <label className="block text-sm font-medium text-gray-700">
                Operational role
                <select value={permissionRole} onChange={event => setPermissionRole(event.target.value)} className="mt-1 block w-full rounded-md border-gray-300 text-sm">
                  {roleOptions.map(role => <option key={role.roleKey} value={role.roleKey}>{role.name}</option>)}
                </select>
              </label>
              <label className="block text-sm font-medium text-gray-700">
                Filter actions
                <input value={permissionSearch} onChange={event => setPermissionSearch(event.target.value)} placeholder="Controller, action, or method" className="mt-1 block w-full rounded-md border-gray-300 text-sm" />
              </label>
            </div>
            <button type="button" onClick={savePermissions} disabled={!canUpdatePermissions || !canReadRolePermissions || permissionLoading || permissionSaving || !permissions.some(item => originalPermissions.find(original => permissionKey(original) === permissionKey(item))?.overrideAllowed !== item.overrideAllowed)} className="btn-primary shrink-0">
              <Save size={15} className="mr-2" />
              {permissionSaving ? 'Saving...' : 'Save permissions'}
            </button>
          </div>

          <p className="text-xs text-gray-500">
            “Default” follows the built-in role baseline. Set Allow or Deny to override it for this tenant; Reset returns to the baseline. Custom roles and Manager access default to deny, explicit denies win across assigned roles, Owner access cannot be removed, and endpoint-specific restrictions still apply.
          </p>
          {isOwner && <p className="text-xs text-gray-500">
            To delegate role administration, allow the needed TenantJobRolePermissions actions for Manager. To let selected staff send invitations, allow Auth → InviteUser on a role and assign that role to them.
          </p>}

          {permissionMessage && <div role="status" className={`rounded-md p-3 text-sm ${permissionMessage.includes('saved') ? 'bg-green-50 text-green-800' : 'bg-red-50 text-red-700'}`}>{permissionMessage}</div>}
          {permissionLoading ? <LoadingSpinner message="Loading role permissions..." /> : (
            <div className="space-y-5">
              {Object.entries(groupedPermissions).map(([controller, items]) => (
                <div key={controller}>
                  <h3 className="mb-2 text-sm font-semibold text-gray-800">{controller}</h3>
                  <div className="overflow-x-auto rounded-md border border-gray-200">
                    <table className="min-w-full divide-y divide-gray-200 text-sm">
                      <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500">
                        <tr>
                          <th className="px-3 py-2">Action</th>
                          <th className="px-3 py-2">Method</th>
                          <th className="px-3 py-2">Effective access</th>
                          <th className="px-3 py-2">Configuration</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-gray-100 bg-white">
                        {items.map(item => {
                          const key = permissionKey(item);
                          const effectiveAllowed = item.overrideAllowed ?? item.defaultAllowed;
                          return (
                            <tr key={key}>
                              <td className="px-3 py-2 font-medium text-gray-800">{item.action}</td>
                              <td className="px-3 py-2 text-gray-500">{item.httpMethod}</td>
                              <td className="px-3 py-2">
                                <span className={`rounded-full px-2 py-0.5 text-xs ${effectiveAllowed ? 'bg-green-50 text-green-700' : 'bg-gray-100 text-gray-600'}`}>
                                  {effectiveAllowed ? 'Allowed' : 'Denied'}
                                </span>
                              </td>
                              <td className="px-3 py-2">
                                <div className="flex items-center gap-2">
                                  <select aria-label={`${controller} ${item.action} ${item.httpMethod} permission`} value={item.overrideAllowed === null ? 'default' : item.overrideAllowed ? 'allow' : 'deny'} onChange={event => updatePermission(key, event.target.value === 'default' ? null : event.target.value === 'allow')} className="rounded-md border-gray-300 text-xs">
                                    <option value="default">Default ({item.defaultAllowed ? 'allow' : 'deny'})</option>
                                    <option value="allow">Allow</option>
                                    <option value="deny">Deny</option>
                                  </select>
                                  {item.overrideAllowed !== null && <button type="button" onClick={() => updatePermission(key, null)} className="text-xs text-brand-700 hover:underline">Reset</button>}
                                </div>
                              </td>
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </div>
                </div>
              ))}
              {filteredPermissions.length === 0 && <p className="py-5 text-sm text-gray-500">No matching API actions.</p>}
            </div>
          )}
        </section>
      )}
      </div>}
    </div>
  );
}

function permissionKey(permission: Pick<PermissionItem, 'controller' | 'action' | 'httpMethod'>) {
  return `${permission.controller}\u001f${permission.action}\u001f${permission.httpMethod}`;
}
