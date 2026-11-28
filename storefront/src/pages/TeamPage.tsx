import { useEffect, useState } from 'react';
import { Link, useHref, useNavigate } from 'react-router-dom';
import { api } from '../lib/api';

interface Invite {
  id: string; label: string | null; invitedEmail: string | null;
  expiresAt: string; maxUses: number | null; currentUses: number; isActive: boolean;
}
interface Member {
  accountId: string; email: string; firstName: string | null; lastName: string | null;
  teamRole: string; status: string; isActive: boolean;
}
interface Summary {
  teamName: string; billingMode: string; currency: string; creditBalance: number;
  groupBudget: number; allocatedMemberBudget: number; allocationsConfigured: boolean;
  activeMembers: number; upcomingOrders: number;
  recentLedger: { at: string; type: string; amount: number; runningBalance: number; description: string | null }[];
}
interface Invoice {
  id: string; invoiceNumber: string; amount: number; currency: string; status: string; dueDate: string | null;
}
interface MemberAllocation {
  accountId: string; memberId: string; email: string; name: string; isActive: boolean;
  budget: number | null; mealCountLimit: number | null; allowancePeriod: string | null;
}
interface BudgetAllocations {
  groupBudget: number; allocatedBudget: number; currency: string; isConfigured: boolean;
  members: MemberAllocation[];
}
interface OrderRequest {
  id: string; memberId: string; memberName: string; memberEmail: string;
  mealDate: string; mealType: string; menuItemName: string; quantity: number;
  totalPrice: number; status: string; createdAt: string;
}
interface AllocationDraft {
  accountId: string; budget: string; mealCountLimit: string; allowancePeriod: string;
}

/**
 * Team admin page: invite people into the team's ContractEntity and see
 * who has joined. Backed by StorefrontTeamController; the server rejects
 * non-admin callers (403), this page just shows that message.
 */
