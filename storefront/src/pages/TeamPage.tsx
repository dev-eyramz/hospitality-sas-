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
  activeMembers: number; upcomingOrders: number;
  recentLedger: { at: string; type: string; amount: number; runningBalance: number; description: string | null }[];
}
interface Invoice {
  id: string; invoiceNumber: string; amount: number; currency: string; status: string; dueDate: string | null;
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

  async function load() {
    try {
      const [i, m, s, inv] = await Promise.all([
        api.get<Invite[]>('/team/invites'),
        api.get<Member[]>('/team/members'),
        api.get<Summary>('/team/summary'),
        api.get<Invoice[]>('/team/invoices'),
      ]);
      setInvites(i); setMembers(m); setSummary(s); setInvoices(inv);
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
        label: label || null, invitedEmail: invitedEmail || null, expiresInDays: 7, maxUses: invitedEmail ? 1 : 25,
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
        <section className="mb-8 grid grid-cols-1 gap-3 text-center sm:grid-cols-3">
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Credit</p><p className="font-semibold">{summary.creditBalance.toFixed(2)} {summary.currency}</p></div>
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Active members</p><p className="font-semibold">{summary.activeMembers}</p></div>
          <div className="border rounded-xl p-3"><p className="text-xs text-gray-500">Upcoming orders</p><p className="font-semibold">{summary.upcomingOrders}</p></div>
        </section>
      )}

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Invite someone</h2>
        <form onSubmit={createInvite} className="space-y-3 rounded-2xl border bg-white p-4 shadow-sm sm:p-5">
          <input className="w-full border rounded-lg px-3 py-2" placeholder="Label (e.g. Finance team) — optional"
            value={label} onChange={(e) => setLabel(e.target.value)} maxLength={100} />
          <input type="email" className="w-full border rounded-lg px-3 py-2" placeholder="Restrict to one email — optional"
            value={invitedEmail} onChange={(e) => setInvitedEmail(e.target.value)} />
          <button disabled={busy} className="bg-brand-600 text-white rounded-lg px-4 py-2 font-medium disabled:opacity-50">
            {busy ? 'Creating…' : 'Create invite link'}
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
                    {!i.isActive && ' · revoked'}
                  </p>
                </div>
                {i.isActive && <button onClick={() => revoke(i.id)} className="text-gray-500 border rounded-lg px-3 py-1">Revoke</button>}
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
