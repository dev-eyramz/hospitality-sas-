import { useState } from 'react';
import { DollarSign, FileText, Eye, Ban } from 'lucide-react';
import { payrollApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const statusBadge: Record<string, string> = {
  Draft: 'bg-gray-100 text-gray-800', Finalized: 'bg-blue-100 text-blue-800',
  Paid: 'bg-green-100 text-green-800', Voided: 'bg-red-100 text-red-700',
};

export function PayrollPage() {
  const { data: runs, loading, error, refresh } = useApi(() => payrollApi.listRuns());
  const [processing, setProcessing] = useState<string | null>(null);
  const [showCreate, setShowCreate] = useState(false);
  const [form, setForm] = useState({ periodStart: '', periodEnd: '' });
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [detailRunId, setDetailRunId] = useState<string | null>(null);
  const { data: detail, loading: detailLoading } = useApi(
    () => detailRunId ? payrollApi.getRun(detailRunId) : Promise.resolve(null),
    [detailRunId]
  );

  const handleCreateRun = async () => {
    if (!form.periodStart || !form.periodEnd) return;
    setProcessing('new');
    setFormError(null);
    try {
      await payrollApi.runPayroll(form.periodStart, form.periodEnd);
      setShowCreate(false);
      setForm({ periodStart: '', periodEnd: '' });
      setSuccessMsg('Payroll run created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create payroll run');
    } finally {
      setProcessing(null);
    }
  };

  const handleFinalize = async (id: string) => {
    setProcessing(id);
    try { await payrollApi.finalize(id); setSuccessMsg('Payroll finalized'); setTimeout(() => setSuccessMsg(null), 3000); refresh(); } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed'); }
    finally { setProcessing(null); }
  };

  const handleMarkPaid = async (id: string) => {
    setProcessing(id);
    try { await payrollApi.markPaid(id); setSuccessMsg('Marked as paid'); setTimeout(() => setSuccessMsg(null), 3000); refresh(); } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed'); }
    finally { setProcessing(null); }
  };

  const handleVoid = async (id: string) => {
    if (!confirm('Void this payroll run? This cannot be undone.')) return;
    setProcessing(id);
    setFormError(null);
    try {
      await payrollApi.void(id);
      setSuccessMsg('Payroll run voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void');
    } finally {
      setProcessing(null);
    }
  };

  if (loading) return <LoadingSpinner message="Loading payroll..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="flex justify-between items-center">
        <h3 className="text-lg font-semibold">Payroll Runs</h3>
        <button onClick={() => setShowCreate(true)} className="btn-primary"><DollarSign size={16} className="mr-2" /> New Payroll Run</button>
      </div>

      {(runs ?? []).length === 0 ? (
        <EmptyState title="No payroll runs" description="Create a payroll run to process employee compensation" />
      ) : (
        <div className="grid gap-4">
          {(runs ?? []).map(run => (
            <div key={run.id} className="card p-6">
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-4">
                  <div className="w-10 h-10 bg-brand-50 rounded-lg flex items-center justify-center">
                    <FileText size={20} className="text-brand-600" />
                  </div>
                  <div>
                    <p className="font-semibold text-gray-900">{run.periodStart} — {run.periodEnd}</p>
                    <div className="flex items-center gap-3 mt-1">
                      <span className={`badge ${statusBadge[run.status] ?? 'bg-gray-100 text-gray-700'}`}>{run.status}</span>
                      <span className="text-sm text-gray-500">Total: ${run.totalGross.toFixed(2)}</span>
                    </div>
                  </div>
                </div>
                <div className="flex gap-2">
                  <button onClick={() => setDetailRunId(run.id)} className="btn-ghost text-sm py-1.5 flex items-center gap-1"><Eye size={14} /> Detail</button>
                  {run.status === 'Draft' && (
                    <>
                      <button onClick={() => handleFinalize(run.id)} disabled={processing === run.id} className="btn-primary text-sm">{processing === run.id ? '...' : 'Finalize'}</button>
                      <button onClick={() => handleVoid(run.id)} disabled={processing === run.id} className="btn-ghost text-sm py-1.5 text-red-600 flex items-center gap-1"><Ban size={12} /> Void</button>
                    </>
                  )}
                  {run.status === 'Finalized' && (
                    <button onClick={() => handleMarkPaid(run.id)} disabled={processing === run.id} className="btn-primary text-sm">{processing === run.id ? '...' : 'Mark Paid'}</button>
                  )}
                </div>
              </div>
            </div>
          ))}
        </div>
      )}

      {showCreate && (
        <Modal onClose={() => setShowCreate(false)} title="New Payroll Run">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Period Start</label><input type="date" value={form.periodStart} onChange={e => setForm({ ...form, periodStart: e.target.value })} className="input-field" /></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Period End</label><input type="date" value={form.periodEnd} onChange={e => setForm({ ...form, periodEnd: e.target.value })} className="input-field" /></div>
            </div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreateRun} disabled={processing === 'new' || !form.periodStart || !form.periodEnd} className="btn-primary">{processing === 'new' ? 'Creating...' : 'Create Run'}</button>
            </div>
          </div>
        </Modal>
      )}

      {detailRunId && (
        <Modal onClose={() => setDetailRunId(null)} title="Payroll Run Detail">
          {detailLoading ? <LoadingSpinner message="Loading..." /> : detail ? (
            <div className="space-y-4">
              <div className="grid grid-cols-2 gap-4">
                <div><p className="text-xs text-gray-500 mb-1">Period</p><p className="text-sm font-medium">{detail.periodStart} — {detail.periodEnd}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Status</p><span className={`badge ${statusBadge[detail.status] ?? 'bg-gray-100 text-gray-700'}`}>{detail.status}</span></div>
                <div><p className="text-xs text-gray-500 mb-1">Total Gross</p><p className="text-lg font-bold">${detail.totalGross.toFixed(2)}</p></div>
                <div><p className="text-xs text-gray-500 mb-1">Created</p><p className="text-sm">{new Date(detail.createdAt).toLocaleString()}</p></div>
              </div>
              {(detail.lines ?? []).length > 0 && (
                <div>
                  <h4 className="text-sm font-semibold text-gray-700 mb-2">Line Items ({detail.lines.length})</h4>
                  <div className="max-h-64 overflow-y-auto">
                    <table className="w-full">
                      <thead><tr className="border-b border-gray-200 bg-gray-50">
                        <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Staff</th>
                        <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Pay Type</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Hours</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">OT</th>
                        <th className="text-right text-xs font-medium text-gray-500 uppercase px-4 py-2">Gross</th>
                      </tr></thead>
                      <tbody className="divide-y divide-gray-100">
                        {detail.lines.map((line, i) => (
                          <tr key={i}>
                            <td className="px-4 py-2 text-sm font-medium">{line.staffMemberName}</td>
                            <td className="px-4 py-2 text-sm text-gray-600">{line.payType}</td>
                            <td className="px-4 py-2 text-sm text-right">{line.regularHours}h</td>
                            <td className="px-4 py-2 text-sm text-right">{line.overtimeHours > 0 ? <span className="text-amber-600">{line.overtimeHours}h</span> : '0h'}</td>
                            <td className="px-4 py-2 text-sm text-right font-medium">${line.grossPay.toFixed(2)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
              <div className="flex justify-end pt-2"><button onClick={() => setDetailRunId(null)} className="btn-secondary">Close</button></div>
            </div>
          ) : (
            <EmptyState title="Not found" description="Payroll run details could not be loaded" />
          )}
        </Modal>
      )}
    </div>
  );
}