export function TeamPage() {
  const navigate = useNavigate();
  const joinPath = useHref('/join');
  const [invites, setInvites] = useState<Invite[]>([]);
  const [members, setMembers] = useState<Member[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [newLink, setNewLink] = useState<string | null>(null);
  const [inviteCopied, setInviteCopied] = useState(false);
  const [label, setLabel] = useState('');
  const [invitedEmail, setInvitedEmail] = useState('');
  const [busy, setBusy] = useState(false);
  const [summary, setSummary] = useState<Summary | null>(null);
  const [invoices, setInvoices] = useState<Invoice[]>([]);
  const [budgetAllocations, setBudgetAllocations] = useState<BudgetAllocations | null>(null);
  const [allocationDrafts, setAllocationDrafts] = useState<AllocationDraft[]>([]);
  const [orderRequests, setOrderRequests] = useState<OrderRequest[]>([]);
  const [savingAllocations, setSavingAllocations] = useState(false);

  async function load() {
    try {
      const [i, m, s, inv, allocationData, requestData] = await Promise.all([
        api.get<Invite[]>('/team/invites'),
        api.get<Member[]>('/team/members'),
        api.get<Summary>('/team/summary'),
        api.get<Invoice[]>('/team/invoices'),
        api.get<BudgetAllocations>('/team/member-allocations'),
        api.get<OrderRequest[]>('/team/order-requests?wholeTeam=true'),
      ]);
      setInvites(i); setMembers(m); setSummary(s); setInvoices(inv);
      setBudgetAllocations(allocationData);
      setAllocationDrafts(allocationData.members.filter((member) => member.isActive).map((member) => ({
        accountId: member.accountId,
        budget: member.budget?.toString() ?? '',
        mealCountLimit: member.mealCountLimit?.toString() ?? '',
        allowancePeriod: member.allowancePeriod?.toLowerCase() ?? 'monthly',
      })));
      setOrderRequests(requestData);
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Could not load your team.';
      // Regular members have no admin tools — send them to meal ordering.
      if (/administrator|team accounts/i.test(msg)) { navigate('/team/order', { replace: true }); return; }
      setError(msg);
    }
  }
  useEffect(() => { load(); }, []);

  async function createInvite(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null); setNewLink(null);
    try {
      const r = await api.post<{ token: string }>('/team/invites', {
        label: label || null, invitedEmail: invitedEmail.trim(), expiresInDays: 7,
      });
      const inviteUrl = new URL(joinPath, window.location.origin);
      inviteUrl.searchParams.set('token', r.token);
      setNewLink(inviteUrl.href);
      setInviteCopied(false);
      setLabel(''); setInvitedEmail('');
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not create the invite.');
    } finally { setBusy(false); }
  }

  async function copyInviteLink() {
    if (!newLink) return;
    try {
      await navigator.clipboard.writeText(newLink);
      setInviteCopied(true);
      setError(null);
    } catch {
      setError('Could not copy the invite link. Check clipboard permissions and try again.');
    }
  }

  async function setActive(accountId: string, active: boolean) {
    setError(null);
    try { await api.post(`/team/members/${accountId}/${active ? 'reactivate' : 'suspend'}`); await load(); }
    catch (err) { setError(err instanceof Error ? err.message : 'Could not update that member.'); }
  }

  async function revoke(id: string) {
    try { await api.request(`/team/invites/${id}`, { method: 'DELETE' }); await load(); }
    catch (err) { setError(err instanceof Error ? err.message : 'Could not revoke.'); }
  }

  function updateAllocation(accountId: string, field: keyof Omit<AllocationDraft, 'accountId'>, value: string) {
    setAllocationDrafts((drafts) => drafts.map((draft) =>
      draft.accountId === accountId ? { ...draft, [field]: value } : draft));
  }

  const draftBudgetTotalCents = allocationDrafts.reduce((sum, draft) =>
    sum + Math.round((Number(draft.budget) || 0) * 100), 0);
  const groupBudgetCents = Math.round((budgetAllocations?.groupBudget ?? 0) * 100);
  const budgetTotalMatches = !!budgetAllocations && draftBudgetTotalCents === groupBudgetCents;

  async function saveAllocations(e: React.FormEvent) {
    e.preventDefault();
    if (!budgetTotalMatches) return;
    setSavingAllocations(true);
    setError(null);
    try {
      await api.request<BudgetAllocations>('/team/member-allocations', {
        method: 'PUT',
        body: JSON.stringify({
          allocations: allocationDrafts.map((draft) => ({
            accountId: draft.accountId,
            budget: Number(draft.budget),
            mealCountLimit: Number(draft.mealCountLimit),
            allowancePeriod: draft.allowancePeriod,
          })),
        }),
      }).then((updated) => {
        setBudgetAllocations(updated);
        setSummary((current) => current ? {
          ...current,
          allocatedMemberBudget: updated.allocatedBudget,
          allocationsConfigured: updated.isConfigured,
        } : current);
      });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save member allocations.');
    } finally { setSavingAllocations(false); }
  }

  async function reviewOrderRequest(id: string, action: 'approve' | 'decline') {
    setError(null);
    try {
      await api.post(`/team/order-requests/${id}/${action}`, action === 'decline' ? { reason: null } : undefined);
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not review this meal request.');
    }
  }

  return (
    <div className="max-w-2xl mx-auto px-4 sm:px-6 py-6">
      <div className="flex items-center justify-between mb-6">
        <h1 className="text-xl font-semibold">My team</h1>
        <div className="flex flex-wrap justify-end gap-3 text-sm">
          <Link to="/team/order" className="text-brand-600 font-medium">Order meals</Link>
          <Link to="/communications" className="text-brand-600">Communication preferences</Link>
          <Link to="/" className="text-brand-600">Back to menu</Link>
        </div>
      </div>
      {error && <p role="alert" className="mb-4 text-sm">{error}</p>}

      {summary && (
        <section className="mb-8 grid grid-cols-2 gap-3 text-center sm:grid-cols-4">
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Credit</p><p className="font-semibold">{summary.creditBalance.toFixed(2)} {summary.currency}</p></div>
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Group budget</p><p className="font-semibold">{summary.groupBudget.toFixed(2)} {summary.currency}</p></div>
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Active members</p><p className="font-semibold">{summary.activeMembers}</p></div>
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Upcoming orders</p><p className="font-semibold">{summary.upcomingOrders}</p></div>
        </section>
      )}

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Member allowances</h2>
        {budgetAllocations && (
          <form onSubmit={saveAllocations} className="space-y-4 rounded-2xl border bg-white p-4 shadow-sm sm:p-5">
            <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
              <p>Allocate the full group budget across active members.</p>
              <p className={budgetTotalMatches ? 'font-medium text-green-700' : 'font-medium text-amber-700'}>
                {(draftBudgetTotalCents / 100).toFixed(2)} / {budgetAllocations.groupBudget.toFixed(2)} {budgetAllocations.currency}
              </p>
            </div>
            {allocationDrafts.length === 0 ? <p className="text-sm text-gray-500">Add members before assigning allowances.</p> : (
              <div className="space-y-3">
                {allocationDrafts.map((draft) => {
                  const member = budgetAllocations.members.find((item) => item.accountId === draft.accountId);
                  return (
                    <fieldset key={draft.accountId} className="grid gap-3 border-b pb-3 last:border-0 sm:grid-cols-[minmax(0,1.3fr)_1fr_1fr_1fr] sm:items-end">
                      <legend className="sr-only">{member?.name ?? member?.email}</legend>
                      <div className="min-w-0">
                        <p className="font-medium">{member?.name}</p>
                        <p className="break-all text-xs text-gray-500">{member?.email}</p>
                      </div>
                      <label className="block text-xs text-gray-600">
                        Budget ({budgetAllocations.currency})
                        <input type="number" min="0" step="0.01" required value={draft.budget}
                          onChange={(event) => updateAllocation(draft.accountId, 'budget', event.target.value)}
                          className="mt-1 w-full rounded-lg border px-3 py-2 text-sm text-gray-900" />
                      </label>
                      <label className="block text-xs text-gray-600">
                        Meals per period
                        <input type="number" min="1" step="1" required value={draft.mealCountLimit}
                          onChange={(event) => updateAllocation(draft.accountId, 'mealCountLimit', event.target.value)}
                          className="mt-1 w-full rounded-lg border px-3 py-2 text-sm text-gray-900" />
                      </label>
                      <label className="block text-xs text-gray-600">
                        Reset period
                        <select value={draft.allowancePeriod}
                          onChange={(event) => updateAllocation(draft.accountId, 'allowancePeriod', event.target.value)}
                          className="mt-1 w-full rounded-lg border px-3 py-2 text-sm text-gray-900">
                          <option value="daily">Daily</option><option value="weekly">Weekly</option><option value="monthly">Monthly</option>
                        </select>
                      </label>
                    </fieldset>
                  );
                })}
              </div>
            )}
            <p className="text-xs text-gray-500">A member’s allowance resets on the selected cadence. Pending requests reserve both budget and meals.</p>
            <button type="submit" disabled={savingAllocations || !budgetTotalMatches || allocationDrafts.length === 0}
              className="rounded-lg bg-brand-600 px-4 py-2 font-medium text-white disabled:opacity-50">
              {savingAllocations ? 'Saving…' : 'Save allocations'}
            </button>
          </form>
        )}
      </section>

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Meal requests for approval</h2>
        {orderRequests.filter((request) => request.status === 'AWAITING_APPROVAL').length === 0
          ? <p className="text-sm text-gray-500">No requests need review.</p>
          : <div className="space-y-2">
            {orderRequests.filter((request) => request.status === 'AWAITING_APPROVAL').map((request) => (
              <div key={request.id} className="flex flex-wrap items-center justify-between gap-3 rounded-xl border p-3 text-sm">
                <div>
                  <p className="font-medium">{request.memberName} · {request.menuItemName} × {request.quantity}</p>
                  <p className="text-xs text-gray-500">{request.memberEmail} · {request.mealDate} · {request.mealType}</p>
                  <p className="text-xs text-gray-500">{request.totalPrice.toFixed(2)} {summary?.currency}</p>
                </div>
                <div className="flex gap-2">
                  <button type="button" onClick={() => void reviewOrderRequest(request.id, 'approve')}
                    className="rounded-lg bg-brand-600 px-3 py-1.5 text-white">Approve</button>
                  <button type="button" onClick={() => void reviewOrderRequest(request.id, 'decline')}
                    className="rounded-lg border px-3 py-1.5">Decline</button>
                </div>
              </div>
            ))}
          </div>}
      </section>

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Invite someone</h2>
        <form onSubmit={createInvite} className="space-y-3 rounded-2xl border bg-white p-4 shadow-sm sm:p-5">
          <input className="w-full border rounded-lg px-3 py-2" placeholder="Member name or label — optional"
            value={label} onChange={(e) => setLabel(e.target.value)} maxLength={100} />
          <input type="email" className="w-full border rounded-lg px-3 py-2" placeholder="Member email (one-time enrollment link)"
            value={invitedEmail} onChange={(e) => setInvitedEmail(e.target.value)} required />
          <button disabled={busy} className="bg-brand-600 text-white rounded-lg px-4 py-2 font-medium disabled:opacity-50">
            {busy ? 'Creating…' : 'Create member link'}
          </button>
        </form>
        {newLink && (
          <div className="mt-4 rounded-lg bg-green-50 p-3 text-sm break-all">
            <p className="text-green-700 mb-1">Share this link — it is shown only once:</p>
            <code>{newLink}</code>
            <button type="button" className="block mt-2 text-brand-600" onClick={() => void copyInviteLink()}>{inviteCopied ? 'Copied' : 'Copy'}</button>
          </div>
        )}
      </section>

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Invites</h2>
        {invites.length === 0 ? <p className="text-sm text-gray-500">No invites yet.</p> : (
          <div className="space-y-2">
            {invites.map((i) => (
              <div key={i.id} className="border rounded-xl p-3 flex items-center justify-between gap-3 text-sm">
                <div>
                  <p className="font-medium">{i.label ?? i.invitedEmail ?? 'Open invite'}</p>
                  <p className="text-xs text-gray-500">
                    {i.currentUses}/{i.maxUses ?? '∞'} used · expires {new Date(i.expiresAt).toLocaleDateString()}
                    {i.maxUses !== null && i.currentUses >= i.maxUses ? ' · used' : !i.isActive && ' · revoked'}
                  </p>
                </div>
                {i.isActive && (i.maxUses === null || i.currentUses < i.maxUses)
                  && <button onClick={() => revoke(i.id)} className="text-gray-500 border rounded-lg px-3 py-1">Revoke</button>}
              </div>
            ))}
          </div>
        )}
      </section>

      <section>
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Members</h2>
        <div className="space-y-2">
          {members.map((m) => (
            <div key={m.accountId} className="border rounded-xl p-3 flex items-center justify-between text-sm">
              <div>
                <p className="font-medium">{[m.firstName, m.lastName].filter(Boolean).join(' ') || m.email}</p>
                <p className="text-xs text-gray-500">{m.email}</p>
              </div>
              <div className="flex items-center gap-3">
                <span className="text-xs text-gray-600">{m.teamRole}{!m.isActive && ' · suspended'}</span>
                {m.teamRole === 'Member' && (
                  <button onClick={() => setActive(m.accountId, !m.isActive)} className="text-xs border rounded-lg px-2 py-1 text-gray-600">
                    {m.isActive ? 'Suspend' : 'Reactivate'}
                  </button>
                )}
              </div>
            </div>
          ))}
        </div>
      </section>

      {invoices.length > 0 && (
        <section className="mt-8">
          <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Invoices</h2>
          <div className="space-y-2">
            {invoices.map((i) => (
              <div key={i.id} className="border rounded-xl p-3 flex items-center justify-between text-sm">
                <span>{i.invoiceNumber}{i.dueDate && <span className="text-xs text-gray-500"> · due {i.dueDate}</span>}</span>
                <span>{i.amount.toFixed(2)} {i.currency} · {i.status}</span>
              </div>
            ))}
          </div>
        </section>
      )}

      {summary && summary.recentLedger.length > 0 && (
        <section className="mt-8">
          <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Recent credit activity</h2>
          <div className="space-y-2">
            {summary.recentLedger.map((l, idx) => (
              <div key={idx} className="border rounded-xl p-3 flex items-center justify-between text-sm">
                <span>{l.description ?? l.type}<span className="block text-xs text-gray-500">{new Date(l.at).toLocaleDateString()}</span></span>
                <span className={l.amount < 0 ? 'text-red-600' : 'text-green-700'}>{l.amount.toFixed(2)}</span>
              </div>
            ))}
          </div>
        </section>
      )}
    </div>
  );
}
