import { useEffect, useState } from 'react';
import { Save, ShieldCheck } from 'lucide-react';
import { useAuth } from '../../hooks/useAuth';
import { useApi } from '../../hooks/useApi';
import { authApi } from '../../lib/services';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

const jobRoles = [
  { value: 'GeneralStaff', label: 'General staff' },
  { value: 'FrontDesk', label: 'Front desk' },
  { value: 'Housekeeping', label: 'Housekeeping' },
  { value: 'Finance', label: 'Finance' },
  { value: 'PayrollHr', label: 'Payroll / HR' },
  { value: 'RestaurantOperations', label: 'Restaurant operations' },
  { value: 'KitchenManager', label: 'Kitchen manager' },
  { value: 'KitchenStaff', label: 'Kitchen staff' },
  { value: 'InventoryPurchasing', label: 'Inventory / purchasing' },
  { value: 'Server', label: 'Server' },
  { value: 'Host', label: 'Host' },
  { value: 'Bartender', label: 'Bartender' },
  { value: 'Cashier', label: 'Cashier' },
];

export function UserAccessPage() {
  const { user } = useAuth();
  const { data: accounts, loading, error, refresh } = useApi(() => authApi.listUsers());
  const [selectedRoles, setSelectedRoles] = useState<Record<string, string[]>>({});
  const [savingId, setSavingId] = useState<string | null>(null);
  const [message, setMessage] = useState<{ userId: string; text: string; success: boolean } | null>(null);

  useEffect(() => {
    if (accounts) {
      setSelectedRoles(Object.fromEntries(accounts.map(account => [account.id, account.jobRoles])));
    }
  }, [accounts]);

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

  if (user?.role !== 'Owner') {
    return <div className="card p-6 text-sm text-gray-600">Only an owner can manage user access.</div>;
  }
  if (loading) return <LoadingSpinner message="Loading user accounts..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-xl font-semibold text-gray-900">User Access</h2>
        <p className="mt-1 text-sm text-gray-600">
          Assign one or more operational roles. Permissions are enforced by the API and combined for users covering multiple duties. Owner and Manager accounts retain management access.
        </p>
      </header>

      {(accounts ?? []).map(account => {
        const selected = selectedRoles[account.id] ?? [];
        return (
          <section key={account.id} className="card p-5 space-y-4">
            <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
              <div>
                <div className="flex items-center gap-2">
                  <ShieldCheck size={17} className="text-brand-600" />
                  <h3 className="font-medium text-gray-900">{account.email}</h3>
                </div>
                <p className="mt-1 text-xs text-gray-500">
                  Account access: {account.role}{account.isActive ? '' : ' · inactive'}
                </p>
              </div>
              <button
                type="button"
                onClick={() => saveRoles(account.id)}
                disabled={savingId === account.id || !account.isActive}
                className="btn-primary shrink-0"
              >
                <Save size={15} className="mr-2" />
                {savingId === account.id ? 'Saving...' : 'Save roles'}
              </button>
            </div>

            <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
              {jobRoles.map(role => (
                <label key={role.value} className="flex items-center gap-2 rounded-md border border-gray-200 px-3 py-2 text-sm text-gray-700">
                  <input
                    type="checkbox"
                    checked={selected.includes(role.value)}
                    onChange={() => toggleRole(account.id, role.value)}
                    disabled={!account.isActive}
                    className="rounded border-gray-300 text-brand-600 focus:ring-brand-500"
                  />
                  {role.label}
                </label>
              ))}
            </div>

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
    </div>
  );
}
