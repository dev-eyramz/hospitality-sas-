import { confirmAction } from '../../components/shared';
import { useEffect, useState, type FormEvent } from 'react';
import { tenantSubscriptionApi } from '../../lib/services';
import type {
  SubscriptionInvoiceDto,
  TenantEntitlementsResponse,
  TenantUsageSummaryDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

type BillingCycle = 'monthly' | 'annual';
const formatDate = (value: string | null) => value ? new Date(value).toLocaleDateString() : '—';
const formatAmount = (amount: number, currency: string) =>
  new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(amount);

export function SubscriptionPage() {
  const { user } = useAuth();
  const { data: plans, loading: plansLoading, error: plansError, refresh: refreshPlans } =
    useApi(() => tenantSubscriptionApi.plans());
  const { data: paymentPartners, loading: partnersLoading, error: partnersError, refresh: refreshPartners } =
    useApi(() => tenantSubscriptionApi.paymentPartners());
  const { data: subscription, loading: subscriptionLoading, error: subscriptionError, refresh: refreshSubscription } =
    useApi(() => tenantSubscriptionApi.get());
  const { data: invoices, loading: invoicesLoading, error: invoicesError, refresh: refreshInvoices } =
    useApi(() => tenantSubscriptionApi.invoices());
  const { data: entitlements } = useApi(() => tenantSubscriptionApi.entitlements() as Promise<TenantEntitlementsResponse>);
  const { data: usage } = useApi(() => tenantSubscriptionApi.usage() as Promise<TenantUsageSummaryDto[]>);
  const [selectedPlanId, setSelectedPlanId] = useState('');
  const [billingCycle, setBillingCycle] = useState<BillingCycle>('monthly');
  const [paymentPhone, setPaymentPhone] = useState('');
  const [paymentNetwork, setPaymentNetwork] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [actionError, setActionError] = useState('');

  const selectedPlan = plans?.find(plan => plan.id === selectedPlanId) ?? null;
  const momoPartners = paymentPartners?.filter(partner => partner.transType.toLowerCase() === 'momo') ?? [];
  const firstMomoPartnerCode = momoPartners[0]?.paypartnerCode ?? '';
  const activeSubscription = subscription?.status.toLowerCase() === 'active';
  const selectedPrice = selectedPlan
    ? billingCycle === 'annual' ? selectedPlan.annualPrice : selectedPlan.monthlyPrice
    : null;

  useEffect(() => {
    if (!paymentNetwork && firstMomoPartnerCode) setPaymentNetwork(firstMomoPartnerCode);
  }, [firstMomoPartnerCode, paymentNetwork]);

  const subscribe = async (event: FormEvent) => {
    event.preventDefault();
    if (!user || !selectedPlan || selectedPrice === null) return;
    if (!await confirmAction(`Start ${selectedPlan.displayName} (${billingCycle}) and charge ${formatAmount(selectedPrice, selectedPlan.currency)} now?`)) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.subscribe({
        tenantId: user.tenantId,
        planId: selectedPlan.id,
        billingCycle,
        paymentMethod: 'mobile_money',
        paymentPhone: paymentPhone.trim(),
        paymentNetwork,
      });
      setMessage(result.message);
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not start the subscription.');
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } finally {
      setBusy(false);
    }
  };

  if (!user || (user.role !== 'Owner' && user.role !== 'Manager')) {
    return <div className="card p-6 text-sm text-gray-600">Owner or Manager access is required to manage subscription billing.</div>;
  }

  if (plansLoading || subscriptionLoading) return <LoadingSpinner message="Loading subscription and plans..." />;
  if (plansError) return <ErrorBanner error={plansError} onRetry={refreshPlans} />;
  if (subscriptionError) return <ErrorBanner error={subscriptionError} onRetry={refreshSubscription} />;

  return (
    <div className="space-y-6">
      <header>
        <h2 className="text-2xl font-bold text-gray-900">Subscription &amp; billing</h2>
        <p className="mt-1 text-sm text-gray-600">Review your plan, start a subscription, and track billing invoices.</p>
      </header>

      {message && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{actionError}</p>}
      {partnersError && <ErrorBanner error={partnersError} onRetry={refreshPartners} />}

      {subscription && (
        <section className="card p-5">
          <div className="flex flex-wrap items-start justify-between gap-4">
            <div>
              <p className="text-xs font-semibold uppercase tracking-wide text-gray-500">Current subscription</p>
              <h3 className="mt-1 text-xl font-semibold text-gray-900">{subscription.planName}</h3>
              <p className="mt-1 text-sm text-gray-600">{subscription.billingCycle} · {formatAmount(subscription.amount, subscription.currency)} · renews {formatDate(subscription.currentPeriodEnd)}</p>
            </div>
            <span className={`rounded-full px-3 py-1 text-sm font-medium ${activeSubscription ? 'bg-green-100 text-green-800' : 'bg-amber-100 text-amber-800'}`}>{subscription.status}</span>
          </div>
          <dl className="mt-4 grid gap-3 text-sm sm:grid-cols-3">
            <div><dt className="text-gray-500">Period started</dt><dd className="font-medium">{formatDate(subscription.currentPeriodStart)}</dd></div>
            <div><dt className="text-gray-500">Last payment</dt><dd className="font-medium">{formatDate(subscription.lastPaymentAt)}</dd></div>
            <div><dt className="text-gray-500">Payment method</dt><dd className="font-medium">{subscription.tenantPaymentMethod || '—'}{subscription.tenantPaymentPhone ? ` · ${subscription.tenantPaymentPhone}` : ''}</dd></div>
          </dl>
        </section>
      )}

      {!activeSubscription && (
        <section className="space-y-4">
          <div>
            <h3 className="text-lg font-semibold text-gray-900">{subscription ? 'Choose a new plan' : 'Available plans'}</h3>
            <p className="text-sm text-gray-600">Starting a plan charges the first payment immediately through the configured payment provider.</p>
          </div>
          {!plans?.length ? <div className="card p-5 text-sm text-gray-500">No subscription plans are currently available. Contact the platform administrator.</div> : (
            <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
              {plans.map(plan => {
                const price = billingCycle === 'annual' ? plan.annualPrice : plan.monthlyPrice;
                return (
                  <button
                    type="button"
                    key={plan.id}
                    onClick={() => setSelectedPlanId(plan.id)}
                    className={`card p-5 text-left transition-shadow hover:shadow-md ${selectedPlanId === plan.id ? 'border-2 border-brand-500 ring-2 ring-brand-100' : ''}`}
                  >
                    <span className="flex items-start justify-between gap-2">
                      <span className="text-lg font-semibold text-gray-900">{plan.displayName}</span>
                      <span className="rounded-sm bg-gray-100 px-2 py-1 text-xs text-gray-600">{plan.planKey}</span>
                    </span>
                    {plan.description && <span className="mt-2 block text-sm text-gray-600">{plan.description}</span>}
                    <span className="mt-4 block text-2xl font-bold text-gray-900">{price === null ? 'Annual unavailable' : formatAmount(price, plan.currency)}</span>
                    <span className="block text-xs text-gray-500">{billingCycle === 'annual' ? 'per year' : 'per month'}</span>
                    <span className="mt-4 block text-xs text-gray-500">{plan.maxVenues ?? 'Unlimited'} venues · {plan.maxStaff ?? 'Unlimited'} staff</span>
                  </button>
                );
              })}
            </div>
          )}

          {!!plans?.length && (
            <form onSubmit={subscribe} className="card grid gap-4 p-5 md:grid-cols-4 md:items-end">
              <label className="text-sm font-medium text-gray-700">
                Billing cycle
                <select className="input-field mt-1" value={billingCycle} onChange={event => setBillingCycle(event.target.value as BillingCycle)}>
                  <option value="monthly">Monthly</option>
                  <option value="annual" disabled={!selectedPlan?.annualPrice}>Annual</option>
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">
                Mobile money provider
                <select className="input-field mt-1" required value={paymentNetwork} onChange={event => setPaymentNetwork(event.target.value)}>
                  <option value="">{partnersLoading ? 'Loading providers…' : 'Select provider'}</option>
                  {momoPartners.map(partner => (
                    <option key={partner.paypartnerCode} value={partner.paypartnerCode}>
                      {partner.name || partner.paypartnerCode}
                    </option>
                  ))}
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">
                Payment phone
                <input type="tel" required maxLength={32} className="input-field mt-1" value={paymentPhone} onChange={event => setPaymentPhone(event.target.value)} placeholder="+233… or 0…" />
              </label>
              <button className="btn-primary disabled:opacity-50" disabled={busy || partnersLoading || !paymentNetwork || !selectedPlan || selectedPrice === null || !paymentPhone.trim()}>
                {busy ? 'Processing…' : selectedPrice === null ? 'Select an available plan' : `Subscribe · ${formatAmount(selectedPrice, selectedPlan!.currency)}`}
              </button>
            </form>
          )}
        </section>
      )}

      <section className="card p-5 space-y-3">
        <div>
          <h3 className="font-semibold">Module entitlements</h3>
          <p className="text-xs text-gray-500">Modules included by your plan/add-ons. Unentitled module APIs are hard-blocked.</p>
        </div>
        {entitlements?.legacyAllowAll && <p className="text-sm text-amber-700 bg-amber-50 rounded-sm p-2">Legacy/unscoped subscription state detected; entitlements are not hard-blocked until plan/module mappings are configured.</p>}
        <div className="flex flex-wrap gap-2">
          {(entitlements?.entitlements ?? []).map(e => (
            <span key={e.moduleKey} className="inline-flex items-center gap-1 rounded-full bg-gray-100 px-2.5 py-1 text-xs text-gray-700">
              <span className="font-medium">{e.displayName}</span>
              <span className="text-gray-400">· {e.source}</span>
            </span>
          ))}
          {!entitlements?.entitlements?.length && <p className="text-sm text-gray-500">No entitlements found.</p>}
        </div>
      </section>

      <section className="card p-5 space-y-3">
        <div>
          <h3 className="font-semibold">Usage (tracked, not auto-charged)</h3>
          <p className="text-xs text-gray-500">Current period usage meters are reported for visibility; base/add-on subscription amounts are charged, metered usage is not auto-charged in this pass.</p>
        </div>
        <div className="overflow-x-auto">
          <table className="min-w-full text-left text-sm">
            <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-3 py-2">Meter</th><th className="px-3 py-2">Quantity</th><th className="px-3 py-2">Unit</th><th className="px-3 py-2">Aggregation</th></tr></thead>
            <tbody className="divide-y divide-gray-100">
              {(usage ?? []).map(u => (
                <tr key={u.meterKey}><td className="px-3 py-2">{u.displayName}</td><td className="px-3 py-2">{u.quantity}</td><td className="px-3 py-2">{u.unit}</td><td className="px-3 py-2">{u.aggregation}</td></tr>
              ))}
              {!usage?.length && <tr><td className="px-3 py-2 text-gray-500" colSpan={4}>No usage data recorded for this period.</td></tr>}
            </tbody>
          </table>
        </div>
      </section>

      <section className="card overflow-hidden">
        <div className="flex items-center justify-between border-b border-gray-200 px-5 py-4">
          <div><h3 className="font-semibold">Invoice history</h3><p className="text-xs text-gray-500">Payment status and references for this tenant.</p></div>
          <button type="button" className="text-sm text-brand-700 hover:underline" onClick={refreshInvoices}>Refresh</button>
        </div>
        {invoicesError ? <ErrorBanner error={invoicesError} onRetry={refreshInvoices} /> : invoicesLoading ? <LoadingSpinner message="Loading invoices..." /> : !invoices?.length ? <p className="p-5 text-sm text-gray-500">No subscription invoices yet.</p> : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Due</th><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Payment reference</th><th className="px-5 py-3">Paid</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {invoices.map((invoice: SubscriptionInvoiceDto) => (
                  <tr key={invoice.id}>
                    <td className="px-5 py-3">{formatDate(invoice.dueDate)}</td>
                    <td className="px-5 py-3">{formatAmount(invoice.amount, invoice.currency)}</td>
                    <td className="px-5 py-3">{invoice.status}{invoice.failureReason ? ` · ${invoice.failureReason}` : ''}</td>
                    <td className="px-5 py-3 font-mono text-xs">{invoice.paymentReference || '—'}</td>
                    <td className="px-5 py-3">{formatDate(invoice.paidAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
