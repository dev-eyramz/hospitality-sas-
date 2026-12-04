import { confirmAction } from '../../components/shared';
import { useEffect, useState, type FormEvent } from 'react';
import { tenantSubscriptionApi } from '../../lib/services';
import type {
  PlatformModuleDto,
  SubscriptionInvoiceDto,
  TenantSubscriptionPaymentOptionsDto,
  TenantAddonCatalogDto,
  TenantEntitlementsResponse,
  SubscriptionPlanDto,
  TenantUsageSummaryDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

type BillingCycle = 'monthly' | 'annual';
const formatDate = (value: string | null) => value ? new Date(value).toLocaleDateString() : '—';
const formatAmount = (amount: number, currency: string) =>
  new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(amount);
const applyPlanDiscount = (price: number | null, plan: SubscriptionPlanDto) => {
  if (price == null || plan.discountType === 'none' || plan.discountValue == null) return price;
  const discounted = plan.discountType === 'percentage'
    ? price * (1 - plan.discountValue / 100)
    : price - plan.discountValue;
  return Math.round(Math.max(0, discounted) * 100) / 100;
};

export function SubscriptionPage() {
  const { user } = useAuth();
  const { data: plans, loading: plansLoading, error: plansError, refresh: refreshPlans } =
    useApi(() => tenantSubscriptionApi.plans());
  const { data: subscription, loading: subscriptionLoading, error: subscriptionError, refresh: refreshSubscription } =
    useApi(() => tenantSubscriptionApi.get());
  const { data: invoices, loading: invoicesLoading, error: invoicesError, refresh: refreshInvoices } =
    useApi(() => tenantSubscriptionApi.invoices());
  const { data: paymentOptions, error: paymentOptionsError } =
    useApi(() => tenantSubscriptionApi.paymentPartners() as Promise<TenantSubscriptionPaymentOptionsDto>);
  const { data: entitlements, loading: entitlementsLoading, error: entitlementsError, refresh: refreshEntitlements } =
    useApi(() => tenantSubscriptionApi.entitlements() as Promise<TenantEntitlementsResponse>);
  const { data: usage } = useApi(() => tenantSubscriptionApi.usage() as Promise<TenantUsageSummaryDto[]>);
  const { data: moduleCatalog, refresh: refreshModuleCatalog } =
    useApi(() => tenantSubscriptionApi.modules() as Promise<PlatformModuleDto[]>);
  const { data: addonCatalog, error: addonsError, refresh: refreshAddons } =
    useApi(() => tenantSubscriptionApi.addons() as Promise<TenantAddonCatalogDto>);
  const [selectedPlanId, setSelectedPlanId] = useState('');
  const [billingCycle, setBillingCycle] = useState<BillingCycle>('monthly');
  const [paymentMethod, setPaymentMethod] = useState('');
  const [paymentPhone, setPaymentPhone] = useState('');
  const [paymentNetwork, setPaymentNetwork] = useState('');
  const [paymentEmail, setPaymentEmail] = useState('');
  const [showRenewalForm, setShowRenewalForm] = useState(false);
  const [autoRenew, setAutoRenew] = useState(false);
  const [busy, setBusy] = useState(false);
  const [autoRenewBusy, setAutoRenewBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [paymentUrl, setPaymentUrl] = useState('');
  const [actionError, setActionError] = useState('');
  const [requestModuleKey, setRequestModuleKey] = useState('');
  const [addonRequestReason, setAddonRequestReason] = useState('');
  const [addonBusyKey, setAddonBusyKey] = useState('');

  const selectedPlan = plans?.find(plan => plan.id === selectedPlanId) ?? null;
  const activeSubscription = subscription?.status.toLowerCase() === 'active';
  const renewableSubscription = ['active', 'past_due', 'payment_failed'].includes(subscription?.status.toLowerCase() ?? '');
  const hasPendingInvoice = invoices?.some(invoice =>
    invoice.subscriptionId === subscription?.id && invoice.status === 'pending') ?? false;
  const canStartSubscription = !subscription || subscription.status.toLowerCase() === 'cancelled';
  const selectedPrice = selectedPlan
    ? applyPlanDiscount(billingCycle === 'annual' ? selectedPlan.annualPrice : selectedPlan.monthlyPrice, selectedPlan)
    : null;
  const mobileMoneyPartners = paymentOptions?.partners.filter(partner =>
    partner.accountType.toLowerCase() === 'momo') ?? [];
  const supportedPaymentMethods = [
    ...(paymentOptions?.supportsMobileMoney ? ['mobile_money'] : []),
    ...(paymentOptions?.supportsHostedCardCheckout ? ['card'] : []),
  ];
  const canAutoRenew = paymentMethod === 'mobile_money' && paymentOptions?.supportsAutoRenew === true;

  useEffect(() => {
    if (!paymentOptions) return;
    const methods = [
      ...(paymentOptions.supportsMobileMoney ? ['mobile_money'] : []),
      ...(paymentOptions.supportsHostedCardCheckout ? ['card'] : []),
    ];
    setPaymentMethod(current => methods.includes(current)
      ? current
      : methods[0] ?? '');
  }, [paymentOptions]);

  useEffect(() => {
    if (user?.email) setPaymentEmail(current => current || user.email);
  }, [user?.email]);

  const subscribe = async (event: FormEvent) => {
    event.preventDefault();
    if (!user || !selectedPlan || selectedPrice === null) return;
    if (!await confirmAction(`Start ${selectedPlan.displayName} (${billingCycle}) using the platform ${paymentOptions?.provider ?? ''} payment gateway and your ${paymentMethod === 'mobile_money' ? 'external mobile-money account' : 'secure hosted card checkout'}? Access activates automatically after the provider confirms successful payment.${autoRenew ? ' Automatic renewal will also be enabled.' : ''}`)) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    setPaymentUrl('');
    try {
      const result = await tenantSubscriptionApi.subscribe({
        tenantId: user.tenantId,
        planId: selectedPlan.id,
        billingCycle,
        paymentMethod,
        paymentPhone: paymentMethod === 'mobile_money' ? paymentPhone : null,
        paymentNetwork: paymentMethod === 'mobile_money' ? paymentNetwork : null,
        paymentEmail: paymentOptions?.provider === 'paystack' || paymentMethod === 'card' ? paymentEmail : null,
        autoRenew: autoRenew && canAutoRenew,
      });
      setMessage(result.message);
      setPaymentUrl(result.paymentUrl ?? '');
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not start the subscription.');
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } finally {
      setBusy(false);
    }
  };

  const updateAutoRenew = async (enabled: boolean) => {
    setAutoRenewBusy(true);
    setActionError('');
    setMessage('');
    setPaymentUrl('');
    try {
      const result = await tenantSubscriptionApi.setAutoRenew(enabled);
      setMessage(result.message);
      await refreshSubscription();
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not update automatic renewal.');
    } finally {
      setAutoRenewBusy(false);
    }
  };

  const renewNow = async (event: FormEvent) => {
    event.preventDefault();
    if (!await confirmAction(`Pay the next subscription period through the platform ${paymentOptions?.provider ?? ''} payment gateway? Access updates after the provider confirms success.`)) return;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.renew({
        paymentMethod,
        paymentPhone: paymentMethod === 'mobile_money' ? paymentPhone : null,
        paymentNetwork: paymentMethod === 'mobile_money' ? paymentNetwork : null,
        paymentEmail: paymentOptions?.provider === 'paystack' || paymentMethod === 'card' ? paymentEmail : null,
      });
      setMessage(result.message);
      setPaymentUrl(result.paymentUrl ?? '');
      setShowRenewalForm(false);
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not renew the subscription.');
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } finally {
      setBusy(false);
    }
  };

  const addAddon = async (moduleKey: string, displayName: string, price: number, currency: string) => {
    if (!await confirmAction(`Add ${displayName} for ${formatAmount(price, currency)} starting next billing period?`)) return;
    setAddonBusyKey(moduleKey);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.addAddon(moduleKey);
      setMessage(result.message);
      await Promise.all([refreshAddons(), refreshInvoices()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not add this module.');
    } finally {
      setAddonBusyKey('');
    }
  };

  const requestAddon = async (event: FormEvent) => {
    event.preventDefault();
    if (!requestModuleKey) return;
    setAddonBusyKey(requestModuleKey);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.requestAddon(requestModuleKey, addonRequestReason.trim() || null);
      setMessage(result.message);
      setRequestModuleKey('');
      setAddonRequestReason('');
      await refreshAddons();
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not request this module.');
    } finally {
      setAddonBusyKey('');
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
      {paymentUrl && <a className="inline-flex text-sm font-medium text-brand-700 underline" href={paymentUrl} target="_blank" rel="noopener noreferrer">Continue to secure payment</a>}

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
            <div><dt className="text-gray-500">Payment method</dt><dd className="font-medium">
              {subscription.tenantPaymentMethod === 'mobile_money'
                ? `External mobile money via ${paymentOptions?.provider ?? 'platform provider'}`
                : subscription.tenantPaymentMethod === 'card'
                  ? `Card via ${paymentOptions?.provider ?? 'platform provider'}`
                  : subscription.tenantPaymentMethod === 'eganow'
                    ? 'Legacy Eganow payout'
                    : subscription.tenantPaymentMethod || 'Not set'}
              {subscription.tenantPaymentNetwork ? ` · ${subscription.tenantPaymentNetwork}` : ''}
            </dd></div>
          </dl>
          <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-gray-200 pt-4">
            <label className="flex items-start gap-2 text-sm text-gray-700">
              <input
                type="checkbox"
                checked={subscription.autoRenew}
                disabled={autoRenewBusy || (!subscription.supportsAutoRenew && !subscription.autoRenew)}
                onChange={event => void updateAutoRenew(event.target.checked)}
                className="mt-1"
              />
              <span>
                Automatically request renewal from the saved external mobile-money account.
                {!subscription.supportsAutoRenew && !subscription.autoRenew && ' Available only with Eganow configured as the platform payment provider.'}
                {subscription.autoRenew && !subscription.supportsAutoRenew && ' Automatic renewal is unavailable with the current platform payment configuration; turn it off before continuing.'}
              </span>
            </label>
            {!subscription.autoRenew && renewableSubscription && (
              <button
                type="button"
                className="btn-secondary disabled:opacity-50"
                disabled={busy || hasPendingInvoice}
                onClick={() => setShowRenewalForm(current => !current)}
              >
                {showRenewalForm ? 'Cancel renewal' : hasPendingInvoice ? 'Payment pending' : 'Pay next period now'}
              </button>
            )}
          </div>
          {showRenewalForm && renewableSubscription && (
            <form onSubmit={renewNow} className="mt-4 grid gap-4 border-t border-gray-200 pt-4 md:grid-cols-3 md:items-end">
              <label className="text-sm font-medium text-gray-700">
                Debit method
                <select
                  className="input-field mt-1"
                  value={paymentMethod}
                  onChange={event => {
                    setPaymentMethod(event.target.value);
                    setPaymentUrl('');
                    if (event.target.value !== 'mobile_money') setAutoRenew(false);
                  }}
                  required
                  disabled={!supportedPaymentMethods.length}
                >
                  {paymentOptions?.supportsMobileMoney && <option value="mobile_money">External mobile money</option>}
                  {paymentOptions?.supportsHostedCardCheckout && <option value="card">Card · secure hosted checkout</option>}
                </select>
              </label>
              {paymentMethod === 'mobile_money' && (
                <>
                  <label className="text-sm font-medium text-gray-700">
                    Mobile-money partner
                    <select className="input-field mt-1" value={paymentNetwork} onChange={event => setPaymentNetwork(event.target.value)} required>
                      <option value="">Select partner</option>
                      {mobileMoneyPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
                    </select>
                  </label>
                  <label className="text-sm font-medium text-gray-700">
                    External debit phone
                    <input className="input-field mt-1" type="tel" autoComplete="tel" value={paymentPhone} onChange={event => setPaymentPhone(event.target.value)} required />
                  </label>
                </>
              )}
              {(paymentMethod === 'card' || paymentOptions?.provider === 'paystack') && (
                <label className="text-sm font-medium text-gray-700">
                  Checkout email
                  <input className="input-field mt-1" type="email" autoComplete="email" value={paymentEmail} onChange={event => setPaymentEmail(event.target.value)} required />
                </label>
              )}
              {paymentMethod === 'card' && (
                <p className="text-sm text-gray-600 md:col-span-2">Card details are entered only on Paystack’s secure checkout. This app never stores card numbers or security codes.</p>
              )}
              {paymentOptionsError && <p role="alert" className="text-sm text-red-700 md:col-span-3">{paymentOptionsError}</p>}
              {!paymentOptionsError && paymentOptions && !supportedPaymentMethods.length && (
                <p role="alert" className="text-sm text-amber-700 md:col-span-3">The platform payment provider does not currently offer a supported subscription payment method.</p>
              )}
              <button
                className="btn-primary disabled:opacity-50"
                disabled={busy || !paymentOptions || !supportedPaymentMethods.length || !paymentMethod
                  || paymentMethod === 'mobile_money' && (!paymentPhone.trim() || !paymentNetwork)
                  || (paymentMethod === 'card' || paymentOptions?.provider === 'paystack') && !paymentEmail.trim()}
              >
                {busy ? 'Processing…' : 'Continue to payment'}
              </button>
            </form>
          )}
        </section>
      )}

      <section className="space-y-4">
          <div>
            <h3 className="text-lg font-semibold text-gray-900">Available plans</h3>
            <p className="text-sm text-gray-600">
              {activeSubscription
                ? 'Compare available plans and pricing. Contact the platform administrator to change your subscription.'
                : subscription
                  ? 'Resolve or renew your current subscription before starting another package.'
                  : 'Choose a package and pay through the platform-configured payment API using your external debit account. Access activates after the provider confirms payment.'}
            </p>
          </div>
          {!plans?.length ? <div className="card p-5 text-sm text-gray-500">No subscription plans are currently available. Contact the platform administrator.</div> : (
            <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
              {plans.map(plan => {
                const listedPrice = billingCycle === 'annual' ? plan.annualPrice : plan.monthlyPrice;
                const price = applyPlanDiscount(listedPrice, plan);
                const isCurrentPlan = activeSubscription && plan.planKey === subscription?.planKey;
                return (
                  <button
                    type="button"
                    key={plan.id}
                    onClick={() => { if (canStartSubscription) setSelectedPlanId(plan.id); }}
                    disabled={!canStartSubscription}
                    className={`card p-5 text-left transition-shadow ${canStartSubscription ? 'hover:shadow-md' : 'cursor-default'} ${isCurrentPlan || selectedPlanId === plan.id ? 'border-2 border-brand-500 ring-2 ring-brand-100' : ''}`}
                  >
                    <span className="flex items-start justify-between gap-2">
                      <span className="text-lg font-semibold text-gray-900">{plan.displayName}</span>
                      <span className="flex items-center gap-2">
                        {isCurrentPlan && <span className="rounded-full bg-green-100 px-2 py-1 text-xs font-medium text-green-800">Current plan</span>}
                        <span className="rounded-sm bg-gray-100 px-2 py-1 text-xs text-gray-600">{plan.planKey}</span>
                      </span>
                    </span>
                    {plan.description && <span className="mt-2 block text-sm text-gray-600">{plan.description}</span>}
                    {!!plan.bundleKeys?.length && <span className="mt-3 block text-xs font-medium uppercase tracking-wide text-brand-700">Includes {plan.bundleKeys.map(key => key.toUpperCase()).join(' + ')}</span>}
                    <span className="mt-4 block text-2xl font-bold text-gray-900">
                      {price === null
                        ? billingCycle === 'annual' ? 'Annual unavailable' : 'Price not configured'
                        : formatAmount(price, plan.currency)}
                    </span>
                    {listedPrice != null && price != null && price < listedPrice && (
                      <span className="block text-xs text-gray-500">
                        <span className="line-through">{formatAmount(listedPrice, plan.currency)}</span>
                        {' · '}{plan.discountType === 'percentage' ? `${plan.discountValue}% off` : `${formatAmount(plan.discountValue ?? 0, plan.currency)} off`}
                      </span>
                    )}
                    <span className="block text-xs text-gray-500">{billingCycle === 'annual' ? 'per year' : 'per month'}</span>
                    <span className="mt-4 block text-xs text-gray-500">{plan.maxVenues ?? 'Unlimited'} venues · {plan.maxStaff ?? 'Unlimited'} staff</span>
                    {!!plan.moduleKeys?.length && (
                      <span className="mt-3 block text-xs text-gray-600">
                        {plan.moduleKeys.slice(0, 5).map(key => moduleCatalog?.find(module => module.moduleKey === key)?.displayName || key).join(' · ')}
                        {plan.moduleKeys.length > 5 ? ` · +${plan.moduleKeys.length - 5} more` : ''}
                      </span>
                    )}
                  </button>
                );
              })}
            </div>
          )}

          {!!plans?.length && canStartSubscription && (
            <form onSubmit={subscribe} className="card grid gap-4 p-5 md:grid-cols-3 md:items-end">
              <label className="text-sm font-medium text-gray-700">
                Billing cycle
                <select className="input-field mt-1" value={billingCycle} onChange={event => setBillingCycle(event.target.value as BillingCycle)}>
                  <option value="monthly">Monthly</option>
                  <option value="annual" disabled={!selectedPlan?.annualPrice}>Annual</option>
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">
                Payment method
                <select
                  className="input-field mt-1"
                  value={paymentMethod}
                  required
                  onChange={event => {
                    const selected = event.target.value;
                    setPaymentMethod(selected);
                    setPaymentUrl('');
                    if (selected !== 'mobile_money' || !canAutoRenew) setAutoRenew(false);
                  }}
                  disabled={!supportedPaymentMethods.length}
                >
                  {paymentOptions?.supportsMobileMoney && <option value="mobile_money">External mobile money</option>}
                  {paymentOptions?.supportsHostedCardCheckout && <option value="card">Card · secure hosted checkout</option>}
                </select>
              </label>
              {paymentMethod === 'mobile_money' && (
                <>
                  <label className="text-sm font-medium text-gray-700">
                    Mobile-money partner
                    <select className="input-field mt-1" value={paymentNetwork} onChange={event => setPaymentNetwork(event.target.value)} required>
                      <option value="">Select partner</option>
                      {mobileMoneyPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
                    </select>
                  </label>
                  <label className="text-sm font-medium text-gray-700">
                    External debit phone
                    <input className="input-field mt-1" type="tel" autoComplete="tel" value={paymentPhone} onChange={event => setPaymentPhone(event.target.value)} required />
                  </label>
                </>
              )}
              {(paymentMethod === 'card' || paymentOptions?.provider === 'paystack') && (
                <label className="text-sm font-medium text-gray-700">
                  Checkout email
                  <input className="input-field mt-1" type="email" autoComplete="email" value={paymentEmail} onChange={event => setPaymentEmail(event.target.value)} required />
                </label>
              )}
              {paymentMethod === 'card' && (
                <p className="text-sm text-gray-600 md:col-span-2">Card details are entered only on Paystack’s secure checkout. This app never stores card numbers or security codes.</p>
              )}
              {paymentOptionsError && <p role="alert" className="text-sm text-red-700 md:col-span-3">{paymentOptionsError}</p>}
              {!paymentOptionsError && paymentOptions && !supportedPaymentMethods.length && (
                <p role="alert" className="text-sm text-amber-700 md:col-span-3">The platform payment provider does not currently offer a supported subscription payment method.</p>
              )}
              <label className="flex items-start gap-2 text-sm font-medium text-gray-700">
                <input
                  type="checkbox"
                  checked={autoRenew}
                  disabled={!canAutoRenew}
                  onChange={event => setAutoRenew(event.target.checked)}
                  className="mt-1"
                />
                <span>
                  Automatically request renewal from this external mobile-money account.
                  {!canAutoRenew && ' Available only for mobile money when Eganow is the platform payment provider.'}
                </span>
              </label>
              <button
                className="btn-primary disabled:opacity-50"
                disabled={busy || !paymentOptions || !supportedPaymentMethods.length || !selectedPlan || selectedPrice === null || !paymentMethod
                  || paymentMethod === 'mobile_money' && (!paymentPhone.trim() || !paymentNetwork)
                  || (paymentMethod === 'card' || paymentOptions?.provider === 'paystack') && !paymentEmail.trim()}
              >
                {busy ? 'Processing…' : selectedPrice === null ? 'Select an available plan' : `Subscribe · ${formatAmount(selectedPrice, selectedPlan!.currency)}`}
              </button>
            </form>
          )}
      </section>

      <section className="card p-5 space-y-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="font-semibold">Module entitlements</h3>
            <p className="text-xs text-gray-500">Modules included by your plan/add-ons. Unentitled module APIs are hard-blocked.</p>
          </div>
          <button
            type="button"
            className="btn-secondary text-sm"
            disabled={entitlementsLoading}
            onClick={() => void Promise.all([refreshPlans(), refreshModuleCatalog(), refreshEntitlements()])}
          >
            {entitlementsLoading ? 'Refreshing…' : 'Refresh package details'}
          </button>
        </div>
        {entitlementsError && <ErrorBanner error={entitlementsError} onRetry={refreshEntitlements} />}
        {entitlements?.legacyAllowAll && <p className="text-sm text-amber-700 bg-amber-50 rounded-sm p-2">Legacy/unscoped subscription state detected; entitlements are not hard-blocked until plan/module mappings are configured.</p>}
        <div className="flex flex-wrap gap-2">
          {(entitlements?.entitlements ?? []).map(e => (
            <span key={e.moduleKey} className="inline-flex items-center gap-1 rounded-full bg-gray-100 px-2.5 py-1 text-xs text-gray-700">
              <span className="font-medium">{e.displayName}</span>
              <span className="text-gray-400">· {e.source}</span>
            </span>
          ))}
          {entitlementsLoading && <p className="text-sm text-gray-500">Loading package entitlements…</p>}
          {!entitlementsLoading && !entitlementsError && !entitlements?.entitlements?.length && <p className="text-sm text-gray-500">No entitlements found.</p>}
        </div>
      </section>

      <section className="card p-5 space-y-4">
        <div>
          <h3 className="font-semibold">Add-on services</h3>
          <p className="text-xs text-gray-500">Self-service add-ons are scheduled for your next billing period. Other modules can be requested for platform-admin approval.</p>
        </div>
        {addonsError && <ErrorBanner error={addonsError} onRetry={refreshAddons} />}
        {!activeSubscription && <p className="text-sm text-gray-500">Start an active package subscription before adding services.</p>}
        {!!activeSubscription && (
          <>
            <div className="grid gap-3 md:grid-cols-2">
              {(addonCatalog?.availableAddons ?? []).map(addon => {
                const isAnnual = subscription?.billingCycle === 'annual';
                const price = isAnnual ? addon.annualPrice : addon.monthlyPrice;
                return (
                  <div key={addon.moduleKey} className="rounded-lg border border-gray-200 p-4">
                    <div className="flex items-start justify-between gap-3">
                      <div><h4 className="font-medium text-gray-900">{addon.displayName}</h4>{addon.description && <p className="mt-1 text-xs text-gray-500">{addon.description}</p>}</div>
                      <span className="shrink-0 text-sm font-semibold text-gray-700">{price === null ? 'Price unavailable' : formatAmount(price ?? 0, addon.currency)}{price !== null ? ` / ${isAnnual ? 'year' : 'month'}` : ''}</span>
                    </div>
                    <button
                      type="button"
                      disabled={!!addonBusyKey || price === null}
                      className="btn-primary mt-3 disabled:opacity-50"
                      onClick={() => price !== null && void addAddon(addon.moduleKey, addon.displayName, price, addon.currency)}
                    >
                      {addonBusyKey === addon.moduleKey ? 'Adding…' : 'Add for next billing period'}
                    </button>
                  </div>
                );
              })}
              {!addonCatalog?.availableAddons.length && <p className="text-sm text-gray-500">No self-service add-ons are available for this package.</p>}
            </div>

            {!!addonCatalog?.activeAddons.length && (
              <div>
                <h4 className="text-sm font-medium text-gray-800">Active or scheduled add-ons</h4>
                <ul className="mt-2 space-y-1 text-sm text-gray-600">
                  {addonCatalog.activeAddons.map(addon => (
                    <li key={addon.id}>{addon.moduleName} · {formatAmount(addon.amount, addon.currency)} / {addon.billingCycle || subscription.billingCycle} · starts {formatDate(addon.startsAt)}</li>
                  ))}
                </ul>
              </div>
            )}

            <form onSubmit={requestAddon} className="grid gap-3 rounded-lg bg-gray-50 p-4 md:grid-cols-[1fr_2fr_auto] md:items-end">
              <label className="text-sm font-medium text-gray-700">
                Request another module
                <select required className="input-field mt-1" value={requestModuleKey} onChange={event => setRequestModuleKey(event.target.value)}>
                  <option value="">Select a module</option>
                  {(addonCatalog?.requestableModules ?? []).map(module => <option key={module.moduleKey} value={module.moduleKey}>{module.displayName}</option>)}
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">
                Reason (optional)
                <input className="input-field mt-1" maxLength={500} value={addonRequestReason} onChange={event => setAddonRequestReason(event.target.value)} />
              </label>
              <button type="submit" className="btn-secondary disabled:opacity-50" disabled={!requestModuleKey || !!addonBusyKey}>
                {addonBusyKey === requestModuleKey ? 'Sending…' : 'Request add-on'}
              </button>
            </form>

            {!!addonCatalog?.requests.length && (
              <div className="text-sm">
                <h4 className="font-medium text-gray-800">Your add-on requests</h4>
                <ul className="mt-2 space-y-1 text-gray-600">
                  {addonCatalog.requests.map(request => <li key={request.id}>{request.moduleName} · <span className="capitalize">{request.status}</span>{request.reason ? ` · ${request.reason}` : ''}</li>)}
                </ul>
              </div>
            )}
          </>
        )}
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
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Due</th><th className="px-5 py-3">Amount</th><th className="px-5 py-3">Method</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Payment reference</th><th className="px-5 py-3">Paid</th></tr></thead>
              <tbody className="divide-y divide-gray-100">
                {invoices.map((invoice: SubscriptionInvoiceDto) => (
                  <tr key={invoice.id}>
                    <td className="px-5 py-3">{formatDate(invoice.dueDate)}</td>
                    <td className="px-5 py-3">{formatAmount(invoice.amount, invoice.currency)}</td>
                    <td className="px-5 py-3">{invoice.paymentMethod || '—'}{invoice.paymentNetwork ? ` · ${invoice.paymentNetwork}` : ''}{invoice.paymentPhone ? ` · ${invoice.paymentPhone}` : ''}</td>
                    <td className="px-5 py-3">{invoice.status}{invoice.status === 'pending' && invoice.gatewayConfigId ? ' · awaiting Platform Admin reconciliation' : ''}{invoice.failureReason ? ` · ${invoice.failureReason}` : ''}</td>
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
