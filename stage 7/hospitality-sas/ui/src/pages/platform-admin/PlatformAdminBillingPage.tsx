import { useState, useEffect } from 'react';
import { Receipt, Settings, CreditCard, FileText, RefreshCw, XCircle, CheckCircle, AlertCircle } from 'lucide-react';
import { usePlatformAdminAuth } from '../../hooks/usePlatformAdminAuth';
import type { SubscriptionPlan, TenantSubscription, SubscriptionInvoice, PlatformBillingConfig } from '../../lib/platformAdminTypes';

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5001';

export function PlatformAdminBillingPage() {
  const { token } = usePlatformAdminAuth();
  const [activeTab, setActiveTab] = useState<'subscriptions' | 'plans' | 'invoices' | 'config'>('subscriptions');
  const [plans, setPlans] = useState<SubscriptionPlan[]>([]);
  const [subscriptions, setSubscriptions] = useState<TenantSubscription[]>([]);
  const [invoices, setInvoices] = useState<SubscriptionInvoice[]>([]);
  const [billingConfig, setBillingConfig] = useState<PlatformBillingConfig | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

  useEffect(() => {
    loadAll();
  }, [activeTab]);

  async function loadAll() {
    setLoading(true);
    setError(null);
    try {
      const [plansRes, subsRes, invoicesRes, configRes] = await Promise.all([
        fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/plans`, { headers }),
        fetch(`${API_BASE}/api/v1/platform-admin/subscriptions`, { headers }),
        fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/invoices`, { headers }),
        fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/billing-config`, { headers }),
      ]);
      if (plansRes.ok) setPlans(await plansRes.json());
      if (subsRes.ok) setSubscriptions(await subsRes.json());
      if (invoicesRes.ok) setInvoices(await invoicesRes.json());
      if (configRes.ok) setBillingConfig(await configRes.json());
      else setBillingConfig(null);
    } catch (e: any) {
      setError(e.message);
    }
    setLoading(false);
  }

  async function cancelSubscription(subscriptionId: string) {
    if (!confirm('Cancel this subscription? The tenant will lose access at the end of their billing period.')) return;
    const res = await fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/${subscriptionId}/cancel`, {
      method: 'POST', headers
    });
    if (res.ok) {
      loadAll();
    } else {
      const data = await res.json();
      alert(data.error || 'Failed to cancel subscription');
    }
  }

  async function renewSubscription(subscriptionId: string) {
    const res = await fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/${subscriptionId}/renew`, {
      method: 'POST', headers
    });
    if (res.ok) {
      loadAll();
    } else {
      const data = await res.json();
      alert(data.error || 'Failed to renew subscription');
    }
  }

  const tabs = [
    { key: 'subscriptions', label: 'Subscriptions', icon: <CreditCard size={16} /> },
    { key: 'plans', label: 'Plans', icon: <Receipt size={16} /> },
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
        <div className="p-4 bg-red-50 border border-red-200 rounded-xl text-sm text-red-700">{error}</div>
      )}

      {/* Tabs */}
      <div className="flex gap-1 p-1 bg-slate-100 rounded-xl w-fit">
        {tabs.map(tab => (
          <button
            key={tab.key}
            onClick={() => setActiveTab(tab.key as any)}
            className={`flex items-center gap-2 px-4 py-2 rounded-lg text-sm font-medium transition-all ${
              activeTab === tab.key
                ? 'bg-white text-indigo-700 shadow-sm'
                : 'text-slate-500 hover:text-slate-700'
            }`}
          >
            {tab.icon}
            {tab.label}
          </button>
        ))}
      </div>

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
          {activeTab === 'plans' && <PlansTab plans={plans} />}
          {activeTab === 'invoices' && <InvoicesTab invoices={invoices} />}
          {activeTab === 'config' && (
            <BillingConfigTab config={billingConfig} onSaved={loadAll} />
          )}
        </>
      )}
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

function PlansTab({ plans }: { plans: SubscriptionPlan[] }) {
  return (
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
            {plan.annualPrice && (
              <div className="text-sm text-slate-500">
                or {plan.currency} {plan.annualPrice}/year (save {Math.round((1 - plan.annualPrice / (plan.monthlyPrice * 12)) * 100)}%)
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
            Plan key: <code className="bg-slate-100 px-1.5 py-0.5 rounded">{plan.planKey}</code>
          </div>
        </div>
      ))}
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
  });
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    if (config) {
      setForm(f => ({ ...f, apiUsername: config.apiUsername, merchantCode: config.merchantCode, webhookUrl: config.webhookUrl || '' }));
    }
  }, [config]);

  async function handleSave(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setMessage(null);

    const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
    const res = await fetch(`${API_BASE}/api/v1/platform-admin/subscriptions/billing-config`, {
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
    <div className="bg-white rounded-xl border border-slate-200 p-6 max-w-2xl">
      <div className="flex items-center gap-3 mb-6">
        <div className="w-10 h-10 bg-indigo-50 rounded-lg flex items-center justify-center">
          <Settings size={20} className="text-indigo-600" />
        </div>
        <div>
          <h3 className="text-lg font-semibold text-slate-800">Platform Eganow Configuration</h3>
          <p className="text-sm text-slate-500">Credentials for collecting subscription payments from tenants</p>
        </div>
      </div>

      {message && (
        <div className={`mb-4 p-3 rounded-lg text-sm ${message.startsWith('Error') ? 'bg-red-50 text-red-700' : 'bg-emerald-50 text-emerald-700'}`}>
          {message}
        </div>
      )}

      <form onSubmit={handleSave} className="space-y-4">
        <div>
          <label className="block text-sm font-medium text-slate-700 mb-1">API Username</label>
          <input
            type="text"
            value={form.apiUsername}
            onChange={e => setForm(f => ({ ...f, apiUsername: e.target.value }))}
            className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
            placeholder="Eganow API username"
            required
          />
        </div>
        <div>
          <label className="block text-sm font-medium text-slate-700 mb-1">API Password</label>
          <input
            type="password"
            value={form.apiPassword}
            onChange={e => setForm(f => ({ ...f, apiPassword: e.target.value }))}
            className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
            placeholder={config ? 'Leave blank to keep current' : 'Eganow API password'}
            required={!config}
          />
        </div>
        <div>
          <label className="block text-sm font-medium text-slate-700 mb-1">Merchant Code (x-Auth)</label>
          <input
            type="text"
            value={form.merchantCode}
            onChange={e => setForm(f => ({ ...f, merchantCode: e.target.value }))}
            className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
            placeholder="Eganow merchant code"
            required
          />
        </div>
        <div>
          <label className="block text-sm font-medium text-slate-700 mb-1">Webhook URL</label>
          <input
            type="url"
            value={form.webhookUrl}
            onChange={e => setForm(f => ({ ...f, webhookUrl: e.target.value }))}
            className="w-full px-3 py-2 border border-slate-200 rounded-lg text-sm focus:ring-2 focus:ring-indigo-500 focus:border-indigo-500"
            placeholder="https://your-domain.com/api/v1/platform-admin/subscriptions/webhook"
          />
          <p className="text-xs text-slate-400 mt-1">
            Eganow will send payment callbacks to this URL
          </p>
        </div>
        <button
          type="submit"
          disabled={saving}
          className="px-4 py-2 bg-indigo-600 text-white text-sm font-medium rounded-lg hover:bg-indigo-700 disabled:opacity-50"
        >
          {saving ? 'Saving...' : 'Save Configuration'}
        </button>
      </form>

      <div className="mt-6 p-4 bg-amber-50 border border-amber-200 rounded-lg">
        <div className="flex items-start gap-2">
          <AlertCircle size={16} className="text-amber-600 mt-0.5" />
          <div className="text-xs text-amber-700">
            <strong>Security Note:</strong> These credentials are used to charge tenant subscriptions.
            Store them securely and restrict access to authorized platform administrators only.
          </div>
        </div>
      </div>
    </div>
  );
}
