import { useState } from 'react';
import { CheckCircle2, XCircle, FileText, ChevronDown, ChevronUp, UserCheck } from 'lucide-react';
import { api } from '../../lib/api';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';

type Status = 'PendingApproval' | 'Approved' | 'Rejected' | 'Suspended';
type StatusFilter = Status | 'All';

interface Registration {
  id: string;
  entityType: 'Individual' | 'Team';
  teamKind: 'Institution' | 'Group' | null;
  email: string;
  phone: string | null;
  firstName: string | null;
  lastName: string | null;
  teamName: string | null;
  adminName: string | null;
  kycKybData: Record<string, unknown> | null;
  status: Status;
  rejectedReason: string | null;
  createdAt: string;
}

interface RegistrationFile {
  id: string;
  documentType: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  createdAt: string;
}

interface RegistrationDocument {
  id: string;
  documentType: string;
  fileUploadId: string;
  createdAt: string;
}

const STATUS_TABS: { value: StatusFilter; label: string }[] = [
  { value: 'PendingApproval', label: 'Pending' },
  { value: 'Approved', label: 'Approved' },
  { value: 'Rejected', label: 'Rejected' },
  { value: 'Suspended', label: 'Suspended' },
  { value: 'All', label: 'All' },
];

/**
 * Tenant-admin review of storefront customer registrations (KYC for
 * individuals, KYB for teams). Backed by StorefrontRegistrationsController
 * (Owner/Manager only). Approving provisions the account (and, for teams,
 * its ContractEntity) and emails/SMSes the temporary credentials.
 * Surfaces uploaded registration files and legacy document attachments for review.
 */
