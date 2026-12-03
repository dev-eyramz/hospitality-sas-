import { useEffect, useState } from 'react';
import { api } from '../../lib/api';

interface ContractProposal {
  id: string;
  status: string;
  reviewNote: string | null;
  createdAt: string;
  reviewedAt: string | null;
  terms: {
    name: string;
    description: string | null;
    billingMode: string;
    creditLimit: number;
    currency: string;
    allowanceAmount: number;
    allowancePeriod: string | null;
    allowExcessCopay: boolean;
    cutoffHoursBefore: number;
    mealTimesPerWeek: number | null;
    mealTimesPerMonth: number | null;
    activeDays: string;
  };
}

export function EntityContractProposalsPanel({
  entityId,
  onDecision,
}: {
  entityId: string;
  onDecision: () => void;
}) {
  const [proposals, setProposals] = useState<ContractProposal[]>([]);
  const [loading, setLoading] = useState(true);
  const [workingId, setWorkingId] = useState('');
  const [error, setError] = useState('');

  async function load() {
    setLoading(true);
    setError('');
    try {
      const result = await api.get<ContractProposal[]>(
        `/meal-booking/entities/${entityId}/contract-proposals`,
      );
      setProposals(result);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not load contract proposals.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void load();
  }, [entityId]);

  async function review(proposal: ContractProposal, approve: boolean) {
    const action = approve ? 'approve' : 'reject';
    if (!window.confirm(`${action[0]?.toUpperCase()}${action.slice(1)} the custom terms proposed for this entity?`))
      return;
    setWorkingId(proposal.id);
    setError('');
    try {
      const updated = await api.post<ContractProposal>(
        `/meal-booking/entities/${entityId}/contract-proposals/${proposal.id}/review`,
        { approve, note: null },
      );
      setProposals(current => current.map(item => item.id === updated.id ? updated : item));
      if (approve) onDecision();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : `Could not ${action} this proposal.`);
    } finally {
      setWorkingId('');
    }
  }

  return (
    <section aria-labelledby="contract-proposals-title" className="space-y-3 rounded-lg border border-gray-200 bg-white p-4">
      <div>
        <h3 id="contract-proposals-title" className="font-semibold text-gray-900">Custom contract proposals</h3>
        <p className="mt-1 text-sm text-gray-600">Review negotiated terms from this entity administrator. Approved terms replace the current plan for this entity only.</p>
      </div>
      {error && <p role="alert" className="rounded-md bg-red-50 p-3 text-sm text-red-800">{error}</p>}
      {loading ? <p role="status" className="text-sm text-gray-600">Loading contract proposals…</p> : proposals.length === 0 ? (
        <p className="text-sm text-gray-600">No custom contract proposals have been submitted.</p>
      ) : (
        <ul className="divide-y divide-gray-100">
          {proposals.map(proposal => (
            <li key={proposal.id} className="space-y-3 py-4 first:pt-1 last:pb-1">
              <div className="flex flex-wrap items-baseline justify-between gap-2">
                <h4 className="font-medium text-gray-900">{proposal.terms.name}</h4>
                <span className="text-xs font-medium text-gray-600">{proposal.status} · {new Date(proposal.createdAt).toLocaleDateString()}</span>
              </div>
              {proposal.terms.description && <p className="text-sm text-gray-600">{proposal.terms.description}</p>}
              <dl className="grid gap-x-4 gap-y-2 text-sm sm:grid-cols-2 lg:grid-cols-4">
                <div><dt className="text-gray-500">Billing</dt><dd className="font-medium">{proposal.terms.billingMode}</dd></div>
                <div><dt className="text-gray-500">Credit limit</dt><dd className="font-medium">{proposal.terms.currency} {proposal.terms.creditLimit.toFixed(2)}</dd></div>
                <div><dt className="text-gray-500">Allowance</dt><dd className="font-medium">{proposal.terms.currency} {proposal.terms.allowanceAmount.toFixed(2)} {proposal.terms.allowancePeriod ?? ''}</dd></div>
                <div><dt className="text-gray-500">Order cut-off</dt><dd className="font-medium">{proposal.terms.cutoffHoursBefore} hours</dd></div>
                <div><dt className="text-gray-500">Weekly meals</dt><dd className="font-medium">{proposal.terms.mealTimesPerWeek ?? 'No limit'}</dd></div>
                <div><dt className="text-gray-500">Monthly meals</dt><dd className="font-medium">{proposal.terms.mealTimesPerMonth ?? 'No limit'}</dd></div>
                <div className="sm:col-span-2"><dt className="text-gray-500">Active days</dt><dd className="font-medium">{proposal.terms.activeDays.split(',').join(', ')}</dd></div>
              </dl>
              {proposal.reviewNote && <p className="text-sm text-gray-600">Review note: {proposal.reviewNote}</p>}
              {proposal.status === 'PENDING' && (
                <div className="flex flex-wrap gap-2">
                  <button type="button" disabled={workingId === proposal.id} onClick={() => void review(proposal, true)} className="rounded-md bg-blue-700 px-3 py-2 text-sm font-medium text-white hover:bg-blue-800 disabled:opacity-50">
                    {workingId === proposal.id ? 'Saving…' : 'Approve terms'}
                  </button>
                  <button type="button" disabled={workingId === proposal.id} onClick={() => void review(proposal, false)} className="rounded-md border border-gray-300 px-3 py-2 text-sm font-medium text-gray-700 hover:bg-gray-50 disabled:opacity-50">
                    Reject
                  </button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
