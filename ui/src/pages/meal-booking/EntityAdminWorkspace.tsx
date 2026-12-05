import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Copy, Plus, RefreshCw, Trash2 } from 'lucide-react';

const API_BASE = '/api/v1/meal-portal/admin';

interface ContractPlan {
  id: string;
  name: string;
  description: string | null;
  billingMode: string;
  creditLimit: number;
  currency: string;
  allowanceAmount: number;
  allowancePeriod: string | null;
  cutoffHoursBefore: number;
  mealTimesPerWeek: number | null;
  mealTimesPerMonth: number | null;
  activeDays: string;
}

interface Contract {
  contractMealPlanId: string | null;
  contractMealPlanName: string | null;
  entityType: string;
  billingMode: string;
  currency: string;
  creditLimit: number;
  allowanceAmount: number;
  allowancePeriod: string | null;
  allowExcessCopay: boolean;
  cutoffHoursBefore: number;
  mealTimesPerWeek: number | null;
  mealTimesPerMonth: number | null;
  activeDays: string;
}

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

interface ContractProposalForm {
  name: string;
  description: string;
  billingMode: '' | 'Prepaid' | 'Postpaid';
  creditLimit: string;
  allowanceAmount: string;
  allowancePeriod: '' | 'Daily' | 'Weekly' | 'Monthly';
  allowExcessCopay: boolean;
  cutoffHoursBefore: string;
  mealTimesPerWeek: string;
  mealTimesPerMonth: string;
  activeDays: string[];
}

interface Member {
  id: string;
  externalId: string | null;
  firstName: string;
  lastName: string;
  email: string | null;
  phone: string | null;
  department: string | null;
  isActive: boolean;
}

interface MealOrder {
  id: string;
  memberName: string;
  menuItemName: string;
  mealType: string;
  mealDate: string;
  status: string;
  totalPrice: number;
  createdAt: string;
}

interface OrderingLink {
  id: string;
  name: string | null;
  validFrom: string;
  validTo: string;
  currentUses: number;
  allowedMealTypes: string;
  isActive: boolean;
  fullUrl: string;
}

interface LedgerEntry {
  id: string;
  transactionType: string;
  amount: number;
  currency: string;
  runningBalance: number;
  description: string | null;
  createdAt: string;
}

interface CollectionPartner {
  code: string;
  accountType: string;
  name: string | null;
}

interface CreditTopUp {
  id: string;
  amount: number;
  currency: string;
  status: string;
  failureReason: string | null;
  createdAt: string;
  succeededAt: string | null;
  accountingPending: boolean;
}

interface TopUpResult {
  id: string;
  status: string;
  clientSecret: string | null;
  redirectHtml: string | null;
  error: string | null;
  accountingPending: boolean;
  accountingWarning: string | null;
}

type WorkspaceTab = 'contract' | 'members' | 'orders' | 'links' | 'credit';

async function readJson<T>(response: Response, fallback: string): Promise<T> {
  if (response.status === 204) return undefined as T;
  const body: unknown = await response.json().catch(() => ({}));
  if (!response.ok) {
    const message = typeof body === 'object' && body !== null && 'message' in body && typeof body.message === 'string'
      ? body.message
      : fallback;
    throw new Error(message);
  }
  return body as T;
}

function localDateTime(date: Date) {
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}

const contractDayOptions = ['MONDAY', 'TUESDAY', 'WEDNESDAY', 'THURSDAY', 'FRIDAY', 'SATURDAY', 'SUNDAY'];

function proposalFormFromContract(contract: Contract): ContractProposalForm {
  return {
    name: '',
    description: '',
    billingMode: contract.billingMode === 'Prepaid' || contract.billingMode === 'Postpaid'
      ? contract.billingMode
      : '',
    creditLimit: String(contract.creditLimit),
    allowanceAmount: String(contract.allowanceAmount),
    allowancePeriod: contract.allowancePeriod === 'Daily'
      || contract.allowancePeriod === 'Weekly'
      || contract.allowancePeriod === 'Monthly'
      ? contract.allowancePeriod
      : '',
    allowExcessCopay: contract.allowExcessCopay,
    cutoffHoursBefore: String(contract.cutoffHoursBefore),
    mealTimesPerWeek: contract.mealTimesPerWeek == null ? '' : String(contract.mealTimesPerWeek),
    mealTimesPerMonth: contract.mealTimesPerMonth == null ? '' : String(contract.mealTimesPerMonth),
    activeDays: contract.activeDays.split(',').filter(Boolean),
  };
}

