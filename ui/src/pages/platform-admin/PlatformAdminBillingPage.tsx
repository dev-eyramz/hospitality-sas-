import { confirmAction } from '../../components/shared';
import { useState, useEffect } from 'react';
import { Receipt, Settings, CreditCard, FileText, RefreshCw, XCircle, CheckCircle, AlertCircle, Boxes } from 'lucide-react';
import { usePlatformAdminAuth } from '../../hooks/usePlatformAdminAuth';
import type { SubscriptionPlan, TenantSubscription, SubscriptionInvoice, PlatformBillingConfig, PlatformModuleCatalogItem, TenantModuleSubscriptionItem, TenantEntitlementsResult, TenantUsageSummaryItem } from '../../lib/platformAdminTypes';

const API_BASE = '/api/v1';

export function PlatformAdminBillingPage() {
  const { token } = usePlatformAdminAuth();
  const [activeTab, setActiveTab] = useState<'subscriptions' | 'plans' | 'modules' | 'invoices' | 'config'>('subscriptions');
  const [plans, setPlans] = useState<SubscriptionPlan[]>([]);
  const [subscriptions, setSubscriptions] = useState<TenantSubscription[]>([]);
  const [invoices, setInvoices] = useState<SubscriptionInvoice[]>([]);
  const [billingConfig, setBillingConfig] = useState<PlatformBillingConfig | null>(null);
  const [modules, setModules] = useState<PlatformModuleCatalogItem[]>([]);
  const [tenantModuleSubs, setTenantModuleSubs] = useState<TenantModuleSubscriptionItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [actionMessage, setActionMessage] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

  useEffect(() => {
    loadAll();
  }, [activeTab]);

  async function loadAll() {
    setLoading(true);
    setError(null);
    try {
      const [plansRes, subsRes, invoicesRes, configRes, modulesRes, tenantModRes] = await Promise.all([
        fetch(`${API_BASE}/platform-admin/subscriptions/plans`, { headers }),
        fetch(`${API_BASE}/platform-admin/subscriptions`, { headers }),
        fetch(`${API_BASE}/platform-admin/subscriptions/invoices`, { headers }),
        fetch(`${API_BASE}/platform-admin/subscriptions/billing-config`, { headers }),
        fetch(`${API_BASE}/platform-admin/subscriptions/modules`, { headers }),
        fetch(`${API_BASE}/platform-admin/subscriptions/tenant-modules`, { headers }),
      ]);

      const failures: string[] = [];
      const readError = async (res: Response, label: string) => {
        if (res.ok) return null;
        if (res.status === 404 && label === 'Billing config') return null;
        const data = await res.json().catch(() => ({}));
        return `${label}: ${data.error || data.message || `Request failed (${res.status})`}`;
      };

      if (plansRes.ok) setPlans(await plansRes.json());
      else failures.push((await readError(plansRes, 'Plans')) || 'Plans: failed to load');

      if (subsRes.ok) setSubscriptions(await subsRes.json());
      else failures.push((await readError(subsRes, 'Subscriptions')) || 'Subscriptions: failed to load');

      if (invoicesRes.ok) setInvoices(await invoicesRes.json());
      else failures.push((await readError(invoicesRes, 'Invoices')) || 'Invoices: failed to load');

      if (configRes.ok) setBillingConfig(await configRes.json());
      else {
        setBillingConfig(null);
        const configFailure = await readError(configRes, 'Billing config');
        if (configFailure) failures.push(configFailure);
      }
      if (modulesRes.ok) setModules(await modulesRes.json());
      if (tenantModRes.ok) setTenantModuleSubs(await tenantModRes.json());

      if (failures.length) setError(failures.join('\n'));
    } catch (e: any) {
      setError(e?.message || 'Failed to load billing data.');
    }
    setLoading(false);
  }

  async function cancelSubscription(subscriptionId: string) {
    if (!await confirmAction('Cancel this subscription? The tenant will lose access at the end of their billing period.')) return;
    setActionMessage(null);
    setActionError(null);
    try {
      const res = await fetch(`${API_BASE}/platform-admin/subscriptions/${subscriptionId}/cancel`, {
        method: 'POST', headers
      });
      if (res.ok) {
        setActionMessage('Subscription cancelled.');
        loadAll();
      } else {
        const data = await res.json().catch(() => ({}));
        setActionError(data.error || data.message || 'Failed to cancel subscription.');
      }
    } catch (e: any) {
      setActionError(e?.message || 'Failed to cancel subscription.');
    }
  }

  async function renewSubscription(subscriptionId: string) {
    setActionMessage(null);
    setActionError(null);
    try {
      const res = await fetch(`${API_BASE}/platform-admin/subscriptions/${subscriptionId}/renew`, {
        method: 'POST', headers
      });
      if (res.ok) {
        setActionMessage('Renewal processed.');
        loadAll();
      } else {
        const data = await res.json().catch(() => ({}));
        setActionError(data.error || data.message || 'Failed to renew subscription.');
      }
    } catch (e: any) {
      setActionError(e?.message || 'Failed to renew subscription.');
    }
  }

  const tabs = [
    { key: 'subscriptions', label: 'Subscriptions', icon: <CreditCard size={16} /> },
    { key: 'plans', label: 'Plans', icon: <Receipt size={16} /> },
    { key: 'modules', label: 'Modules & Entitlements', icon: <Boxes size={16} /> },
    { key: 'invoices', label: 'Invoices', icon: <FileText size={16} /> },
    { key: 'config', label: 'Billing Config', icon: <Settings size={16} /> },
  ];

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <div>
          <h2 className="text-2xl font-bold text-slate-800">Subscription Billing</h2>
          <p className="text-sm text-slate-500 mt-1">Manage tenant subscriptions and platform billing via Eganow</p>
        </div>
        <div className="flex items-center gap-3">
          <div className="px-3 py-1.5 bg-emerald-50 rounded-lg border border-emerald-200">
            <span className="text-xs font-semibold text-emerald-700">
              {subscriptions.filter(s => s.status === 'active').length} Active
            </span>
          </div>
          <div className="px-3 py-1.5 bg-amber-50 rounded-lg border border-amber-200">
            <span className="text-xs font-semibold text-amber-700">
              {subscriptions.filter(s => s.status === 'past_due').length} Past Due
            </span>
          </div>
        </div>
      </div>

      {error && (
        <div role="alert" className="p-4 bg-red-50 border border-red-200 rounded-xl">
          <p className="text-sm font-medium text-red-800">Could not load some billing data</p>
          <p className="mt-1 text-sm text-red-700 whitespace-pre-wrap wrap-break-word">{error}</p>
        </div>
      )}
      {actionError && (
        <div role="alert" className="p-4 bg-red-50 border border-red-200 rounded-xl">
          <p className="text-sm font-medium text-red-800">Action failed</p>
          <p className="mt-1 text-sm text-red-700 whitespace-pre-wrap wrap-break-word">{actionError}</p>
        </div>
      )}
      {actionMessage && (
        <div role="status" className="p-4 bg-emerald-50 border border-emerald-200 rounded-xl text-sm text-emerald-700">{actionMessage}</div>
      )}

      {/* Tabs */}
      <div className="workspace-tabs" role="tablist" aria-label="Subscription billing sections">
        {tabs.map((tab, index) => (
          <button
            key={tab.key}
            id={`billing-tab-${tab.key}`}
            type="button"
            role="tab"
            aria-selected={activeTab === tab.key}
            aria-controls="billing-tabpanel"
            tabIndex={activeTab === tab.key ? 0 : -1}
            onClick={() => setActiveTab(tab.key as any)}
            onKeyDown={event => {
              const nextIndex = event.key === 'ArrowRight' ? (index + 1) % tabs.length
                : event.key === 'ArrowLeft' ? (index - 1 + tabs.length) % tabs.length
                  : event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : -1;
              if (nextIndex < 0) return;
              event.preventDefault();
              const nextTab = tabs[nextIndex];
              if (!nextTab) return;
              setActiveTab(nextTab.key as any);
              document.getElementById(`billing-tab-${nextTab.key}`)?.focus();
            }}
            className="workspace-tab"
          >
            {tab.icon}
            {tab.label}
          </button>
        ))}
      </div>

      <div id="billing-tabpanel" role="tabpanel" aria-labelledby={`billing-tab-${activeTab}`} tabIndex={0} className="min-w-0">
      {loading ? (
        <div className="flex items-center justify-center py-12">
          <RefreshCw className="animate-spin text-indigo-500" size={24} />
        </div>
      ) : (
        <>
          {activeTab === 'subscriptions' && (
            <SubscriptionsTab
              subscriptions={subscriptions}
              onCancel={cancelSubscription}
              onRenew={renewSubscription}
            />
          )}
          {activeTab === 'plans' && <PlansTab plans={plans} modules={modules} onCreated={loadAll} />}
          {activeTab === 'modules' && <ModulesTab modules={modules} plans={plans} subscriptions={subscriptions} tenantModuleSubs={tenantModuleSubs} onChanged={loadAll} />}
          {activeTab === 'invoices' && <InvoicesTab invoices={invoices} />}
          {activeTab === 'config' && (
            <BillingConfigTab config={billingConfig} onSaved={loadAll} />
          )}
        </>
      )}
      </div>
    </div>
  );
}

