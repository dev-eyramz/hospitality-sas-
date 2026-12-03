import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Store, Users, ShoppingBag, CalendarClock, ReceiptText, FileText, ShieldAlert } from 'lucide-react';
import { api } from '../../lib/api';
import { useApi } from '../../hooks/useApi';
import { useMyPermissions } from '../../hooks/useMyPermissions';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { StorefrontSettingsPage } from './StorefrontSettingsPage';

interface AccountRow {
  id: string;
  entityType: string;
  teamKind: string | null;
  email: string;
  phone: string | null;
  firstName: string | null;
  lastName: string | null;
  teamName: string | null;
  teamRole: string | null;
  contractEntityId: string | null;
  status: string;
  isActive: boolean;
  createdAt: string;
}

function accountLabel(a: AccountRow) {
  if (a.entityType === 'Team') return a.teamName || a.email;
  return [a.firstName, a.lastName].filter(Boolean).join(' ') || a.email;
}

export function StorefrontOperationsPage() {
  const [searchParams] = useSearchParams();
  const { canAccessController, canAccessAction } = useMyPermissions();
  const canOperate = canAccessController(['StorefrontAdmin', 'StorefrontOrders']);
  const canSetup = canAccessAction('StorefrontSettings', 'Put', 'PUT');
  const showSetup = canSetup && (searchParams.get('tab') === 'setup' || !canOperate);

  return (
    <div className="space-y-6">
      {canOperate && canSetup && (
        <nav aria-label="Storefront workspace" className="flex gap-5 border-b border-gray-200">
          <Link
            to="/storefront/operations"
            aria-current={showSetup ? undefined : 'page'}
            className={`-mb-px border-b-2 px-1 pb-3 text-sm font-medium ${
              showSetup ? 'border-transparent text-gray-500 hover:text-gray-700' : 'border-brand-600 text-brand-700'
            }`}
          >
            Operations
          </Link>
          <Link
            to="/storefront/operations?tab=setup"
            aria-current={showSetup ? 'page' : undefined}
            className={`-mb-px border-b-2 px-1 pb-3 text-sm font-medium ${
              showSetup ? 'border-brand-600 text-brand-700' : 'border-transparent text-gray-500 hover:text-gray-700'
            }`}
          >
            Storefront setup
          </Link>
        </nav>
      )}
      {showSetup ? <StorefrontSettingsPage /> : <StorefrontAccountsOperationsPage />}
    </div>
  );
}