export function EntityAdminWorkspace({
  token,
  sessionToken,
  tenantHeaders,
  currency,
  onTopUpComplete,
}: {
  token: string;
  sessionToken: string;
  tenantHeaders: Record<string, string>;
  currency: string;
  onTopUpComplete: () => void;
}) {
  const [tab, setTab] = useState<WorkspaceTab>('contract');
  const [contract, setContract] = useState<Contract | null>(null);
  const [plans, setPlans] = useState<ContractPlan[]>([]);
  const [proposals, setProposals] = useState<ContractProposal[]>([]);
  const [members, setMembers] = useState<Member[]>([]);
  const [orders, setOrders] = useState<MealOrder[]>([]);
  const [links, setLinks] = useState<OrderingLink[]>([]);
  const [ledger, setLedger] = useState<LedgerEntry[]>([]);
  const [topUps, setTopUps] = useState<CreditTopUp[]>([]);
  const [partners, setPartners] = useState<CollectionPartner[]>([]);
  const [loading, setLoading] = useState(true);
  const [working, setWorking] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [memberId, setMemberId] = useState('');
  const [memberForm, setMemberForm] = useState({ firstName: '', lastName: '', externalId: '', email: '', phone: '', department: '', isActive: true });
  const [proposalForm, setProposalForm] = useState<ContractProposalForm | null>(null);
  const [linkForm, setLinkForm] = useState(() => ({
    name: 'Meal order link',
    validFrom: localDateTime(new Date()),
    validTo: localDateTime(new Date(Date.now() + 7 * 24 * 60 * 60 * 1000)),
    targetShift: '',
    allowedMealTypes: '',
  }));
  const [topUpForm, setTopUpForm] = useState({
    amount: '',
    paymentType: 'momo' as 'momo' | 'card',
    partnerCode: '',
    phone: '',
    cardNumber: '',
    accountName: '',
    email: '',
    expiryMonth: '',
    expiryYear: '',
    cvv: '',
  });
  const [activeTopUpId, setActiveTopUpId] = useState('');
  const [topUpRedirect, setTopUpRedirect] = useState('');
  const [topUpHtml, setTopUpHtml] = useState('');

  const request = async <T,>(path: string, init?: RequestInit): Promise<T> => {
    const separator = path.includes('?') ? '&' : '?';
    const headers: Record<string, string> = {
      ...tenantHeaders,
      'X-Entity-Admin-Token': sessionToken,
    };
    if (init?.body) headers['Content-Type'] = 'application/json';
    const response = await fetch(
      `${API_BASE}/${path}${separator}token=${encodeURIComponent(token)}`,
      { ...init, headers: { ...headers, ...init?.headers } },
    );
    return readJson<T>(response, 'The dashboard request could not be completed.');
  };

  async function loadAll() {
    setLoading(true);
    setError('');
    try {
      const [currentContract, offeredPlans, contractProposals, entityMembers, entityOrders, orderingLinks, creditLedger, paymentAttempts, collectionPartners] =
        await Promise.all([
          request<Contract>('contract'),
          request<ContractPlan[]>('plans'),
          request<ContractProposal[]>('contract-proposals'),
          request<Member[]>('members'),
          request<MealOrder[]>('orders'),
          request<OrderingLink[]>('access-links'),
          request<LedgerEntry[]>('ledger'),
          request<CreditTopUp[]>('top-ups'),
          request<CollectionPartner[]>('collection-partners'),
        ]);
      setContract(currentContract);
      setPlans(offeredPlans);
      setProposals(contractProposals);
      setProposalForm(proposalFormFromContract(currentContract));
      setMembers(entityMembers);
      setOrders(entityOrders);
      setLinks(orderingLinks);
      setLedger(creditLedger);
      setTopUps(paymentAttempts);
      setPartners(collectionPartners);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not load the institution workspace.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadAll();
  }, [token, sessionToken]);

  const filteredPartners = useMemo(
    () => partners.filter(partner => partner.accountType.toLowerCase() === topUpForm.paymentType),
    [partners, topUpForm.paymentType],
  );
  const selectedTopUp = topUps.find(item => item.id === activeTopUpId);
  const pendingProposal = proposals.some(proposal => proposal.status === 'PENDING');
  const payAsYouEat = contract?.billingMode === 'PayAsYouEat';

  useEffect(() => {
    if (!selectedTopUp || selectedTopUp.status !== 'PENDING') return;
    const timer = window.setInterval(() => {
      void request<CreditTopUp>(`top-ups/${selectedTopUp.id}/refresh`, { method: 'POST' })
        .then(updated => {
          setTopUps(current => current.map(item => item.id === updated.id ? updated : item));
          if (updated.status === 'SUCCEEDED') {
            setNotice('Payment confirmed. The institution meal balance has been updated.');
            onTopUpComplete();
          } else if (updated.status === 'FAILED') {
            setError(updated.failureReason ?? 'The provider declined the top-up.');
          }
        })
        .catch(reason => setError(reason instanceof Error ? reason.message : 'Could not refresh top-up status.'));
    }, 5000);
    return () => window.clearInterval(timer);
  }, [activeTopUpId, selectedTopUp?.status]);

  async function runAction(action: () => Promise<void>) {
    setWorking(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The requested change could not be saved.');
    } finally {
      setWorking(false);
    }
  }

  async function saveContract(event: FormEvent) {
    event.preventDefault();
    if (!contract?.contractMealPlanId) return;
    await runAction(async () => {
      const updated = await request<Contract>('contract', {
        method: 'PUT',
        body: JSON.stringify({ contractMealPlanId: contract.contractMealPlanId }),
      });
      setContract(updated);
      setProposalForm(proposalFormFromContract(updated));
      setNotice('Contract updated using the selected plan offered by the tenant.');
    });
  }

  async function submitContractProposal(event: FormEvent) {
    event.preventDefault();
    if (!contract || !proposalForm) return;
    await runAction(async () => {
      const proposedTerms = {
        name: proposalForm.name.trim(),
        description: proposalForm.description.trim() || null,
        entityType: contract.entityType,
        billingMode: proposalForm.billingMode,
        creditLimit: Number(proposalForm.creditLimit),
        currency: contract.currency,
        allowanceAmount: Number(proposalForm.allowanceAmount),
        allowancePeriod: proposalForm.allowancePeriod || null,
        allowExcessCopay: proposalForm.allowExcessCopay,
        cutoffHoursBefore: Number(proposalForm.cutoffHoursBefore),
        mealTimesPerWeek: proposalForm.mealTimesPerWeek ? Number(proposalForm.mealTimesPerWeek) : null,
        mealTimesPerMonth: proposalForm.mealTimesPerMonth ? Number(proposalForm.mealTimesPerMonth) : null,
        activeDays: proposalForm.activeDays.join(','),
        isActive: true,
      };
      const proposal = await request<ContractProposal>('contract-proposals', {
        method: 'POST',
        body: JSON.stringify(proposedTerms),
      });
      setProposals(current => [proposal, ...current]);
      setNotice('Custom terms submitted. They take effect only after the tenant approves them.');
    });
  }

  function editMember(member: Member) {
    setMemberId(member.id);
    setMemberForm({
      firstName: member.firstName,
      lastName: member.lastName,
      externalId: member.externalId ?? '',
      email: member.email ?? '',
      phone: member.phone ?? '',
      department: member.department ?? '',
      isActive: member.isActive,
    });
  }

  function clearMemberForm() {
    setMemberId('');
    setMemberForm({ firstName: '', lastName: '', externalId: '', email: '', phone: '', department: '', isActive: true });
  }

  async function saveMember(event: FormEvent) {
    event.preventDefault();
    await runAction(async () => {
      const body = {
        firstName: memberForm.firstName.trim(),
        lastName: memberForm.lastName.trim(),
        externalId: memberForm.externalId.trim() || null,
        email: memberForm.email.trim() || null,
        phone: memberForm.phone.trim() || null,
        department: memberForm.department.trim() || null,
        isActive: memberForm.isActive,
      };
      const saved = await request<Member>(memberId ? `members/${memberId}` : 'members', {
        method: memberId ? 'PUT' : 'POST',
        body: JSON.stringify(body),
      });
      setMembers(current => memberId
        ? current.map(member => member.id === saved.id ? saved : member)
        : [...current, saved].sort((a, b) => a.lastName.localeCompare(b.lastName)));
      clearMemberForm();
      setNotice(memberId ? 'Member details updated.' : 'Member added to this institution.');
    });
  }

  async function removeMember(id: string) {
    if (!window.confirm('Remove this member from the institution?')) return;
    await runAction(async () => {
      await request<void>(`members/${id}`, { method: 'DELETE' });
      setMembers(current => current.filter(member => member.id !== id));
      setNotice('Member removed.');
    });
  }

  async function cancelOrder(order: MealOrder) {
    if (!window.confirm(`Cancel the order for ${order.memberName || 'this member'}?`)) return;
    await runAction(async () => {
      await request<void>(`orders/${order.id}/cancel`, {
        method: 'POST',
        body: JSON.stringify({ reason: 'Cancelled by institution administrator' }),
      });
      setOrders(current => current.map(item => item.id === order.id ? { ...item, status: 'CANCELLED' } : item));
      setNotice('Order cancelled.');
    });
  }

  async function createOrderingLink(event: FormEvent) {
    event.preventDefault();
    await runAction(async () => {
      const link = await request<OrderingLink>('access-links', {
        method: 'POST',
        body: JSON.stringify({
          name: linkForm.name.trim() || null,
          validFrom: new Date(linkForm.validFrom).toISOString(),
          validTo: new Date(linkForm.validTo).toISOString(),
          targetShift: linkForm.targetShift.trim() || null,
          allowedMealTypes: linkForm.allowedMealTypes.trim() || null,
        }),
      });
      setLinks(current => [link, ...current]);
      setNotice('New meal-order link created. Each verified member can submit once using this link.');
    });
  }

  async function deactivateLink(link: OrderingLink) {
    if (!window.confirm('Deactivate this ordering link? Members will need a new link to order.')) return;
    await runAction(async () => {
      await request<void>(`access-links/${link.id}/deactivate`, { method: 'POST' });
      setLinks(current => current.map(item => item.id === link.id ? { ...item, isActive: false } : item));
      setNotice('Ordering link deactivated.');
    });
  }

  async function copyLink(link: OrderingLink) {
    try {
      await navigator.clipboard.writeText(`${window.location.origin}${link.fullUrl}`);
      setNotice('Ordering link copied.');
      setError('');
    } catch {
      setError('Could not copy the link. Copy it from the address shown in your browser.');
    }
  }

  async function submitTopUp(event: FormEvent) {
    event.preventDefault();
    const partner = filteredPartners.find(item => item.code === topUpForm.partnerCode);
    if (!partner) {
      setError('Choose an active card or mobile-money provider.');
      return;
    }
    await runAction(async () => {
      const payment = await request<TopUpResult>('top-ups', {
        method: 'POST',
        body: JSON.stringify({
          amount: Number(topUpForm.amount),
          collectionDetails: {
            partnerCode: partner.code,
            accountNumber: topUpForm.paymentType === 'card' ? topUpForm.cardNumber.replace(/\s/g, '') : topUpForm.phone.trim(),
            accountName: topUpForm.accountName.trim() || null,
            email: topUpForm.email.trim() || null,
            narration: 'Institution meal-credit top-up',
            expiryDateMonth: topUpForm.paymentType === 'card' ? Number(topUpForm.expiryMonth) : 0,
            expiryDateYear: topUpForm.paymentType === 'card' ? Number(topUpForm.expiryYear) : 0,
            cvv: topUpForm.paymentType === 'card' ? topUpForm.cvv : null,
            channel: topUpForm.paymentType === 'card' ? 'card' : 'mobile_money',
          },
        }),
      });
      setTopUpRedirect(payment.clientSecret ?? '');
      setTopUpHtml(payment.redirectHtml ?? '');
      setActiveTopUpId(payment.id);
      setTopUps(current => [{
        id: payment.id,
        amount: Number(topUpForm.amount),
        currency,
        status: payment.status,
        failureReason: null,
        createdAt: new Date().toISOString(),
        succeededAt: payment.status === 'SUCCEEDED' ? new Date().toISOString() : null,
        accountingPending: payment.accountingPending,
      }, ...current]);
      setTopUpForm(current => ({
        ...current,
        amount: '',
        cardNumber: '',
        cvv: '',
        expiryMonth: '',
        expiryYear: '',
      }));
      if (payment.status === 'SUCCEEDED') {
        setNotice('Payment confirmed. The institution meal balance has been updated.');
        onTopUpComplete();
      } else {
        setNotice('Top-up started. Credit is added only after the provider confirms payment.');
      }
    });
  }

  const fieldClass = 'mt-1 w-full rounded-md border border-gray-300 px-3 py-2 text-sm text-gray-900 focus:border-indigo-600 focus:outline-none focus:ring-2 focus:ring-indigo-600/20';
  const tabs: { id: WorkspaceTab; label: string }[] = [
    { id: 'contract', label: 'Contract' },
    { id: 'members', label: 'Members' },
    { id: 'orders', label: 'Orders' },
    { id: 'links', label: 'Ordering links' },
    { id: 'credit', label: 'Credit and top-ups' },
  ];

  return (
    <section aria-labelledby="institution-workspace-title" className="space-y-5 border-t border-gray-200 pt-6">
      <div>
        <h2 id="institution-workspace-title" className="text-xl font-semibold text-gray-900">Institution workspace</h2>
        <p className="mt-1 text-sm text-gray-600">Manage this institution's contract, members, meal orders, ordering links, and credit.</p>
      </div>

      <nav aria-label="Institution workspace" className="flex flex-wrap gap-2 border-b border-gray-200">
        {tabs.map(item => (
          <button
            type="button"
            key={item.id}
            aria-pressed={tab === item.id}
            onClick={() => setTab(item.id)}
            className={`border-b-2 px-3 py-2 text-sm font-medium ${tab === item.id ? 'border-blue-700 text-blue-800' : 'border-transparent text-gray-600 hover:text-gray-900'}`}
          >
            {item.label}
          </button>
        ))}
        <button type="button" onClick={() => void loadAll()} disabled={loading || working} className="ml-auto inline-flex items-center gap-2 px-3 py-2 text-sm text-gray-600 hover:text-gray-900 disabled:opacity-50">
          <RefreshCw size={15} aria-hidden="true" /> Refresh
        </button>
      </nav>

      {error && <p role="alert" className="rounded-md border border-red-200 bg-red-50 p-3 text-sm text-red-800">{error}</p>}
      {notice && <p role="status" className="rounded-md border border-green-200 bg-green-50 p-3 text-sm text-green-800">{notice}</p>}
      {loading ? <p role="status" className="text-sm text-gray-600">Loading institution workspace…</p> : (
        <>
          {tab === 'contract' && contract && (
            <div className="space-y-8">
              <form onSubmit={event => void saveContract(event)} className="max-w-3xl space-y-4">
                <div>
                  <h3 className="font-semibold text-gray-900">Tenant plans</h3>
                  <p className="mt-1 text-sm text-gray-600">Apply an existing plan immediately. Its billing, allowance, schedule, and cut-off terms remain tenant-controlled.</p>
                </div>
                <label className="block text-sm font-medium text-gray-800">
                  Available plan
                  <select
                    className={fieldClass}
                    value={contract.contractMealPlanId ?? ''}
                    onChange={event => setContract(current => current ? { ...current, contractMealPlanId: event.target.value || null } : current)}
                    required
                  >
                    <option value="">Select an offered plan</option>
                    {plans.map(plan => <option key={plan.id} value={plan.id}>{plan.name} · {plan.billingMode}</option>)}
                  </select>
                </label>
                {contract.contractMealPlanName && (
                  <dl className="grid gap-3 rounded-md border border-gray-200 bg-white p-4 text-sm sm:grid-cols-2">
                    <div><dt className="text-gray-500">Billing</dt><dd className="font-medium text-gray-900">{contract.billingMode}</dd></div>
                    <div><dt className="text-gray-500">Allowance</dt><dd className="font-medium text-gray-900">{currency} {contract.allowanceAmount.toFixed(2)} {contract.allowancePeriod ?? ''}</dd></div>
                    <div><dt className="text-gray-500">Active days</dt><dd className="font-medium text-gray-900">{contract.activeDays.split(',').join(', ')}</dd></div>
                    <div><dt className="text-gray-500">Order cut-off</dt><dd className="font-medium text-gray-900">{contract.cutoffHoursBefore} hours before the meal</dd></div>
                    <div><dt className="text-gray-500">Weekly meal limit</dt><dd className="font-medium text-gray-900">{contract.mealTimesPerWeek ?? 'No weekly limit configured'}</dd></div>
                    <div><dt className="text-gray-500">Monthly meal limit</dt><dd className="font-medium text-gray-900">{contract.mealTimesPerMonth ?? 'No monthly limit configured'}</dd></div>
                  </dl>
                )}
                {plans.length === 0 && <p className="rounded-md bg-amber-50 p-3 text-sm text-amber-900">The tenant has not published an active plan for this entity type. You can submit custom terms below for tenant review.</p>}
                <button type="submit" disabled={working || plans.length === 0 || !contract.contractMealPlanId} className="rounded-md bg-blue-700 px-4 py-2 text-sm font-medium text-white hover:bg-blue-800 disabled:opacity-50">
                  {working ? 'Saving…' : 'Apply selected plan'}
                </button>
              </form>

              {proposalForm && (
                <form onSubmit={event => void submitContractProposal(event)} className="max-w-3xl space-y-4 border-t border-gray-200 pt-6">
                  <div>
                    <h3 className="font-semibold text-gray-900">Propose custom terms</h3>
                    <p className="mt-1 text-sm text-gray-600">Custom terms apply only to this entity and remain pending until the tenant approves them. Currency is fixed at {contract.currency}.</p>
                  </div>
                  {pendingProposal && <p role="status" className="rounded-md bg-amber-50 p-3 text-sm text-amber-900">A custom proposal is awaiting tenant review. Submit another after it has been approved or rejected.</p>}
                  <div className="grid gap-3 sm:grid-cols-2">
                    <label className="text-sm text-gray-700">Proposal name
                      <input required maxLength={100} className={fieldClass} value={proposalForm.name} onChange={event => setProposalForm(current => current ? { ...current, name: event.target.value } : current)} />
                    </label>
                    <label className="text-sm text-gray-700">Billing mode
                      <select required className={fieldClass} value={proposalForm.billingMode} onChange={event => setProposalForm(current => current ? { ...current, billingMode: event.target.value as ContractProposalForm['billingMode'] } : current)}>
                        <option value="">Select billing mode</option>
                        <option value="Prepaid">Prepaid</option>
                        <option value="Postpaid">Postpaid</option>
                      </select>
                    </label>
                    <label className="text-sm text-gray-700">Credit limit ({contract.currency})
                      <input required type="number" min="0" step="0.01" className={fieldClass} value={proposalForm.creditLimit} onChange={event => setProposalForm(current => current ? { ...current, creditLimit: event.target.value } : current)} />
                    </label>
                    <label className="text-sm text-gray-700">Member allowance ({contract.currency})
                      <input required type="number" min="0" step="0.01" className={fieldClass} value={proposalForm.allowanceAmount} onChange={event => setProposalForm(current => current ? { ...current, allowanceAmount: event.target.value } : current)} />
                    </label>
                    <label className="text-sm text-gray-700">Allowance period
                      <select className={fieldClass} value={proposalForm.allowancePeriod} onChange={event => setProposalForm(current => current ? { ...current, allowancePeriod: event.target.value as ContractProposalForm['allowancePeriod'] } : current)}>
                        <option value="">No period limit</option>
                        <option value="Daily">Daily</option><option value="Weekly">Weekly</option><option value="Monthly">Monthly</option>
                      </select>
                    </label>
                    <label className="text-sm text-gray-700">Order cut-off (hours before meal)
                      <input required type="number" min="0" max="168" step="1" className={fieldClass} value={proposalForm.cutoffHoursBefore} onChange={event => setProposalForm(current => current ? { ...current, cutoffHoursBefore: event.target.value } : current)} />
                    </label>
                    <label className="text-sm text-gray-700">Weekly meal limit (optional)
                      <input type="number" min="1" step="1" className={fieldClass} value={proposalForm.mealTimesPerWeek} onChange={event => setProposalForm(current => current ? { ...current, mealTimesPerWeek: event.target.value } : current)} />
                    </label>
                    <label className="text-sm text-gray-700">Monthly meal limit (optional)
                      <input type="number" min="1" step="1" className={fieldClass} value={proposalForm.mealTimesPerMonth} onChange={event => setProposalForm(current => current ? { ...current, mealTimesPerMonth: event.target.value } : current)} />
                    </label>
                  </div>
                  <label className="block text-sm text-gray-700">Proposal details
                    <textarea maxLength={1000} rows={3} className={fieldClass} value={proposalForm.description} onChange={event => setProposalForm(current => current ? { ...current, description: event.target.value } : current)} />
                  </label>
                  <fieldset>
                    <legend className="text-sm font-medium text-gray-700">Active ordering days</legend>
                    <div className="mt-2 flex flex-wrap gap-x-4 gap-y-2">
                      {contractDayOptions.map(day => (
                        <label key={day} className="flex items-center gap-2 text-sm text-gray-700">
                          <input type="checkbox" checked={proposalForm.activeDays.includes(day)} onChange={event => setProposalForm(current => current ? {
                            ...current,
                            activeDays: event.target.checked
                              ? [...new Set([...current.activeDays, day])]
                              : current.activeDays.filter(item => item !== day),
                          } : current)} />
                          {day[0] + day.slice(1).toLowerCase()}
                        </label>
                      ))}
                    </div>
                  </fieldset>
                  <label className="flex items-center gap-2 text-sm text-gray-700">
                    <input type="checkbox" checked={proposalForm.allowExcessCopay} onChange={event => setProposalForm(current => current ? { ...current, allowExcessCopay: event.target.checked } : current)} />
                    Allow members to pay for meals above their allowance
                  </label>
                  {!proposalForm.activeDays.length && <p role="alert" className="text-sm text-red-700">Select at least one ordering day.</p>}
                  <button type="submit" disabled={working || pendingProposal || !proposalForm.activeDays.length} className="rounded-md border border-blue-700 px-4 py-2 text-sm font-medium text-blue-800 hover:bg-blue-50 disabled:opacity-50">
                    {working ? 'Submitting…' : 'Submit terms for review'}
                  </button>
                  {proposals.length > 0 && (
                    <div className="space-y-2">
                      <h4 className="text-sm font-medium text-gray-900">Proposal history</h4>
                      {proposals.map(proposal => (
                        <p key={proposal.id} className="text-sm text-gray-600">
                          {proposal.terms.name} · {proposal.status} · {new Date(proposal.createdAt).toLocaleDateString()}
                          {proposal.reviewNote ? ` · ${proposal.reviewNote}` : ''}
                        </p>
                      ))}
                    </div>
                  )}
                </form>
              )}
            </div>
          )}

          {tab === 'members' && (
            <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_360px]">
              <div className="overflow-x-auto rounded-md border border-gray-200 bg-white">
                <table className="w-full text-left text-sm">
                  <thead className="bg-gray-50 text-gray-700"><tr><th className="px-3 py-3">Member</th><th className="px-3 py-3">Contact</th><th className="px-3 py-3">Department</th><th className="px-3 py-3">Status</th><th className="px-3 py-3">Actions</th></tr></thead>
                  <tbody>
                    {members.map(member => (
                      <tr key={member.id} className="border-t border-gray-100">
                        <td className="px-3 py-3 font-medium text-gray-900">{member.firstName} {member.lastName}</td>
                        <td className="px-3 py-3 text-gray-600">{member.email || member.phone || '—'}</td>
                        <td className="px-3 py-3 text-gray-600">{member.department || '—'}</td>
                        <td className="px-3 py-3">{member.isActive ? 'Active' : 'Inactive'}</td>
                        <td className="px-3 py-3">
                          <div className="flex gap-3">
                            <button type="button" onClick={() => editMember(member)} className="font-medium text-indigo-700 underline underline-offset-2">Edit</button>
                            <button type="button" onClick={() => void removeMember(member.id)} className="inline-flex items-center gap-1 font-medium text-red-700 underline underline-offset-2"><Trash2 size={13} aria-hidden="true" /> Remove</button>
                          </div>
                        </td>
                      </tr>
                    ))}
                    {members.length === 0 && <tr><td colSpan={5} className="px-3 py-8 text-center text-gray-600">No members yet. Add the first institution member.</td></tr>}
                  </tbody>
                </table>
              </div>
              <form onSubmit={event => void saveMember(event)} className="space-y-3 rounded-md border border-gray-200 bg-white p-4">
                <h3 className="font-semibold text-gray-900">{memberId ? 'Edit member' : 'Add a member'}</h3>
                <label className="block text-sm text-gray-700">First name<input required maxLength={100} className={fieldClass} value={memberForm.firstName} onChange={event => setMemberForm(current => ({ ...current, firstName: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Last name<input required maxLength={100} className={fieldClass} value={memberForm.lastName} onChange={event => setMemberForm(current => ({ ...current, lastName: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Institution ID<input maxLength={100} className={fieldClass} value={memberForm.externalId} onChange={event => setMemberForm(current => ({ ...current, externalId: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Email<input type="email" maxLength={254} className={fieldClass} value={memberForm.email} onChange={event => setMemberForm(current => ({ ...current, email: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Phone<input type="tel" maxLength={32} className={fieldClass} value={memberForm.phone} onChange={event => setMemberForm(current => ({ ...current, phone: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Department<input maxLength={120} className={fieldClass} value={memberForm.department} onChange={event => setMemberForm(current => ({ ...current, department: event.target.value }))} /></label>
                {memberId && <label className="flex items-center gap-2 text-sm text-gray-700"><input type="checkbox" checked={memberForm.isActive} onChange={event => setMemberForm(current => ({ ...current, isActive: event.target.checked }))} /> Member can order</label>}
                <div className="flex gap-2">
                  <button type="submit" disabled={working} className="rounded-md bg-blue-700 px-4 py-2 text-sm font-medium text-white disabled:opacity-50">{memberId ? 'Save member' : 'Add member'}</button>
                  {memberId && <button type="button" onClick={clearMemberForm} className="rounded-md border px-4 py-2 text-sm text-gray-700">Cancel</button>}
                </div>
              </form>
            </div>
          )}

          {tab === 'orders' && (
            <div className="overflow-x-auto rounded-md border border-gray-200 bg-white">
              <table className="w-full text-left text-sm">
                <thead className="bg-gray-50 text-gray-700"><tr><th className="px-3 py-3">Meal date</th><th className="px-3 py-3">Member</th><th className="px-3 py-3">Meal</th><th className="px-3 py-3">Status</th><th className="px-3 py-3 text-right">Amount</th><th className="px-3 py-3">Action</th></tr></thead>
                <tbody>
                  {orders.map(order => (
                    <tr key={order.id} className="border-t border-gray-100">
                      <td className="whitespace-nowrap px-3 py-3">{order.mealDate}</td>
                      <td className="px-3 py-3">{order.memberName || '—'}</td>
                      <td className="px-3 py-3">{order.menuItemName} <span className="text-xs text-gray-500">{order.mealType}</span></td>
                      <td className="px-3 py-3">{order.status}</td>
                      <td className="whitespace-nowrap px-3 py-3 text-right tabular-nums">{currency} {order.totalPrice.toFixed(2)}</td>
                      <td className="px-3 py-3">{!['SERVED', 'CANCELLED'].includes(order.status) && <button type="button" onClick={() => void cancelOrder(order)} className="font-medium text-red-700 underline underline-offset-2">Cancel</button>}</td>
                    </tr>
                  ))}
                  {orders.length === 0 && <tr><td colSpan={6} className="px-3 py-8 text-center text-gray-600">No orders for this institution yet.</td></tr>}
                </tbody>
              </table>
            </div>
          )}

          {tab === 'links' && (
            <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_360px]">
              <div className="space-y-3">
                {links.map(link => (
                  <article key={link.id} className="flex flex-wrap items-center justify-between gap-3 rounded-md border border-gray-200 bg-white p-4">
                    <div className="min-w-0">
                      <h3 className="font-medium text-gray-900">{link.name || 'Meal-order link'}</h3>
                      <p className="mt-1 text-xs text-gray-600">Valid {new Date(link.validFrom).toLocaleString()} – {new Date(link.validTo).toLocaleString()}</p>
                      <p className="mt-1 text-xs text-gray-600">{link.currentUses} submissions · {link.isActive ? 'Active' : 'Inactive'}</p>
                      <p className="mt-1 max-w-xl break-all text-xs text-indigo-700">{window.location.origin}{link.fullUrl}</p>
                    </div>
                    <div className="flex gap-2">
                      {link.isActive && <button type="button" onClick={() => void copyLink(link)} className="inline-flex items-center gap-1 rounded-md border px-3 py-2 text-sm"><Copy size={14} aria-hidden="true" /> Copy</button>}
                      {link.isActive && <button type="button" onClick={() => void deactivateLink(link)} className="rounded-md border px-3 py-2 text-sm text-red-700">Deactivate</button>}
                    </div>
                  </article>
                ))}
                {links.length === 0 && <p className="rounded-md border border-dashed border-gray-300 p-6 text-center text-sm text-gray-600">Create a new link for each meal-ordering period.</p>}
              </div>
              <form onSubmit={event => void createOrderingLink(event)} className="space-y-3 rounded-md border border-gray-200 bg-white p-4">
                <h3 className="font-semibold text-gray-900">Create a period link</h3>
                <p className="text-sm text-gray-600">Each verified member can submit once on this link and include multiple meals. Create another link for the next period.</p>
                <label className="block text-sm text-gray-700">Link name<input maxLength={100} className={fieldClass} value={linkForm.name} onChange={event => setLinkForm(current => ({ ...current, name: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Available from<input required type="datetime-local" className={fieldClass} value={linkForm.validFrom} onChange={event => setLinkForm(current => ({ ...current, validFrom: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Expires at<input required type="datetime-local" className={fieldClass} value={linkForm.validTo} onChange={event => setLinkForm(current => ({ ...current, validTo: event.target.value }))} /></label>
                <label className="block text-sm text-gray-700">Shift (optional)<input maxLength={100} className={fieldClass} value={linkForm.targetShift} onChange={event => setLinkForm(current => ({ ...current, targetShift: event.target.value }))} /></label>
                <button type="submit" disabled={working} className="inline-flex items-center gap-2 rounded-md bg-blue-700 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"><Plus size={15} aria-hidden="true" /> Create link</button>
              </form>
            </div>
          )}

          {tab === 'credit' && (
            <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_400px]">
              <div className="space-y-4">
                <div>
                  <h3 className="font-semibold text-gray-900">Top-up history</h3>
                  <p className="mt-1 text-sm text-gray-600">Credit is posted only after the tenant's configured collection provider verifies payment.</p>
                </div>
                {topUpRedirect && (
                  <a href={topUpRedirect} target="_blank" rel="noreferrer" className="inline-flex rounded-md border border-blue-300 bg-blue-50 px-3 py-2 text-sm font-medium text-blue-800 underline underline-offset-2">
                    Continue to secure provider checkout
                  </a>
                )}
                {topUpHtml && <iframe title="Secure payment verification" sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation" srcDoc={topUpHtml} className="h-96 w-full rounded-md border" />}
                <div className="overflow-x-auto rounded-md border border-gray-200 bg-white">
                  <table className="w-full text-left text-sm">
                    <thead className="bg-gray-50 text-gray-700"><tr><th className="px-3 py-3">Date</th><th className="px-3 py-3 text-right">Amount</th><th className="px-3 py-3">Status</th><th className="px-3 py-3">Details</th></tr></thead>
                    <tbody>
                      {topUps.map(item => (
                        <tr key={item.id} className="border-t border-gray-100">
                          <td className="whitespace-nowrap px-3 py-3">{new Date(item.createdAt).toLocaleString()}</td>
                          <td className="whitespace-nowrap px-3 py-3 text-right">{item.currency} {item.amount.toFixed(2)}</td>
                          <td className="px-3 py-3">{item.status}</td>
                          <td className="px-3 py-3">{item.failureReason || (item.status === 'PENDING' ? 'Awaiting provider confirmation' : item.status === 'SUCCEEDED' && item.accountingPending ? 'Payment applied; Finance journal pending reconciliation' : item.status === 'SUCCEEDED' ? "Applied to this institution's meal account" : '—')}</td>
                        </tr>
                      ))}
                      {topUps.length === 0 && <tr><td colSpan={4} className="px-3 py-8 text-center text-gray-600">No top-ups yet.</td></tr>}
                    </tbody>
                  </table>
                </div>
                <div>
                  <h3 className="font-semibold text-gray-900">Recent credit ledger</h3>
                  <ul className="mt-2 divide-y divide-gray-200 rounded-md border border-gray-200 bg-white">
                    {ledger.map(entry => <li key={entry.id} className="flex flex-wrap justify-between gap-2 px-3 py-3 text-sm"><span>{entry.description || entry.transactionType}<span className="ml-2 text-xs text-gray-500">{new Date(entry.createdAt).toLocaleDateString()}</span></span><span className="tabular-nums">{entry.currency} {entry.amount.toFixed(2)} · balance {entry.runningBalance.toFixed(2)}</span></li>)}
                    {ledger.length === 0 && <li className="px-3 py-6 text-center text-sm text-gray-600">No ledger entries yet.</li>}
                  </ul>
                </div>
              </div>

              <form onSubmit={event => void submitTopUp(event)} className="space-y-3 rounded-md border border-gray-200 bg-white p-4">
                <h3 className="font-semibold text-gray-900">{payAsYouEat ? 'Pay meal balance' : 'Add meal credit'}</h3>
                <p className="text-sm text-gray-600">
                  Payment is collected by the tenant&apos;s configured provider and applied after confirmation.
                  {payAsYouEat ? ' It reduces the outstanding amount; overdue orders remain payable.' : ' It increases your prepaid balance.'}
                </p>
                <label className="block text-sm text-gray-700">Amount ({currency})<input required type="number" min="0.01" step="0.01" className={fieldClass} value={topUpForm.amount} onChange={event => setTopUpForm(current => ({ ...current, amount: event.target.value }))} /></label>
                <div className="flex gap-2">
                  {(['momo', 'card'] as const).map(type => <button key={type} type="button" aria-pressed={topUpForm.paymentType === type} onClick={() => setTopUpForm(current => ({ ...current, paymentType: type, partnerCode: '' }))} className={`rounded-md border px-3 py-2 text-sm ${topUpForm.paymentType === type ? 'border-indigo-600 bg-indigo-50 text-indigo-800' : 'border-gray-300 text-gray-700'}`}>{type === 'momo' ? 'Mobile money' : 'Card'}</button>)}
                </div>
                {partners.length === 0 ? (
                  <p className="rounded-md bg-amber-50 p-3 text-sm text-amber-900">No card or mobile-money collection providers are configured for this tenant.</p>
                ) : (
                  <>
                    <label className="block text-sm text-gray-700">Payment provider<select required className={fieldClass} value={topUpForm.partnerCode} onChange={event => setTopUpForm(current => ({ ...current, partnerCode: event.target.value }))}><option value="">Choose provider</option>{filteredPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}</select></label>
                    {topUpForm.paymentType === 'momo' ? (
                      <label className="block text-sm text-gray-700">Mobile-money number<input required type="tel" autoComplete="tel" className={fieldClass} value={topUpForm.phone} onChange={event => setTopUpForm(current => ({ ...current, phone: event.target.value }))} /></label>
                    ) : (
                      <>
                        <label className="block text-sm text-gray-700">Card number<input required inputMode="numeric" autoComplete="cc-number" className={fieldClass} value={topUpForm.cardNumber} onChange={event => setTopUpForm(current => ({ ...current, cardNumber: event.target.value }))} /></label>
                        <label className="block text-sm text-gray-700">Name on card<input required autoComplete="cc-name" className={fieldClass} value={topUpForm.accountName} onChange={event => setTopUpForm(current => ({ ...current, accountName: event.target.value }))} /></label>
                        <div className="grid grid-cols-3 gap-2">
                          <label className="block text-sm text-gray-700">Month<input required type="number" min="1" max="12" autoComplete="cc-exp-month" className={fieldClass} value={topUpForm.expiryMonth} onChange={event => setTopUpForm(current => ({ ...current, expiryMonth: event.target.value }))} /></label>
                          <label className="block text-sm text-gray-700">Year<input required type="number" min="2025" max="2100" autoComplete="cc-exp-year" className={fieldClass} value={topUpForm.expiryYear} onChange={event => setTopUpForm(current => ({ ...current, expiryYear: event.target.value }))} /></label>
                          <label className="block text-sm text-gray-700">CVV<input required type="password" inputMode="numeric" autoComplete="cc-csc" className={fieldClass} value={topUpForm.cvv} onChange={event => setTopUpForm(current => ({ ...current, cvv: event.target.value }))} /></label>
                        </div>
                      </>
                    )}
                    <label className="block text-sm text-gray-700">Receipt email<input type="email" autoComplete="email" className={fieldClass} value={topUpForm.email} onChange={event => setTopUpForm(current => ({ ...current, email: event.target.value }))} /></label>
                    <p className="text-xs text-gray-500">Card details are sent to the configured provider and are not saved by this dashboard.</p>
                  </>
                )}
                <button type="submit" disabled={working || partners.length === 0 || !filteredPartners.length} className="w-full rounded-md bg-blue-700 px-4 py-2.5 text-sm font-medium text-white hover:bg-blue-800 disabled:opacity-50">
                  {working ? 'Starting secure payment…' : 'Continue to payment'}
                </button>
              </form>
            </div>
          )}
        </>
      )}
    </section>
  );
}