function SubscriptionsTab({
  subscriptions,
  onCancel,
  onRenew,
}: {
  subscriptions: TenantSubscription[];
  onCancel: (id: string) => void;
  onRenew: (id: string) => void;
}) {
  const statusColors: Record<string, string> = {
    active: 'bg-emerald-50 text-emerald-700 border-emerald-200',
    pending: 'bg-amber-50 text-amber-700 border-amber-200',
    past_due: 'bg-red-50 text-red-700 border-red-200',
    cancelled: 'bg-slate-100 text-slate-600 border-slate-200',
    expired: 'bg-slate-100 text-slate-500 border-slate-200',
  };

  return (
    <div className="bg-white rounded-xl border border-slate-200 overflow-hidden">
      <div className="overflow-x-auto">
        <table className="w-full">
          <thead className="bg-slate-50 border-b border-slate-200">
            <tr>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Tenant</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Plan</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Amount</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Status</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Period</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Payment</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Actions</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {subscriptions.length === 0 ? (
              <tr>
                <td colSpan={7} className="px-4 py-8 text-center text-sm text-slate-400">
                  No subscriptions yet
                </td>
              </tr>
            ) : (
              subscriptions.map(sub => (
                <tr key={sub.id} className="hover:bg-slate-50/50">
                  <td className="px-4 py-3">
                    <div>
                      <div className="text-sm font-medium text-slate-800">{sub.tenantName}</div>
                      <div className="text-xs text-slate-400">{sub.subdomain}</div>
                    </div>
                  </td>
                  <td className="px-4 py-3">
                    <div className="text-sm font-medium text-slate-700">{sub.planName}</div>
                    <div className="text-xs text-slate-400">{sub.billingCycle}</div>
                  </td>
                  <td className="px-4 py-3 text-sm font-semibold text-slate-700">
                    {sub.currency} {sub.amount.toFixed(2)}
                  </td>
                  <td className="px-4 py-3">
                    <span className={`inline-flex px-2 py-0.5 text-xs font-medium rounded-full border ${statusColors[sub.status] || 'bg-slate-100 text-slate-600'}`}>
                      {sub.status.replace('_', ' ')}
                    </span>
                  </td>
                  <td className="px-4 py-3 text-xs text-slate-500">
                    <div>{new Date(sub.currentPeriodStart).toLocaleDateString()}</div>
                    <div>to {new Date(sub.currentPeriodEnd).toLocaleDateString()}</div>
                  </td>
                  <td className="px-4 py-3 text-xs text-slate-500">
                    {sub.tenantPaymentMethod && (
                      <div>{sub.tenantPaymentMethod}</div>
                    )}
                    {sub.tenantPaymentPhone && (
                      <div>{sub.tenantPaymentPhone}</div>
                    )}
                  </td>
                  <td className="px-4 py-3">
                    <div className="flex gap-2">
                      {sub.status === 'past_due' && (
                        <button
                          onClick={() => onRenew(sub.id)}
                          className="p-1.5 text-emerald-600 hover:bg-emerald-50 rounded-lg"
                          title="Retry payment"
                        >
                          <RefreshCw size={14} />
                        </button>
                      )}
                      {sub.status === 'active' && (
                        <button
                          onClick={() => onCancel(sub.id)}
                          className="p-1.5 text-red-600 hover:bg-red-50 rounded-lg"
                          title="Cancel subscription"
                        >
                          <XCircle size={14} />
                        </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function PlansTab({ plans, modules, onCreated }: { plans: SubscriptionPlan[]; modules: PlatformModuleCatalogItem[]; onCreated: () => void }) {
  const { token } = usePlatformAdminAuth();
  const [form, setForm] = useState({
    planKey: '',
    displayName: '',
    description: '',
    monthlyPrice: '',
    annualPrice: '',
    currency: 'GHS',
    maxVenues: '',
    maxStaff: '',
    sortOrder: '',
    moduleKeys: [] as string[],
  });
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function handleCreate(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setMessage(null);
    try {
      const body = {
        planKey: form.planKey.trim(),
        displayName: form.displayName.trim(),
        description: form.description.trim() || null,
        monthlyPrice: Number(form.monthlyPrice),
        annualPrice: form.annualPrice.trim() === '' ? null : Number(form.annualPrice),
        currency: form.currency.trim() || 'GHS',
        maxVenues: form.maxVenues.trim() === '' ? null : Number(form.maxVenues),
        maxStaff: form.maxStaff.trim() === '' ? null : Number(form.maxStaff),
        sortOrder: form.sortOrder.trim() === '' ? null : Number(form.sortOrder),
        moduleKeys: form.moduleKeys,
      };
      const res = await fetch(`${API_BASE}/platform-admin/subscriptions/plans`, {
        method: 'POST',
        headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      if (res.ok) {
        setMessage('Plan created successfully.');
        setForm({
          planKey: '',
          displayName: '',
          description: '',
          monthlyPrice: '',
          annualPrice: '',
          currency: 'GHS',
          maxVenues: '',
          maxStaff: '',
          sortOrder: '',
          moduleKeys: [],
        });
        onCreated();
      } else {
        const data = await res.json().catch(() => ({}));
        setMessage(`Error: ${data.error || 'Failed to create plan'}`);
      }
    } catch (err: any) {
      setMessage(`Error: ${err?.message || 'Failed to create plan'}`);
    }
    setSaving(false);
  }

  return (
    <div className="space-y-6">
      <div className="bg-white rounded-xl border border-slate-200 p-6 max-w-3xl">
        <h3 className="text-lg font-semibold text-slate-800">Create subscription plan</h3>
        <p className="mt-1 text-sm text-slate-500">Add a plan that tenants can subscribe to from the platform billing flow.</p>

        {message && (
          <div className={`mt-4 p-3 rounded-lg text-sm ${message.startsWith('Error') ? 'bg-red-50 text-red-700' : 'bg-emerald-50 text-emerald-700'}`}>
            {message}
          </div>
        )}

        <form onSubmit={handleCreate} className="mt-4 grid grid-cols-1 gap-4 md:grid-cols-2">
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Plan key</label>
            <input
              type="text"
              required
              value={form.planKey}
              onChange={e => setForm(f => ({ ...f, planKey: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="e.g. starter"
            />
            <p className="mt-1 text-xs text-slate-400">Unique identifier (stored in lowercase).</p>
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Display name</label>
            <input
              type="text"
              required
              value={form.displayName}
              onChange={e => setForm(f => ({ ...f, displayName: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="e.g. Starter"
            />
          </div>
          <div className="md:col-span-2">
            <label className="block text-sm font-medium text-slate-700 mb-1">Description</label>
            <textarea
              value={form.description}
              onChange={e => setForm(f => ({ ...f, description: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              rows={2}
              placeholder="Optional short description"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Monthly price</label>
            <input
              type="number"
              min="0"
              step="0.01"
              required
              value={form.monthlyPrice}
              onChange={e => setForm(f => ({ ...f, monthlyPrice: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="0.00"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Annual price</label>
            <input
              type="number"
              min="0"
              step="0.01"
              value={form.annualPrice}
              onChange={e => setForm(f => ({ ...f, annualPrice: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="Optional"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Currency</label>
            <input
              type="text"
              value={form.currency}
              onChange={e => setForm(f => ({ ...f, currency: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="GHS"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Sort order</label>
            <input
              type="number"
              step="1"
              value={form.sortOrder}
              onChange={e => setForm(f => ({ ...f, sortOrder: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="0"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Max venues</label>
            <input
              type="number"
              min="1"
              step="1"
              value={form.maxVenues}
              onChange={e => setForm(f => ({ ...f, maxVenues: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="Leave blank for unlimited"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Max staff</label>
            <input
              type="number"
              min="1"
              step="1"
              value={form.maxStaff}
              onChange={e => setForm(f => ({ ...f, maxStaff: e.target.value }))}
              className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
              placeholder="Leave blank for unlimited"
            />
          </div>
          <div className="md:col-span-2">
            <label className="block text-sm font-medium text-slate-700 mb-1">Included modules</label>
            <div className="max-h-48 overflow-auto border border-slate-200 rounded-lg p-2 grid grid-cols-1 md:grid-cols-2 gap-1">
              {modules.map(m => (
                <label key={m.moduleKey} className="flex items-center gap-2 text-xs text-slate-700">
                  <input type="checkbox" checked={form.moduleKeys.includes(m.moduleKey)} onChange={e => setForm(f => ({ ...f, moduleKeys: e.target.checked ? [...f.moduleKeys, m.moduleKey] : f.moduleKeys.filter(k => k !== m.moduleKey) }))} />
                  <span>{m.displayName}{m.isAddon ? ' (add-on)' : ''}</span>
                </label>
              ))}
              {!modules.length && <span className="text-xs text-slate-400">No modules loaded.</span>}
            </div>
          </div>
          <div className="md:col-span-2">
            <button
              type="submit"
              disabled={saving}
              className="px-4 py-2 bg-indigo-600 text-white text-sm font-medium rounded-lg hover:bg-indigo-700 disabled:opacity-50"
            >
              {saving ? 'Creating...' : 'Create plan'}
            </button>
          </div>
        </form>
      </div>

      {plans.length === 0 ? (
        <div className="bg-white rounded-xl border border-slate-200 p-8 text-center text-sm text-slate-400">
          No plans yet. Create your first subscription plan above.
        </div>
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
          {plans.map(plan => (
            <div key={plan.id} className="bg-white rounded-xl border border-slate-200 p-6">
              <h3 className="text-lg font-bold text-slate-800">{plan.displayName}</h3>
              {plan.description && (
                <p className="text-sm text-slate-500 mt-1">{plan.description}</p>
              )}
              <div className="mt-4 space-y-2">
                <div className="flex items-baseline gap-1">
                  <span className="text-3xl font-bold text-indigo-600">{plan.currency} {plan.monthlyPrice}</span>
                  <span className="text-sm text-slate-400">/month</span>
                </div>
                {plan.annualPrice != null && (
                  <div className="text-sm text-slate-500">
                    or {plan.currency} {plan.annualPrice}/year
                    {plan.monthlyPrice > 0 ? ` (save ${Math.round((1 - plan.annualPrice / (plan.monthlyPrice * 12)) * 100)}%)` : ''}
                  </div>
                )}
              </div>
              <div className="mt-4 pt-4 border-t border-slate-100 space-y-2">
                <div className="flex items-center gap-2 text-sm text-slate-600">
                  <CheckCircle size={14} className="text-emerald-500" />
                  {plan.maxVenues ? `${plan.maxVenues} venue${plan.maxVenues > 1 ? 's' : ''}` : 'Unlimited venues'}
                </div>
                <div className="flex items-center gap-2 text-sm text-slate-600">
                  <CheckCircle size={14} className="text-emerald-500" />
                  {plan.maxStaff ? `${plan.maxStaff} staff member${plan.maxStaff > 1 ? 's' : ''}` : 'Unlimited staff'}
                </div>
              </div>
              <div className="mt-4 text-xs text-slate-400">
                Plan key: <code className="bg-slate-100 px-1.5 py-0.5 rounded-sm">{plan.planKey}</code>
              </div>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

function InvoicesTab({ invoices }: { invoices: SubscriptionInvoice[] }) {
  const statusColors: Record<string, string> = {
    paid: 'bg-emerald-50 text-emerald-700',
    pending: 'bg-amber-50 text-amber-700',
    failed: 'bg-red-50 text-red-700',
    refunded: 'bg-slate-100 text-slate-600',
  };

  return (
    <div className="bg-white rounded-xl border border-slate-200 overflow-hidden">
      <div className="overflow-x-auto">
        <table className="w-full">
          <thead className="bg-slate-50 border-b border-slate-200">
            <tr>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Date</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Amount</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Status</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Method</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Reference</th>
              <th className="text-left px-4 py-3 text-xs font-semibold text-slate-500 uppercase">Notes</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {invoices.length === 0 ? (
              <tr>
                <td colSpan={6} className="px-4 py-8 text-center text-sm text-slate-400">
                  No invoices yet
                </td>
              </tr>
            ) : (
              invoices.map(inv => (
                <tr key={inv.id} className="hover:bg-slate-50/50">
                  <td className="px-4 py-3 text-sm text-slate-600">
                    {new Date(inv.createdAt).toLocaleDateString()}
                  </td>
                  <td className="px-4 py-3 text-sm font-semibold text-slate-700">
                    {inv.currency} {inv.amount.toFixed(2)}
                  </td>
                  <td className="px-4 py-3">
                    <span className={`inline-flex px-2 py-0.5 text-xs font-medium rounded-full ${statusColors[inv.status] || 'bg-slate-100 text-slate-600'}`}>
                      {inv.status}
                    </span>
                  </td>
                  <td className="px-4 py-3 text-sm text-slate-500">
                    {inv.paymentMethod || '-'}
                  </td>
                  <td className="px-4 py-3 text-xs text-slate-400 font-mono">
                    {inv.paymentReference || '-'}
                  </td>
                  <td className="px-4 py-3 text-xs text-slate-400">
                    {inv.failureReason || (inv.paidAt ? `Paid ${new Date(inv.paidAt).toLocaleDateString()}` : '-')}
                  </td>
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function ModulesTab({ modules, plans, subscriptions, tenantModuleSubs, onChanged }: {
  modules: PlatformModuleCatalogItem[]; plans: SubscriptionPlan[]; subscriptions: TenantSubscription[];
  tenantModuleSubs: TenantModuleSubscriptionItem[]; onChanged: () => void;
}) {
  const { token } = usePlatformAdminAuth();
  const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
  const [planId, setPlanId] = useState('');
  const [planModuleKeys, setPlanModuleKeys] = useState<string[]>([]);
  const [tenantId, setTenantId] = useState('');
  const [addonModuleId, setAddonModuleId] = useState('');
  const [addonCycle, setAddonCycle] = useState<'monthly' | 'annual'>('monthly');
  const [entitlements, setEntitlements] = useState<TenantEntitlementsResult | null>(null);
  const [usage, setUsage] = useState<TenantUsageSummaryItem[]>([]);
  const [msg, setMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => { if (plans[0] && !planId) setPlanId(plans[0].id); }, [plans, planId]);
  useEffect(() => { const p = plans.find(x => x.id === planId); setPlanModuleKeys(p?.moduleKeys ?? []); }, [planId, plans]);
  useEffect(() => { if (subscriptions[0] && !tenantId) setTenantId(subscriptions[0].tenantId); }, [subscriptions, tenantId]);

  const loadTenantDetails = async (tid: string) => {
    if (!tid) return;
    const [eRes, uRes] = await Promise.all([
      fetch(`${API_BASE}/platform-admin/subscriptions/${tid}/entitlements`, { headers }),
      fetch(`${API_BASE}/platform-admin/subscriptions/${tid}/usage`, { headers }),
    ]);
    if (eRes.ok) setEntitlements(await eRes.json());
    if (uRes.ok) setUsage(await uRes.json());
  };
  useEffect(() => { void loadTenantDetails(tenantId); }, [tenantId]);

  const savePlanModules = async () => {
    if (!planId) return; setBusy(true); setMsg(null);
    const res = await fetch(`${API_BASE}/platform-admin/subscriptions/plans/${planId}/modules`, { method: 'PUT', headers, body: JSON.stringify({ moduleKeys: planModuleKeys }) });
    setMsg(res.ok ? 'Plan entitlements updated.' : `Error: ${(await res.json().catch(() => ({}))).error || res.status}`);
    setBusy(false); onChanged();
  };
  const assignAddon = async () => {
    if (!tenantId || !addonModuleId) return; setBusy(true); setMsg(null);
    const res = await fetch(`${API_BASE}/platform-admin/subscriptions/tenant-modules`, { method: 'POST', headers, body: JSON.stringify({ tenantId, moduleId: addonModuleId, billingCycle: addonCycle }) });
    setMsg(res.ok ? 'Tenant module add-on assigned.' : `Error: ${(await res.json().catch(() => ({}))).error || res.status}`);
    setBusy(false); onChanged(); await loadTenantDetails(tenantId);
  };

  return (
    <div className="space-y-6">
      {msg && <div role={msg.startsWith('Error') ? 'alert' : 'status'} className={`p-3 rounded-lg text-sm ${msg.startsWith('Error') ? 'bg-red-50 text-red-700' : 'bg-emerald-50 text-emerald-700'}`}>{msg}</div>}
      <div className="bg-white rounded-xl border border-slate-200 p-6">
        <h3 className="text-lg font-semibold text-slate-800">Module catalog</h3>
        <p className="text-sm text-slate-500 mb-4">DB-backed modules/add-ons seeded from the billing matrix. Usage is tracked/reported; base/add-on charges only.</p>
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="bg-slate-50 border-b border-slate-200"><tr><th className="text-left px-3 py-2">Module</th><th className="text-left px-3 py-2">Category</th><th className="text-left px-3 py-2">Type</th><th className="text-left px-3 py-2">Default monthly</th><th className="text-left px-3 py-2">Usage unit</th></tr></thead>
            <tbody className="divide-y divide-slate-100">
              {modules.map(m => <tr key={m.id}><td className="px-3 py-2"><div className="font-medium text-slate-800">{m.displayName}</div><div className="text-xs text-slate-400">{m.moduleKey}</div></td><td className="px-3 py-2 text-slate-600">{m.category}</td><td className="px-3 py-2">{m.isAddon ? 'Add-on' : 'Core'}</td><td className="px-3 py-2">{m.defaultMonthlyPrice != null ? `${m.currency} ${m.defaultMonthlyPrice}` : '—'}</td><td className="px-3 py-2">{m.usageUnit || '—'}</td></tr>)}
            </tbody>
          </table>
        </div>
      </div>

      <div className="bg-white rounded-xl border border-slate-200 p-6 space-y-4">
        <h3 className="text-lg font-semibold text-slate-800">Plan entitlements</h3>
        <div className="flex gap-3 items-center">
          <select className="px-3 py-2 border border-slate-200 rounded-lg text-sm" value={planId} onChange={e => setPlanId(e.target.value)}>
            {plans.map(p => <option key={p.id} value={p.id}>{p.displayName} ({p.planKey})</option>)}
          </select>
          <button disabled={busy || !planId} onClick={savePlanModules} className="px-3 py-2 bg-indigo-600 text-white text-sm rounded-lg disabled:opacity-50">Save plan modules</button>
        </div>
        <div className="max-h-56 overflow-auto border border-slate-200 rounded-lg p-2 grid grid-cols-1 md:grid-cols-2 gap-1">
          {modules.map(m => (
            <label key={m.moduleKey} className="flex items-center gap-2 text-xs text-slate-700">
              <input type="checkbox" checked={planModuleKeys.includes(m.moduleKey)} onChange={e => setPlanModuleKeys(prev => e.target.checked ? [...prev, m.moduleKey] : prev.filter(k => k !== m.moduleKey))} />
              <span>{m.displayName}</span>
            </label>
          ))}
        </div>
      </div>

      <div className="bg-white rounded-xl border border-slate-200 p-6 space-y-4">
        <h3 className="text-lg font-semibold text-slate-800">Tenant add-ons & entitlements</h3>
        <div className="grid grid-cols-1 md:grid-cols-4 gap-3">
          <select className="px-3 py-2 border border-slate-200 rounded-lg text-sm" value={tenantId} onChange={e => setTenantId(e.target.value)}>
            <option value="">Select tenant</option>
            {subscriptions.map(s => <option key={s.tenantId} value={s.tenantId}>{s.tenantName}</option>)}
          </select>
          <select className="px-3 py-2 border border-slate-200 rounded-lg text-sm" value={addonModuleId} onChange={e => setAddonModuleId(e.target.value)}>
            <option value="">Select add-on module</option>
            {modules.filter(m => m.isAddon).map(m => <option key={m.id} value={m.id}>{m.displayName}</option>)}
          </select>
          <select className="px-3 py-2 border border-slate-200 rounded-lg text-sm" value={addonCycle} onChange={e => setAddonCycle(e.target.value as any)}>
            <option value="monthly">Monthly</option><option value="annual">Annual</option>
          </select>
          <button disabled={busy || !tenantId || !addonModuleId} onClick={assignAddon} className="px-3 py-2 bg-indigo-600 text-white text-sm rounded-lg disabled:opacity-50">Assign add-on</button>
        </div>
        {entitlements && (
          <div className="text-sm text-slate-600">Plan: <b>{entitlements.planKey || '—'}</b> · Status: <b>{entitlements.subscriptionStatus || '—'}</b> {entitlements.legacyAllowAll && <span className="ml-2 text-amber-700">(legacy allow-all)</span>}</div>
        )}
        <div className="flex flex-wrap gap-2">
          {(entitlements?.entitlements ?? []).map(e => <span key={`${e.moduleKey}-${e.source}`} className="px-2 py-1 text-xs rounded-full bg-slate-100 text-slate-700">{e.displayName} · {e.source}</span>)}
        </div>
        <div>
          <h4 className="text-sm font-medium text-slate-700 mb-2">Tenant module subscriptions</h4>
          <div className="overflow-x-auto">
            <table className="w-full text-sm"><thead className="bg-slate-50"><tr><th className="text-left px-3 py-2">Tenant</th><th className="text-left px-3 py-2">Module</th><th className="text-left px-3 py-2">Status</th><th className="text-left px-3 py-2">Cycle</th></tr></thead>
              <tbody className="divide-y divide-slate-100">{tenantModuleSubs.filter(x => !tenantId || x.tenantId === tenantId).map(x => <tr key={x.id}><td className="px-3 py-2">{subscriptions.find(s => s.tenantId === x.tenantId)?.tenantName || x.tenantId}</td><td className="px-3 py-2">{x.moduleName}</td><td className="px-3 py-2">{x.status}</td><td className="px-3 py-2">{x.billingCycle}</td></tr>)}</tbody>
            </table>
          </div>
        </div>
        <div>
          <h4 className="text-sm font-medium text-slate-700 mb-2">Usage (tracked/reported, not auto-charged)</h4>
          <div className="overflow-x-auto">
            <table className="w-full text-sm"><thead className="bg-slate-50"><tr><th className="text-left px-3 py-2">Meter</th><th className="text-left px-3 py-2">Qty</th><th className="text-left px-3 py-2">Unit</th><th className="text-left px-3 py-2">Aggregation</th></tr></thead>
              <tbody className="divide-y divide-slate-100">{usage.map(u => <tr key={u.meterKey}><td className="px-3 py-2">{u.displayName}</td><td className="px-3 py-2">{u.quantity}</td><td className="px-3 py-2">{u.unit}</td><td className="px-3 py-2">{u.aggregation}</td></tr>)}{!usage.length && <tr><td className="px-3 py-2 text-slate-400" colSpan={4}>No usage recorded.</td></tr>}</tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  );
}

function BillingConfigTab({
  config,
  onSaved,
}: {
  config: PlatformBillingConfig | null;
  onSaved: () => void;
}) {
  const { token } = usePlatformAdminAuth();
  const [form, setForm] = useState({
    apiUsername: config?.apiUsername || '',
    apiPassword: '',
    merchantCode: config?.merchantCode || '',
    webhookUrl: config?.webhookUrl || '',
    strictModuleEntitlementEnforcement: config?.strictModuleEntitlementEnforcement ?? false,
    entitlementUiMode: (config?.entitlementUiMode || 'hide') as 'hide' | 'lock',
    usageBillingMode: (config?.usageBillingMode || 'tracked_only') as 'tracked_only' | 'bill_overage',
    publicStorefrontBypass: config?.publicStorefrontBypass ?? true,
  });
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    if (config) {
      setForm(f => ({
        ...f,
        apiUsername: config.apiUsername,
        merchantCode: config.merchantCode,
        webhookUrl: config.webhookUrl || '',
        strictModuleEntitlementEnforcement: config.strictModuleEntitlementEnforcement ?? false,
        entitlementUiMode: config.entitlementUiMode || 'hide',
        usageBillingMode: config.usageBillingMode || 'tracked_only',
        publicStorefrontBypass: config.publicStorefrontBypass ?? true,
      }));
    }
  }, [config]);

  async function handleSave(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setMessage(null);

    const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
    const res = await fetch(`${API_BASE}/platform-admin/subscriptions/billing-config`, {
      method: 'PUT',
      headers,
      body: JSON.stringify(form),
    });

    if (res.ok) {
      setMessage('Billing configuration saved successfully');
      onSaved();
    } else {
      const data = await res.json();
      setMessage(`Error: ${data.error}`);
    }
    setSaving(false);
  }

  return (
    <div className="bg-white rounded-xl border border-slate-200 p-6 max-w-3xl space-y-8">
      <div className="flex items-center gap-3">
        <div className="w-10 h-10 bg-indigo-50 rounded-lg flex items-center justify-center">
          <Settings size={20} className="text-indigo-600" />
        </div>
        <div>
          <h3 className="text-lg font-semibold text-slate-800">Platform Billing Configuration</h3>
          <p className="text-sm text-slate-500">Eganow credentials and entitlement/billing policy defaults</p>
        </div>
      </div>

      {message && (
        <div className={`p-3 rounded-lg text-sm ${message.startsWith('Error') ? 'bg-red-50 text-red-700' : 'bg-emerald-50 text-emerald-700'}`}>
          {message}
        </div>
      )}

      <form onSubmit={handleSave} className="space-y-6">
        <div className="space-y-4">
          <h4 className="text-sm font-semibold text-slate-800">Eganow Credentials</h4>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">API Username</label>
            <input type="text" value={form.apiUsername} onChange={e => setForm(f => ({ ...f, apiUsername: e.target.value }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500" placeholder="Eganow API username" required />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">API Password</label>
            <input type="password" value={form.apiPassword} onChange={e => setForm(f => ({ ...f, apiPassword: e.target.value }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500" placeholder={config ? 'Leave blank to keep current' : 'Eganow API password'} required={!config} />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Merchant Code (x-Auth)</label>
            <input type="text" value={form.merchantCode} onChange={e => setForm(f => ({ ...f, merchantCode: e.target.value }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500" placeholder="Eganow merchant code" required />
          </div>
          <div>
            <label className="block text-sm font-medium text-slate-700 mb-1">Webhook URL</label>
            <input type="url" value={form.webhookUrl} onChange={e => setForm(f => ({ ...f, webhookUrl: e.target.value }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500" placeholder="https://your-domain.com/api/v1/platform-admin/subscriptions/webhook" />
            <p className="text-xs text-slate-400 mt-1">Eganow will send payment callbacks to this URL</p>
          </div>
        </div>

        <div className="border-t border-slate-200 pt-6 space-y-4">
          <h4 className="text-sm font-semibold text-slate-800">Entitlement & Billing Policy</h4>
          <label className="flex items-start gap-3 p-3 border border-slate-200 rounded-lg">
            <input type="checkbox" checked={form.strictModuleEntitlementEnforcement} onChange={e => setForm(f => ({ ...f, strictModuleEntitlementEnforcement: e.target.checked }))} className="mt-1" />
            <div>
              <div className="text-sm font-medium text-slate-800">Strict module entitlement enforcement</div>
              <div className="text-xs text-slate-500">When enabled, tenants with no explicit plan module mappings are not legacy-allowed-all. Use after plan mappings are fully configured.</div>
            </div>
          </label>
          <label className="flex items-start gap-3 p-3 border border-slate-200 rounded-lg">
            <input type="checkbox" checked={form.publicStorefrontBypass} onChange={e => setForm(f => ({ ...f, publicStorefrontBypass: e.target.checked }))} className="mt-1" />
            <div>
              <div className="text-sm font-medium text-slate-800">Public storefront bypass</div>
              <div className="text-xs text-slate-500">Keep anonymous/public storefront access paths bypassed by module entitlement checks. Disable only if you intentionally want public storefront routes gated by entitlements.</div>
            </div>
          </label>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-1">Entitlement UI mode</label>
              <select value={form.entitlementUiMode} onChange={e => setForm(f => ({ ...f, entitlementUiMode: e.target.value as 'hide' | 'lock' }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm">
                <option value="hide">Hide locked modules</option>
                <option value="lock">Show locked modules with lock/CTA</option>
              </select>
              <p className="text-xs text-slate-400 mt-1">Controls tenant navigation behavior. API enforcement always applies.</p>
            </div>
            <div>
              <label className="block text-sm font-medium text-slate-700 mb-1">Usage billing mode</label>
              <select value={form.usageBillingMode} onChange={e => setForm(f => ({ ...f, usageBillingMode: e.target.value as 'tracked_only' | 'bill_overage' }))} className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm">
                <option value="tracked_only">Tracked only (not auto-charged)</option>
                <option value="bill_overage">Bill overage (reserved, currently tracked only)</option>
              </select>
              <p className="text-xs text-slate-400 mt-1">Overage charging is reserved; current runtime keeps usage non-billable.</p>
            </div>
          </div>
        </div>

        <button type="submit" disabled={saving} className="px-4 py-2 bg-indigo-600 text-white text-sm font-medium rounded-lg hover:bg-indigo-700 disabled:opacity-50">
          {saving ? 'Saving...' : 'Save Configuration'}
        </button>
      </form>

      <div className="p-4 bg-amber-50 border border-amber-200 rounded-lg">
        <div className="flex items-start gap-2">
          <AlertCircle size={16} className="text-amber-600 mt-0.5" />
          <div className="text-xs text-amber-700">
            <strong>Security Note:</strong> Credentials are used to charge tenant subscriptions. Entitlement policy changes affect tenant access behavior; strict enforcement can block legacy tenants without explicit plan mappings.
          </div>
        </div>
      </div>
    </div>
  );
}
