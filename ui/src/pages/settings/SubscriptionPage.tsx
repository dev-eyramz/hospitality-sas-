import { confirmAction } from '../../components/shared';
import { useEffect, useState, type FormEvent } from 'react';
import { useLocation } from 'react-router-dom';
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
  const location = useLocation();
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
  const [startTrial, setStartTrial] = useState(false);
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
  const subscriptionStatus = subscription?.status.toLowerCase() ?? '';
  const subscriptionPeriodIsCurrent = !!subscription
    && new Date(subscription.currentPeriodEnd).getTime() > Date.now();
  const freePlanIsActive = subscriptionStatus === 'active'
    && subscription?.planType === 'free' && subscription.amount === 0;
  const activeSubscription = freePlanIsActive
    || subscriptionStatus === 'trialing' && subscriptionPeriodIsCurrent
    || subscriptionStatus === 'active' && subscriptionPeriodIsCurrent
      && (subscription?.lastPaymentAt != null || subscription?.amount === 0);
  const renewableSubscription = ['active', 'past_due', 'payment_failed'].includes(subscriptionStatus)
    && subscription?.planType !== 'free'
    && (subscriptionStatus !== 'active' || subscription?.lastPaymentAt != null)
    && subscription?.pendingPlanType !== 'free'
    && (!subscription?.pendingPlanName || !subscriptionPeriodIsCurrent);
  const hasPendingInvoice = invoices?.some(invoice =>
    invoice.subscriptionId === subscription?.id && invoice.status === 'pending') ?? false;
  const canStartSubscription = (!subscription
    || subscriptionStatus === 'cancelled' || subscriptionStatus === 'expired'
    || (['active', 'trialing'].includes(subscriptionStatus) && !activeSubscription))
    && !subscription?.pendingPlanName;
  const canSchedulePlanChange = subscriptionStatus === 'active'
    && subscription?.planType === 'paid'
    && subscription.lastPaymentAt != null
    && subscriptionPeriodIsCurrent
    && !subscription.cancelAtPeriodEnd;
  const canChoosePlan = canStartSubscription || canSchedulePlanChange;
  const canCancelCurrentPlan = activeSubscription
    && (subscriptionStatus === 'active' || subscriptionStatus === 'trialing');
  const selectedPrice = selectedPlan
    ? applyPlanDiscount(billingCycle === 'annual' ? selectedPlan.annualPrice : selectedPlan.monthlyPrice, selectedPlan)
    : null;
  const trialAvailable = selectedPlan?.planType === 'paid' && (selectedPlan.trialDays ?? 0) > 0;
  const trialSelected = startTrial && trialAvailable;
  const noPaymentRequired = selectedPlan?.planType === 'free' || trialSelected;
  const mobileMoneyPartners = paymentOptions?.partners.filter(partner =>
    partner.accountType.toLowerCase() === 'momo') ?? [];
  const supportedPaymentMethods = [
    ...(paymentOptions?.supportsMobileMoney ? ['mobile_money'] : []),
    ...(paymentOptions?.supportsHostedCardCheckout ? ['card'] : []),
  ];
  const canAutoRenew = !noPaymentRequired
    && paymentMethod === 'mobile_money' && paymentOptions?.supportsAutoRenew === true;

  useEffect(() => {
    if (location.hash !== '#addons' || plansLoading || subscriptionLoading) return;
    const addonsSection = document.getElementById('addons');
    if (!addonsSection) return;
    const behavior = window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
    addonsSection.scrollIntoView({ behavior, block: 'start' });
  }, [location.hash, plansLoading, subscriptionLoading]);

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
    setStartTrial(false);
  }, [selectedPlanId, billingCycle]);

  useEffect(() => {
    if (user?.email) setPaymentEmail(current => current || user.email);
  }, [user?.email]);

  const subscribe = async (event: FormEvent) => {
    event.preventDefault();
    if (!user || !selectedPlan || selectedPrice === null) return;
    const confirmation = trialSelected
      ? `Start your ${selectedPlan.trialDays}-day ${selectedPlan.displayName} trial? No payment is required now. You can subscribe after the trial ends.`
      : selectedPlan.planType === 'free'
        ? `Activate the free ${selectedPlan.displayName} plan? It remains active until you change or cancel it.`
        : `Start ${selectedPlan.displayName} (${billingCycle}) using the platform ${paymentOptions?.provider ?? ''} payment gateway and your ${paymentMethod === 'mobile_money' ? 'external mobile-money account' : 'secure hosted card checkout'}? Access activates automatically after the provider confirms successful payment.${autoRenew ? ' Automatic renewal will also be enabled.' : ''}`;
    if (!await confirmAction(confirmation)) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    setPaymentUrl('');
    try {
      const result = await tenantSubscriptionApi.subscribe({
        tenantId: user.tenantId,
        planId: selectedPlan.id,
        billingCycle,
        paymentMethod: noPaymentRequired ? '' : paymentMethod,
        paymentPhone: !noPaymentRequired && paymentMethod === 'mobile_money' ? paymentPhone : null,
        paymentNetwork: !noPaymentRequired && paymentMethod === 'mobile_money' ? paymentNetwork : null,
        paymentEmail: !noPaymentRequired && (paymentOptions?.provider === 'paystack' || paymentMethod === 'card') ? paymentEmail : null,
        autoRenew: !noPaymentRequired && autoRenew && canAutoRenew,
        startTrial: trialSelected,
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

  const schedulePlanChange = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedPlan || !subscription || !canSchedulePlanChange) return;
    if (selectedPlan.planType !== 'free' && selectedPrice === null) return;
    const effectiveDate = formatDate(subscription.currentPeriodEnd);
    const target = selectedPlan.planType === 'free'
      ? `the free ${selectedPlan.displayName} plan`
      : `${selectedPlan.displayName} (${billingCycle})`;
    const confirmation = selectedPlan.planType === 'free'
      ? `Schedule a change to ${target} for ${effectiveDate}? Your paid package remains available until then; the free plan will start without a charge.`
      : `Schedule a change to ${target} for ${effectiveDate}? Your current package stays active until then. Payment for the new package will be requested at renewal, and access changes only after payment is confirmed.`;
    if (!await confirmAction(confirmation)) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.schedulePlanChange({
        planId: selectedPlan.id,
        billingCycle,
      });
      setMessage(result.message);
      await Promise.all([refreshSubscription(), refreshInvoices()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not schedule the package change.');
      await refreshSubscription();
    } finally {
      setBusy(false);
    }
  };

  const cancelPlanChange = async () => {
    if (!await confirmAction('Cancel the scheduled package change? Your current package will continue.')) return;
    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.cancelPlanChange();
      setMessage(result.message);
      await refreshSubscription();
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not cancel the scheduled package change.');
      await refreshSubscription();
    } finally {
      setBusy(false);
    }
  };

  const setCancellation = async (cancelAtPeriodEnd: boolean) => {
    if (!subscription) return;
    const confirmation = cancelAtPeriodEnd
      ? subscription.planType === 'free'
        ? 'Cancel this free plan now? Access will end immediately.'
        : `Cancel this ${subscriptionStatus === 'trialing' ? 'trial' : 'paid plan'} at ${formatDate(subscription.currentPeriodEnd)}? Access continues until then.`
      : 'Undo the scheduled cancellation? Access continues, but automatic renewal will remain off unless you enable it separately.';
    if (!await confirmAction(confirmation)) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      const result = await tenantSubscriptionApi.setCancellation(cancelAtPeriodEnd);
      setMessage(result.message);
      await Promise.all([refreshSubscription(), refreshEntitlements()]);
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Could not update the cancellation.');
      await Promise.all([refreshSubscription(), refreshEntitlements()]);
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

  if (plansLoading || subscriptionLoading) {
    return (
      <div className="space-y-6">
        <header>
          <h2 className="text-2xl font-bold text-gray-900">Subscription &amp; billing</h2>
          <p className="mt-1 text-sm text-gray-600">Choose a plan, manage renewals, and review invoices.</p>
        </header>
        <LoadingSpinner message="Loading subscription billing..." />
      </div>
    );
  }
  if (plansError || subscriptionError) {
    return (
      <div className="space-y-6">
        <header>
          <h2 className="text-2xl font-bold text-gray-900">Subscription &amp; billing</h2>
          <p className="mt-1 text-sm text-gray-600">
            Billing is available here, but a subscription cannot be started until the required billing data loads.
          </p>
        </header>
        {plansError && <div><p className="mb-2 text-sm font-medium text-gray-700">Available plans</p><ErrorBanner error={plansError} onRetry={refreshPlans} /></div>}
        {subscriptionError && <div><p className="mb-2 text-sm font-medium text-gray-700">Current subscription</p><ErrorBanner error={subscriptionError} onRetry={refreshSubscription} /></div>}
        {invoicesError && <div><p className="mb-2 text-sm font-medium text-gray-700">Invoice history</p><ErrorBanner error={invoicesError} onRetry={refreshInvoices} /></div>}
      </div>
    );
  }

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
              <p className="mt-1 text-sm text-gray-600">
                {subscriptionStatus === 'trialing'
                  ? `Trial ends ${formatDate(subscription.currentPeriodEnd)}`
                  : freePlanIsActive
                    ? 'Free plan · no expiration'
                    : `${subscription.billingCycle} · ${formatAmount(subscription.amount, subscription.currency)} · ${subscription.cancelAtPeriodEnd ? 'ends' : 'renews'} ${formatDate(subscription.currentPeriodEnd)}`}
              </p>
              {subscription.pendingPlanName && (
                <p className="mt-2 text-sm text-brand-700">
                  Change to {subscription.pendingPlanName} ({subscription.pendingBillingCycle}) scheduled for {formatDate(subscription.currentPeriodEnd)}.
                </p>
              )}
              {subscription.cancelAtPeriodEnd && (
                <p className="mt-2 text-sm text-amber-700">
                  Cancellation is scheduled. Access continues through {formatDate(subscription.currentPeriodEnd)}.
                </p>
              )}
            </div>
            <span className={`rounded-full px-3 py-1 text-sm font-medium ${activeSubscription ? 'bg-green-100 text-green-800' : 'bg-amber-100 text-amber-800'}`}>
              {subscription.cancelAtPeriodEnd
                ? 'Cancellation scheduled'
                : subscriptionStatus === 'trialing' ? 'Free trial' : subscription.status}
            </span>
          </div>
          <dl className="mt-4 grid gap-3 text-sm sm:grid-cols-3">
            <div><dt className="text-gray-500">Period started</dt><dd className="font-medium">{formatDate(subscription.currentPeriodStart)}</dd></div>
            <div><dt className="text-gray-500">Last payment</dt><dd className="font-medium">{formatDate(subscription.lastPaymentAt)}</dd></div>
            <div><dt className="text-gray-500">Payment method</dt><dd className="font-medium">
              {freePlanIsActive || subscriptionStatus === 'trialing'
                ? 'No payment required'
                : subscription.tenantPaymentMethod === 'mobile_money'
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
            {subscriptionStatus !== 'trialing'
              && ((subscriptionStatus === 'active'
                  && subscription.planType !== 'free'
                  && subscription.lastPaymentAt != null)
                || subscription.autoRenew)
              && subscription.pendingPlanType !== 'free' && (
              <label className="flex items-start gap-2 text-sm text-gray-700">
                <input
                  type="checkbox"
                  checked={subscription.autoRenew}
                  disabled={autoRenewBusy || (subscription.planType === 'free' && !subscription.autoRenew)
                    || (!subscription.supportsAutoRenew && !subscription.autoRenew)}
                  onChange={event => void updateAutoRenew(event.target.checked)}
                  className="mt-1"
                />
                <span>
                  Automatically request renewal from the saved external mobile-money account.
                  {!subscription.supportsAutoRenew && !subscription.autoRenew && ' Available only with Eganow configured as the platform payment provider.'}
                  {subscription.autoRenew && !subscription.supportsAutoRenew && ' Automatic renewal is unavailable with the current platform payment configuration; turn it off before continuing.'}
                </span>
              </label>
            )}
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
            {subscription.cancelAtPeriodEnd && (
              <button
                type="button"
                className="btn-secondary disabled:opacity-50"
                disabled={busy}
                onClick={() => void setCancellation(false)}
              >
                Undo scheduled cancellation
              </button>
            )}
            {subscription.pendingPlanName && (
              <button
                type="button"
                className="btn-secondary disabled:opacity-50"
                disabled={busy || hasPendingInvoice}
                onClick={() => void cancelPlanChange()}
              >
                Cancel scheduled change
              </button>
            )}
            {!subscription.cancelAtPeriodEnd && canCancelCurrentPlan && (
              <button
                type="button"
                className="btn-secondary disabled:opacity-50"
                disabled={busy || hasPendingInvoice}
                onClick={() => void setCancellation(true)}
              >
                {subscription.planType === 'free' ? 'Cancel free plan' : 'Cancel subscription'}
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
                ? canSchedulePlanChange
                  ? `Schedule a package or billing-cycle change for ${formatDate(subscription.currentPeriodEnd)}. Your current package stays active until then.`
                  : subscription.cancelAtPeriodEnd
                    ? 'Your subscription is scheduled to end. Undo the cancellation before scheduling a package change.'
                    : 'Free plans and trials cannot be changed mid-period. Cancel a free plan now, or wait until the trial ends.'
                : subscription
                  ? canStartSubscription
                    ? 'Your previous plan period has ended. Choose a free plan, start an available trial, or subscribe to another package.'
                    : 'Resolve or renew your current subscription before starting another package.'
                  : 'Choose a free plan, start an available trial, or pay through the platform-configured payment API. Paid access starts after payment is confirmed.'}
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
                    onClick={() => {
                      if (canChoosePlan) {
                        setSelectedPlanId(plan.id);
                        setStartTrial(false);
                        if (plan.planType === 'free') setBillingCycle('monthly');
                      }
                    }}
                    disabled={!canChoosePlan}
                    className={`card p-5 text-left transition-shadow ${canChoosePlan ? 'hover:shadow-md' : 'cursor-default'} ${isCurrentPlan || selectedPlanId === plan.id ? 'border-2 border-brand-500 ring-2 ring-brand-100' : ''}`}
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
                      {plan.planType === 'free'
                        ? 'Free'
                        : price === null
                        ? billingCycle === 'annual' ? 'Annual unavailable' : 'Price not configured'
                        : formatAmount(price, plan.currency)}
                    </span>
                    {listedPrice != null && price != null && price < listedPrice && (
                      <span className="block text-xs text-gray-500">
                        <span className="line-through">{formatAmount(listedPrice, plan.currency)}</span>
                        {' · '}{plan.discountType === 'percentage' ? `${plan.discountValue}% off` : `${formatAmount(plan.discountValue ?? 0, plan.currency)} off`}
                      </span>
                    )}
                    <span className="block text-xs text-gray-500">
                      {plan.planType === 'free' ? 'No payment required' : billingCycle === 'annual' ? 'per year' : 'per month'}
                    </span>
                    {plan.planType === 'paid' && plan.trialDays != null && plan.trialDays > 0 && (
                      <span className="mt-2 block text-xs font-medium text-emerald-700">{plan.trialDays}-day trial available</span>
                    )}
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

          {!!plans?.length && canChoosePlan && (
            <form onSubmit={canSchedulePlanChange ? schedulePlanChange : subscribe} className="card grid gap-4 p-5 md:grid-cols-3 md:items-end">
              <label className="text-sm font-medium text-gray-700">
                Billing cycle
                <select className="input-field mt-1" value={billingCycle} onChange={event => setBillingCycle(event.target.value as BillingCycle)}>
                  <option value="monthly">Monthly</option>
                  <option value="annual" disabled={!selectedPlan?.annualPrice}>Annual</option>
                </select>
              </label>
              {!canSchedulePlanChange && trialAvailable && (
                <label className="flex items-start gap-2 text-sm font-medium text-gray-700 md:col-span-2">
                  <input
                    type="checkbox"
                    checked={trialSelected}
                    onChange={event => {
                      setStartTrial(event.target.checked);
                      if (event.target.checked) setAutoRenew(false);
                    }}
                    className="mt-1"
                  />
                  <span>Start the {selectedPlan?.trialDays}-day free trial. No payment is needed now; this trial can be used once for this package.</span>
                </label>
              )}
              {!canSchedulePlanChange && !noPaymentRequired && (
                <>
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
                </>
              )}
              {!canSchedulePlanChange && !noPaymentRequired && (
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
              )}
              <button
                className="btn-primary disabled:opacity-50"
                disabled={busy || !selectedPlan
                  || (canSchedulePlanChange
                    ? selectedPlan.planType !== 'free' && selectedPrice === null
                      || selectedPlan.planKey === subscription?.planKey
                        && billingCycle === subscription?.billingCycle
                        && !subscription?.pendingPlanName
                    : selectedPrice === null
                      || !noPaymentRequired && (!paymentOptions || !supportedPaymentMethods.length || !paymentMethod
                        || paymentMethod === 'mobile_money' && (!paymentPhone.trim() || !paymentNetwork)
                        || (paymentMethod === 'card' || paymentOptions?.provider === 'paystack') && !paymentEmail.trim()))}
              >
                {busy ? 'Processing…' : canSchedulePlanChange
                  ? selectedPlan?.planKey === subscription?.planKey
                    && billingCycle === subscription?.billingCycle
                    && subscription?.pendingPlanName
                    ? 'Keep current package'
                    : selectedPlan?.planType === 'free'
                      ? `Schedule free plan for ${formatDate(subscription?.currentPeriodEnd ?? null)}`
                      : `Schedule change for ${formatDate(subscription?.currentPeriodEnd ?? null)}`
                  : selectedPrice === null
                    ? 'Select an available plan'
                    : trialSelected
                      ? `Start ${selectedPlan?.trialDays}-day trial`
                      : selectedPlan?.planType === 'free'
                        ? 'Start free plan'
                        : `Subscribe · ${formatAmount(selectedPrice, selectedPlan!.currency)}`}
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

      <section id="addons" className="card p-5 space-y-4 scroll-mt-24">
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
