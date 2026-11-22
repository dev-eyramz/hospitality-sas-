import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../lib/api';

interface Invite {
  id: string; label: string | null; invitedEmail: string | null;
  expiresAt: string; maxUses: number | null; currentUses: number; isActive: boolean;
}
interface Member {
  accountId: string; email: string; firstName: string | null; lastName: string | null;
  teamRole: string; status: string; isActive: boolean;
}

/**
 * Team admin page: invite people into the team's ContractEntity and see
 * who has joined. Backed by StorefrontTeamController; the server rejects
 * non-admin callers (403), this page just shows that message.
 */
export function TeamPage() {
  const [invites, setInvites] = useState<Invite[]>([]);
  const [members, setMembers] = useState<Member[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [newLink, setNewLink] = useState<string | null>(null);
  const [label, setLabel] = useState('');
  const [invitedEmail, setInvitedEmail] = useState('');
  const [busy, setBusy] = useState(false);

  async function load() {
    try {
      const [i, m] = await Promise.all([
        api.get<Invite[]>('/team/invites'),
        api.get<Member[]>('/team/members'),
      ]);
      setInvites(i); setMembers(m);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load your team.');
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
      setNewLink(`${window.location.origin}/join?token=${encodeURIComponent(r.token)}`);
      setLabel(''); setInvitedEmail('');
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not create the invite.');
    } finally { setBusy(false); }
  }

  async function revoke(id: string) {
    try { await api.request(`/team/invites/${id}`, { method: 'DELETE' }); await load(); }
    catch (err) { setError(err instanceof Error ? err.message : 'Could not revoke.'); }
  }

  return (
    <div className="max-w-2xl mx-auto px-4 sm:px-6 py-6">
      <div className="flex items-center justify-between mb-6">
        <h1 className="text-xl font-semibold">My team</h1>
        <Link to="/" className="text-sm text-brand-600">Back to menu</Link>
      </div>
      {error && <p className="text-sm text-red-600 mb-4">{error}</p>}

      <section className="mb-8">
        <h2 className="text-sm font-semibold text-gray-500 uppercase tracking-wide mb-3">Invite someone</h2>
        <form onSubmit={createInvite} className="space-y-3">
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
            <button className="block mt-2 text-brand-600" onClick={() => navigator.clipboard?.writeText(newLink)}>Copy</button>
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
              <span className="text-xs text-gray-600">{m.teamRole}</span>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