export function StorefrontRegistrationsPage() {
  const [status, setStatus] = useState<StatusFilter>('PendingApproval');
  const [openId, setOpenId] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [rejectingId, setRejectingId] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [message, setMessage] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const { data, loading, error, refresh } = useApi(
    () => api.get<Registration[]>(`/storefront/registrations${status === 'All' ? '' : `?status=${status}`}`),
    [status],
  );

  async function approve(r: Registration) {
    setBusyId(r.id);
    setMessage(null);
    try {
      await api.post(`/storefront/registrations/${r.id}/approve`);
      setMessage({ kind: 'ok', text: `${label(r)} approved. Login details were sent.` });
      setOpenId(null);
      refresh();
    } catch (err) {
      setMessage({ kind: 'err', text: err instanceof Error ? err.message : 'Approval failed.' });
    } finally {
      setBusyId(null);
    }
  }

  async function reject(r: Registration) {
    if (!reason.trim()) return;
    setBusyId(r.id);
    setMessage(null);
    try {
      await api.post(`/storefront/registrations/${r.id}/reject`, { reason: reason.trim() });
      setMessage({ kind: 'ok', text: `${label(r)} rejected.` });
      setRejectingId(null);
      setReason('');
      setOpenId(null);
      refresh();
    } catch (err) {
      setMessage({ kind: 'err', text: err instanceof Error ? err.message : 'Rejection failed.' });
    } finally {
      setBusyId(null);
    }
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Storefront registrations</h1>
        <p className="text-sm text-gray-500 mt-1">
          Review customers who signed up on your storefront. Approving sends them their login details.
        </p>
      </div>

      <div className="flex gap-2 border-b">
        {STATUS_TABS.map((t) => (
          <button
            key={t.value}
            onClick={() => { setStatus(t.value); setOpenId(null); }}
            className={`px-4 py-2 text-sm font-medium -mb-px border-b-2 ${
              status === t.value ? 'border-brand-600 text-brand-700' : 'border-transparent text-gray-500 hover:text-gray-700'
            }`}
          >
            {t.label}
          </button>
        ))}
      </div>

      {message && (
        <div className={`rounded-lg px-4 py-3 text-sm ${message.kind === 'ok' ? 'bg-green-50 text-green-700' : 'bg-red-50 text-red-700'}`}>
          {message.text}
        </div>
      )}

      {loading ? <LoadingSpinner message="Loading registrations…" />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : !data || data.length === 0 ? (
          <EmptyState icon={<UserCheck size={40} className="text-gray-300" />} title="Nothing here" description="No registrations with this status." />
        ) : (
          <div className="space-y-3">
            {data.map((r) => {
              const open = openId === r.id;
              return (
                <div key={r.id} className="bg-white border rounded-xl">
                  <button className="w-full flex items-center justify-between gap-3 p-4 text-left" onClick={() => setOpenId(open ? null : r.id)}>
                    <div>
                      <div className="flex items-center gap-2">
                      <p className="font-medium text-gray-900">{label(r)}</p>
                      <span className={`text-xs px-2 py-0.5 rounded-full ${r.status === 'Approved' ? 'bg-green-100 text-green-700' : r.status === 'Rejected' ? 'bg-red-100 text-red-700' : r.status === 'Suspended' ? 'bg-amber-100 text-amber-700' : 'bg-gray-100 text-gray-700'}`}>{r.status}</span>
                    </div>
                      <p className="text-xs text-gray-500">
                        {r.entityType === 'Team' ? (r.teamKind === 'Institution' ? 'Institution' : 'Group') : 'Individual'} · {r.email} · {new Date(r.createdAt).toLocaleDateString()}
                      </p>
                    </div>
                    {open ? <ChevronUp size={18} className="text-gray-400" /> : <ChevronDown size={18} className="text-gray-400" />}
                  </button>

                  {open && (
                    <div className="border-t p-4 space-y-4">
                      <dl className="grid grid-cols-1 sm:grid-cols-2 gap-x-6 gap-y-2 text-sm">
                        <Field k="Email" v={r.email} />
                        <Field k="Phone" v={r.phone} />
                        {r.entityType === 'Team' && <Field k="Admin name" v={r.adminName} />}
                        {Object.entries(r.kycKybData ?? {}).map(([k, v]) => (
                          <Field key={k} k={humanize(k)} v={typeof v === 'string' ? v : JSON.stringify(v)} />
                        ))}
                        {r.rejectedReason && <Field k="Rejection reason" v={r.rejectedReason} />}
                      </dl>

                      <Documents registrationId={r.id} />
                      <LegacyDocuments registrationId={r.id} />

                      {r.status === 'PendingApproval' && (
                        rejectingId === r.id ? (
                          <div className="space-y-2">
                            <textarea
                              className="w-full border rounded-lg px-3 py-2 text-sm"
                              rows={2} maxLength={1000} placeholder="Reason (shown to the applicant's team, required)"
                              value={reason} onChange={(e) => setReason(e.target.value)}
                            />
                            <div className="flex gap-2">
                              <button disabled={busyId === r.id || !reason.trim()} onClick={() => reject(r)}
                                className="px-4 py-2 rounded-lg bg-red-600 text-white text-sm disabled:opacity-50">Confirm rejection</button>
                              <button onClick={() => { setRejectingId(null); setReason(''); }} className="px-4 py-2 rounded-lg border text-sm">Cancel</button>
                            </div>
                          </div>
                        ) : (
                          <div className="flex gap-2">
                            <button disabled={busyId === r.id} onClick={() => approve(r)}
                              className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-brand-600 text-white text-sm disabled:opacity-50">
                              <CheckCircle2 size={16} /> {busyId === r.id ? 'Working…' : 'Approve'}
                            </button>
                            <button onClick={() => setRejectingId(r.id)}
                              className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg border text-sm text-red-600">
                              <XCircle size={16} /> Reject
                            </button>
                          </div>
                        )
                      )}
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        )}
    </div>
  );
}

function Documents({ registrationId }: { registrationId: string }) {
  const { data, loading, error } = useApi(
    () => api.get<RegistrationFile[]>(`/storefront/registrations/${registrationId}/files`),
    [registrationId],
  );
  const [dlError, setDlError] = useState<string | null>(null);

  // The download endpoint needs the staff bearer token, so a plain <a href>
  // won't work — fetch it as a blob and hand that to the browser.
  async function download(f: RegistrationFile) {
    setDlError(null);
    try {
      const res = await fetch(`/api/v1/storefront/registrations/${registrationId}/files/${f.id}`, {
        headers: { Authorization: `Bearer ${api.getToken() ?? ''}` },
      });
      if (!res.ok) throw new Error(`Download failed (${res.status})`);
      const url = URL.createObjectURL(await res.blob());
      const a = document.createElement('a');
      a.href = url;
      a.download = f.fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(url), 10_000);
    } catch (err) {
      setDlError(err instanceof Error ? err.message : 'Download failed.');
    }
  }

  return (
    <div>
      <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 mb-2">Uploaded documents</p>
      {loading ? <p className="text-sm text-gray-400">Loading…</p>
        : error ? <p className="text-sm text-red-600">{error}</p>
        : !data || data.length === 0 ? <p className="text-sm text-gray-500">No uploaded document files.</p>
        : (
          <ul className="space-y-1">
            {data.map((f) => (
              <li key={f.id} className="flex items-center justify-between text-sm border rounded-lg px-3 py-2">
                <span className="flex items-center gap-2"><FileText size={16} className="text-gray-400" />
                  {humanize(f.documentType)} — {f.fileName} <span className="text-xs text-gray-400">({Math.max(1, Math.round(f.sizeBytes / 1024))} KB)</span>
                </span>
                <button onClick={() => download(f)} className="text-brand-600 text-sm">Download</button>
              </li>
            ))}
          </ul>
        )}
      {dlError && <p role="alert" className="text-sm text-red-600 mt-1">{dlError}</p>}
    </div>
  );
}

function LegacyDocuments({ registrationId }: { registrationId: string }) {
  const { data, loading, error } = useApi(
    () => api.get<RegistrationDocument[]>(`/storefront/registrations/${registrationId}/documents`),
    [registrationId],
  );

  return (
    <div>
      <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 mb-2">Linked attachments</p>
      {loading ? <p className="text-sm text-gray-400">Loading…</p>
        : error ? <p className="text-sm text-red-600">{error}</p>
        : !data || data.length === 0 ? <p className="text-sm text-gray-500">No linked document attachments.</p>
        : (
          <ul className="space-y-1">
            {data.map((d) => (
              <li key={d.id} className="flex items-center justify-between text-sm border rounded-lg px-3 py-2">
                <span className="flex items-center gap-2"><FileText size={16} className="text-gray-400" />
                  {humanize(d.documentType)} <span className="text-xs text-gray-400">({d.fileUploadId.slice(0, 8)}… · {new Date(d.createdAt).toLocaleDateString()})</span>
                </span>
              </li>
            ))}
          </ul>
        )}
    </div>
  );
}

function Field({ k, v }: { k: string; v: string | null | undefined }) {
  return (
    <div>
      <dt className="text-xs text-gray-500">{k}</dt>
      <dd className="text-gray-900 wrap-break-word">{v || '—'}</dd>
    </div>
  );
}

function label(r: Registration) {
  return r.entityType === 'Team' ? (r.teamName ?? r.email) : [r.firstName, r.lastName].filter(Boolean).join(' ') || r.email;
}

function humanize(s: string) {
  return s.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[_-]/g, ' ').replace(/^./, (c) => c.toUpperCase());
}
