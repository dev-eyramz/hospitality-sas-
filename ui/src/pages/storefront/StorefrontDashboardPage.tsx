import { useMemo, useState } from 'react';
import { ArrowUpRight, CheckCircle2, Clock3, Store, Users, UserRoundPlus } from 'lucide-react';
import { Link } from 'react-router-dom';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { useApi } from '../../hooks/useApi';
import { storefrontAdminApi, type StorefrontCustomerAccountDto } from '../../lib/services';

type AccountFilter = 'All' | 'PendingApproval' | 'Approved' | 'Rejected' | 'Suspended';

function accountLabel(account: StorefrontCustomerAccountDto) {
  if (account.entityType === 'Team') return account.teamName || account.adminName || account.email;
  return [account.firstName, account.lastName].filter(Boolean).join(' ') || account.email;
}

function localDay(date: Date) {
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

const statusStyles: Record<string, string> = {
  PendingApproval: 'bg-amber-50 text-amber-800',
  Approved: 'bg-emerald-50 text-emerald-800',
  Rejected: 'bg-red-50 text-red-700',
  Suspended: 'bg-gray-100 text-gray-700',
};

const filterOptions: { value: AccountFilter; label: string }[] = [
  { value: 'All', label: 'All' },
  { value: 'PendingApproval', label: 'Pending' },
  { value: 'Approved', label: 'Approved' },
  { value: 'Rejected', label: 'Rejected' },
  { value: 'Suspended', label: 'Suspended' },
];

export function StorefrontDashboardPage() {
  const [filter, setFilter] = useState<AccountFilter>('All');
  const { data: accounts, loading, error, refresh } = useApi(() => storefrontAdminApi.accounts(), []);
  const accountRows = accounts ?? [];
  const pendingCount = accountRows.filter(account => account.status === 'PendingApproval').length;
  const approvedCount = accountRows.filter(account => account.status === 'Approved' && account.isActive).length;
  const teamCount = accountRows.filter(account => account.entityType === 'Team').length;
  const filteredAccounts = filter === 'All' ? accountRows : accountRows.filter(account => account.status === filter);
  const signupDays = useMemo(() => {
    const now = new Date();
    return Array.from({ length: 7 }, (_, index) => {
      const date = new Date(now.getFullYear(), now.getMonth(), now.getDate() - (6 - index));
      const dayKey = localDay(date);
      return {
        key: dayKey,
        label: date.toLocaleDateString(undefined, { weekday: 'short' }),
        count: accountRows.filter(account => localDay(new Date(account.createdAt)) === dayKey).length,
      };
    });
  }, [accountRows]);
  const maxSignupCount = Math.max(1, ...signupDays.map(day => day.count));

  return (
    <div className="space-y-6">
      <header className="flex flex-col justify-between gap-4 rounded-2xl bg-gradient-to-br from-brand-800 via-brand-700 to-indigo-800 p-6 text-white shadow-sm sm:flex-row sm:items-end sm:p-8">
        <div>
          <div className="flex items-center gap-2 text-sm font-medium text-white/75"><Store size={16} aria-hidden="true" /> Storefront</div>
          <h1 className="mt-2 text-3xl font-semibold tracking-tight">Subscriber overview</h1>
          <p className="mt-2 max-w-2xl text-sm text-white/80">Track customer signups, review account approvals, and keep your online storefront community growing.</p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Link to="/storefront/registrations" className="inline-flex items-center gap-2 rounded-lg bg-white px-4 py-2.5 text-sm font-semibold text-brand-800 hover:bg-brand-50">
            Review signups <ArrowUpRight size={16} aria-hidden="true" />
          </Link>
          <Link to="/storefront/operations" className="inline-flex items-center gap-2 rounded-lg border border-white/30 bg-white/10 px-4 py-2.5 text-sm font-semibold text-white hover:bg-white/20">
            Storefront operations <ArrowUpRight size={16} aria-hidden="true" />
          </Link>
        </div>
      </header>

      {error && <ErrorBanner error={error} onRetry={refresh} />}

      <section className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4" aria-label="Storefront subscriber metrics">
        <Metric icon={<Users />} label="Total subscribers" value={accountRows.length} detail="Customer accounts registered" loading={loading} />
        <Metric icon={<CheckCircle2 />} label="Active subscribers" value={approvedCount} detail="Approved and active accounts" loading={loading} />
        <Metric icon={<Clock3 />} label="Pending review" value={pendingCount} detail="Signups awaiting approval" loading={loading} />
        <Metric icon={<Store />} label="Team accounts" value={teamCount} detail="Business and group subscribers" loading={loading} />
      </section>

      <section className="grid gap-6 xl:grid-cols-3">
        <div className="card p-5 sm:p-6 xl:col-span-1">
          <div className="flex items-start justify-between gap-3">
            <div>
              <h2 className="text-lg font-semibold text-gray-900">Signup activity</h2>
              <p className="mt-1 text-sm text-gray-500">New storefront accounts over the last 7 days</p>
            </div>
            <span className="rounded-xl bg-brand-50 p-2.5 text-brand-700"><UserRoundPlus size={19} aria-hidden="true" /></span>
          </div>
          {loading ? <div className="mt-8"><LoadingSpinner message="Loading signup activity..." /></div> : (
            <div className="mt-7 flex h-44 items-end gap-2" role="img" aria-label="New subscriber signups per day for the last seven days">
              {signupDays.map(day => (
                <div key={day.key} className="flex h-full flex-1 flex-col items-center justify-end gap-2">
                  <span className="text-xs font-medium text-gray-600">{day.count}</span>
                  <div className="flex h-32 w-full items-end rounded-t-md bg-gray-50">
                    <div className="w-full rounded-t-md bg-brand-500 transition-all" style={{ height: `${Math.max(day.count ? 10 : 3, day.count / maxSignupCount * 100)}%` }} />
                  </div>
                  <span className="text-[11px] text-gray-500">{day.label}</span>
                </div>
              ))}
            </div>
          )}
        </div>

        <div className="card overflow-hidden xl:col-span-2">
          <div className="flex flex-col gap-4 border-b border-gray-100 p-5 sm:flex-row sm:items-center sm:justify-between sm:p-6">
            <div>
              <h2 className="text-lg font-semibold text-gray-900">Recent subscribers</h2>
              <p className="mt-1 text-sm text-gray-500">New customer accounts and their approval status.</p>
            </div>
            <Link to="/storefront/registrations" className="inline-flex items-center gap-1 self-start text-sm font-semibold text-brand-700 hover:text-brand-900 sm:self-auto">
              Manage signups <ArrowUpRight size={16} aria-hidden="true" />
            </Link>
          </div>
          <div className="flex flex-wrap gap-2 border-b border-gray-100 px-5 py-3 sm:px-6">
            {filterOptions.map(option => (
              <button
                type="button"
                key={option.value}
                onClick={() => setFilter(option.value)}
                className={`rounded-full px-3 py-1.5 text-xs font-semibold transition-colors ${filter === option.value ? 'bg-brand-700 text-white' : 'bg-gray-100 text-gray-600 hover:bg-gray-200'}`}
              >
                {option.label}{option.value === 'PendingApproval' ? ` (${pendingCount})` : ''}
              </button>
            ))}
          </div>
          {loading ? <div className="p-8"><LoadingSpinner message="Loading subscribers..." /></div> : filteredAccounts.length === 0 ? (
            <EmptyState title="No subscribers found" description={filter === 'All' ? 'Storefront customer signups will appear here.' : 'There are no accounts in this status.'} />
          ) : (
            <div className="divide-y divide-gray-100">
              {filteredAccounts.slice(0, 8).map(account => (
                <div key={account.id} className="flex flex-wrap items-center justify-between gap-3 px-5 py-4 sm:px-6">
                  <div className="flex min-w-0 items-center gap-3">
                    <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-brand-50 text-sm font-semibold text-brand-700">
                      {account.entityType === 'Team' ? (account.teamName?.[0] ?? 'T') : (account.firstName?.[0] ?? account.email[0] ?? 'S')}
                    </div>
                    <div className="min-w-0">
                      <p className="truncate text-sm font-semibold text-gray-900">{accountLabel(account)}</p>
                      <p className="mt-1 truncate text-xs text-gray-500">{account.email} · {account.entityType}{account.teamKind ? ` · ${account.teamKind}` : ''}</p>
                    </div>
                  </div>
                  <div className="flex items-center gap-3">
                    <span className={`badge ${statusStyles[account.status] ?? 'bg-gray-100 text-gray-700'}`}>{account.status.replace(/([A-Z])/g, ' $1').trim()}</span>
                    <span className="whitespace-nowrap text-xs text-gray-500">{new Date(account.createdAt).toLocaleDateString()}</span>
                  </div>
                </div>
              ))}
              {filteredAccounts.length > 8 && (
                <div className="px-6 py-3 text-center text-xs text-gray-500">{filteredAccounts.length - 8} more subscriber accounts</div>
              )}
            </div>
          )}
        </div>
      </section>

      <section className="grid gap-4 sm:grid-cols-2">
        <Link to="/storefront/registrations" className="group card flex items-center justify-between gap-4 p-5 transition-shadow hover:shadow-md">
          <span>
            <span className="block font-semibold text-gray-900">Review customer signups</span>
            <span className="mt-1 block text-sm text-gray-500">Verify submitted details and approve eligible accounts.</span>
          </span>
          <ArrowUpRight className="shrink-0 text-brand-700 transition-transform group-hover:translate-x-0.5 group-hover:-translate-y-0.5" size={20} aria-hidden="true" />
        </Link>
        <Link to="/storefront/operations" className="group card flex items-center justify-between gap-4 p-5 transition-shadow hover:shadow-md">
          <span>
            <span className="block font-semibold text-gray-900">Open storefront operations</span>
            <span className="mt-1 block text-sm text-gray-500">Manage customer orders, recurring templates, and team activity.</span>
          </span>
          <ArrowUpRight className="shrink-0 text-brand-700 transition-transform group-hover:translate-x-0.5 group-hover:-translate-y-0.5" size={20} aria-hidden="true" />
        </Link>
      </section>
    </div>
  );
}

function Metric({ icon, label, value, detail, loading }: {
  icon: React.ReactNode; label: string; value: number; detail: string; loading: boolean;
}) {
  return (
    <div className="card p-4 sm:p-5">
      <div className="flex items-start justify-between gap-3">
        <div>
          <p className="text-sm font-medium text-gray-500">{label}</p>
          <p className="mt-2 text-2xl font-semibold tracking-tight text-gray-900">{loading ? '—' : value.toLocaleString()}</p>
          <p className="mt-1 text-xs text-gray-500">{detail}</p>
        </div>
        <span className="rounded-xl bg-brand-50 p-2.5 text-brand-700">{icon}</span>
      </div>
    </div>
  );
}