function StorefrontAccountsOperationsPage() {
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const accounts = useApi(() => api.get<AccountRow[]>('/storefront/admin/accounts'), []);
  const selected = (accounts.data || []).find(a => a.id === selectedId) || null;
  const isTeam = !!selected?.contractEntityId;

  const orders = useApi(
    () => selected ? api.get<any[]>(`/storefront/admin/accounts/${selected.id}/orders`) : Promise.resolve([]),
    [selected?.id],
  );
  const templates = useApi(
    () => selected ? api.get<any[]>(`/storefront/admin/accounts/${selected.id}/templates`) : Promise.resolve([]),
    [selected?.id],
  );
  const invites = useApi(
    () => selected && isTeam ? api.get<any[]>(`/storefront/admin/teams/${selected.id}/invites`) : Promise.resolve([]),
    [selected?.id, isTeam],
  );
  const members = useApi(
    () => selected && isTeam ? api.get<any[]>(`/storefront/admin/teams/${selected.id}/members`) : Promise.resolve([]),
    [selected?.id, isTeam],
  );
  const mealOrders = useApi(
    () => selected && isTeam ? api.get<any[]>(`/storefront/admin/teams/${selected.id}/meal-orders`) : Promise.resolve([]),
    [selected?.id, isTeam],
  );
  const summary = useApi(
    () => selected && isTeam ? api.get<any>(`/storefront/admin/teams/${selected.id}/summary`) : Promise.resolve(null),
    [selected?.id, isTeam],
  );
  const invoices = useApi(
    () => selected && isTeam ? api.get<any[]>(`/storefront/admin/teams/${selected.id}/invoices`) : Promise.resolve([]),
    [selected?.id, isTeam],
  );

  async function memberAction(memberAccountId: string, action: 'suspend' | 'reactivate') {
    if (!selected) return;
    setBusy(`${action}:${memberAccountId}`);
    setMessage(null);
    try {
      await api.post(`/storefront/admin/teams/${selected.id}/members/${memberAccountId}/${action}`);
      setMessage({ kind: 'ok', text: `Member ${action}d.` });
      members.refresh(); summary.refresh();
    } catch (err) {
      setMessage({ kind: 'err', text: err instanceof Error ? err.message : 'Action failed.' });
    } finally { setBusy(null); }
  }

  async function revokeInvite(inviteId: string) {
    if (!selected) return;
    setBusy(`revoke:${inviteId}`);
    setMessage(null);
    try {
      await api.delete(`/storefront/admin/teams/${selected.id}/invites/${inviteId}`);
      setMessage({ kind: 'ok', text: 'Invite revoked.' });
      invites.refresh();
    } catch (err) {
      setMessage({ kind: 'err', text: err instanceof Error ? err.message : 'Revoke failed.' });
    } finally { setBusy(null); }
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Storefront operations</h1>
        <p className="text-sm text-gray-500 mt-1">Tenant-admin visibility and control for storefront customer orders, templates, team invites, members, meal orders, summary, and invoices.</p>
      </div>
      {message && <div role={message.kind === 'ok' ? 'status' : 'alert'} className={`rounded-lg border p-3 text-sm ${message.kind === 'ok' ? 'border-green-200 bg-green-50 text-green-800' : 'border-red-200 bg-red-50 text-red-700'}`}>{message.text}</div>}
      {accounts.loading && <LoadingSpinner message="Loading storefront accounts..." />}
      {accounts.error && <ErrorBanner error={accounts.error} onRetry={accounts.refresh} />}
      {!accounts.loading && !accounts.error && (
        <div className="grid gap-6 xl:grid-cols-[360px_1fr]">
          <section className="card space-y-2">
            <h2 className="font-semibold text-gray-900 flex items-center gap-2"><Store size={16}/> Customer accounts</h2>
            <div className="max-h-[70vh] overflow-auto divide-y divide-gray-100">
              {(accounts.data || []).map(a => (
                <button key={a.id} onClick={() => setSelectedId(a.id)} className={`w-full text-left py-3 px-2 rounded-sm ${selectedId === a.id ? 'bg-brand-50' : 'hover:bg-gray-50'}`}>
                  <div className="text-sm font-medium text-gray-900">{accountLabel(a)}</div>
                  <div className="text-xs text-gray-500">{a.entityType}{a.teamKind ? ` · ${a.teamKind}` : ''} · {a.status} · {a.email}</div>
                </button>
              ))}
              {(accounts.data || []).length === 0 && <EmptyState title="No storefront accounts" description="Approved storefront customer accounts will appear here." />}
            </div>
          </section>

          <section className="space-y-6">
            {!selected && <div className="card"><EmptyState title="Select an account" description="Choose a storefront customer account to inspect orders, templates, and team operations." /></div>}
            {selected && <>
              <div className="card">
                <h2 className="font-semibold text-gray-900">{accountLabel(selected)}</h2>
                <p className="text-sm text-gray-500">{selected.entityType}{selected.teamKind ? ` · ${selected.teamKind}` : ''} · {selected.status} · {selected.email}{selected.contractEntityId ? ` · Entity ${selected.contractEntityId}` : ''}</p>
              </div>

              <div className="card space-y-3">
                <h3 className="font-semibold text-gray-900 flex items-center gap-2"><ShoppingBag size={16}/> Orders</h3>
                {orders.loading ? <LoadingSpinner /> : orders.error ? <ErrorBanner error={orders.error} onRetry={orders.refresh} /> : (
                  <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Order</th><th>Status</th><th>Fulfillment</th><th>Placed</th><th>Total</th><th>Payment</th></tr></thead><tbody className="divide-y divide-gray-100">
                    {(orders.data || []).map((o: any) => <tr key={o.id}><td className="py-2">{o.orderNumber || o.id}</td><td>{o.status}</td><td>{o.fulfillmentType}</td><td>{o.placedAt ? new Date(o.placedAt).toLocaleString() : '—'}</td><td>{o.total ?? '—'}</td><td>{o.paymentStatus}</td></tr>)}
                    {(orders.data || []).length === 0 && <tr><td colSpan={6} className="py-3 text-gray-500">No orders.</td></tr>}
                  </tbody></table></div>
                )}
              </div>

              <div className="card space-y-3">
                <h3 className="font-semibold text-gray-900 flex items-center gap-2"><FileText size={16}/> Templates</h3>
                {templates.loading ? <LoadingSpinner /> : templates.error ? <ErrorBanner error={templates.error} onRetry={templates.refresh} /> : (
                  <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Name</th><th>Fulfillment</th><th>Days</th><th>Active</th><th>Last placed</th></tr></thead><tbody className="divide-y divide-gray-100">
                    {(templates.data || []).map((t: any) => <tr key={t.id}><td className="py-2">{t.name}</td><td>{t.fulfillmentType}</td><td>{t.activeDays}</td><td>{t.isActive ? 'Yes' : 'No'}</td><td>{t.lastPlacedAt ? new Date(t.lastPlacedAt).toLocaleString() : '—'}</td></tr>)}
                    {(templates.data || []).length === 0 && <tr><td colSpan={5} className="py-3 text-gray-500">No templates.</td></tr>}
                  </tbody></table></div>
                )}
              </div>

              {isTeam && <>
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900 flex items-center gap-2"><Users size={16}/> Team summary</h3>
                  {summary.loading ? <LoadingSpinner /> : summary.error ? <ErrorBanner error={summary.error} onRetry={summary.refresh} /> : summary.data ? (
                    <div className="grid gap-3 sm:grid-cols-4 text-sm">
                      <div><div className="text-gray-500">Entity</div><div className="font-medium">{summary.data.entityName || '—'}</div></div>
                      <div><div className="text-gray-500">Status</div><div className="font-medium">{summary.data.entityStatus || '—'}</div></div>
                      <div><div className="text-gray-500">Active members</div><div className="font-medium">{summary.data.activeMembers}</div></div>
                      <div><div className="text-gray-500">Upcoming meal orders</div><div className="font-medium">{summary.data.upcomingMealOrders}</div></div>
                    </div>
                  ) : <div className="text-sm text-gray-500">No summary.</div>}
                </div>

                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900 flex items-center gap-2"><Users size={16}/> Team members</h3>
                  {members.loading ? <LoadingSpinner /> : members.error ? <ErrorBanner error={members.error} onRetry={members.refresh} /> : (
                    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Name</th><th>Email</th><th>Role</th><th>Status</th><th>Actions</th></tr></thead><tbody className="divide-y divide-gray-100">
                      {(members.data || []).map((m: any) => <tr key={m.accountId}><td className="py-2">{[m.firstName, m.lastName].filter(Boolean).join(' ') || '—'}</td><td>{m.email}</td><td>{m.teamRole}</td><td>{m.status}{m.isActive ? '' : ' (inactive)'}</td><td className="space-x-2">{m.teamRole !== 'Admin' && (m.isActive ? <button className="text-red-700 hover:underline" disabled={busy===`suspend:${m.accountId}`} onClick={() => void memberAction(m.accountId, 'suspend')}>Suspend</button> : <button className="text-brand-700 hover:underline" disabled={busy===`reactivate:${m.accountId}`} onClick={() => void memberAction(m.accountId, 'reactivate')}>Reactivate</button>)}</td></tr>)}
                      {(members.data || []).length === 0 && <tr><td colSpan={5} className="py-3 text-gray-500">No members.</td></tr>}
                    </tbody></table></div>
                  )}
                </div>

                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900 flex items-center gap-2"><ShieldAlert size={16}/> Team invites</h3>
                  {invites.loading ? <LoadingSpinner /> : invites.error ? <ErrorBanner error={invites.error} onRetry={invites.refresh} /> : (
                    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Label</th><th>Email</th><th>Expires</th><th>Uses</th><th>Active</th><th>Action</th></tr></thead><tbody className="divide-y divide-gray-100">
                      {(invites.data || []).map((i: any) => <tr key={i.id}><td className="py-2">{i.label || '—'}</td><td>{i.invitedEmail || '—'}</td><td>{i.expiresAt ? new Date(i.expiresAt).toLocaleString() : '—'}</td><td>{i.currentUses}{i.maxUses ? `/${i.maxUses}` : ''}</td><td>{i.isActive ? 'Yes' : 'No'}</td><td>{i.isActive && <button className="text-red-700 hover:underline" disabled={busy===`revoke:${i.id}`} onClick={() => void revokeInvite(i.id)}>Revoke</button>}</td></tr>)}
                      {(invites.data || []).length === 0 && <tr><td colSpan={6} className="py-3 text-gray-500">No invites.</td></tr>}
                    </tbody></table></div>
                  )}
                </div>

                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900 flex items-center gap-2"><CalendarClock size={16}/> Meal orders</h3>
                  {mealOrders.loading ? <LoadingSpinner /> : mealOrders.error ? <ErrorBanner error={mealOrders.error} onRetry={mealOrders.refresh} /> : (
                    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Date</th><th>Meal</th><th>Item</th><th>Qty</th><th>Status</th></tr></thead><tbody className="divide-y divide-gray-100">
                      {(mealOrders.data || []).map((o: any) => <tr key={o.id}><td className="py-2">{o.mealDate}</td><td>{o.mealType}</td><td>{o.menuItemName}</td><td>{o.quantity}</td><td>{o.status}</td></tr>)}
                      {(mealOrders.data || []).length === 0 && <tr><td colSpan={5} className="py-3 text-gray-500">No meal orders.</td></tr>}
                    </tbody></table></div>
                  )}
                </div>

                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900 flex items-center gap-2"><ReceiptText size={16}/> Invoices</h3>
                  {invoices.loading ? <LoadingSpinner /> : invoices.error ? <ErrorBanner error={invoices.error} onRetry={invoices.refresh} /> : (
                    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Invoice</th><th>Amount</th><th>Status</th><th>Due</th><th>Period</th></tr></thead><tbody className="divide-y divide-gray-100">
                      {(invoices.data || []).map((i: any) => <tr key={i.id}><td className="py-2">{i.invoiceNumber || i.id}</td><td>{i.currency} {i.amount}</td><td>{i.status}</td><td>{i.dueDate || '—'}</td><td>{i.periodFrom || '—'} – {i.periodTo || '—'}</td></tr>)}
                      {(invoices.data || []).length === 0 && <tr><td colSpan={5} className="py-3 text-gray-500">No invoices.</td></tr>}
                    </tbody></table></div>
                  )}
                </div>
              </>}
            </>}
          </section>
        </div>
      )}
    </div>
  );
}
