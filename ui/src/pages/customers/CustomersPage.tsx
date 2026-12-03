import { useRef, useState } from 'react';
import { UserPlus, Search, Mail, Phone, Tag, Star, DollarSign, X } from 'lucide-react';
import { customersApi, type CustomerDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, useDialogAccessibility } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const tagColors = ['bg-blue-100 text-blue-800', 'bg-green-100 text-green-800', 'bg-purple-100 text-purple-800', 'bg-amber-100 text-amber-800', 'bg-pink-100 text-pink-800'];

export function CustomersPage() {
  const [search, setSearch] = useState('');
  const [activeSearch, setActiveSearch] = useState('');
  const [page, setPage] = useState(1);
  const { data: customers, loading, error, refresh } = useApi(
    () => customersApi.list({ ...(activeSearch ? { search: activeSearch } : {}), page, pageSize: 25 }),
    [activeSearch, page]
  );

  const [showModal, setShowModal] = useState(false);
  const [selectedCustomer, setSelectedCustomer] = useState<CustomerDto | null>(null);
  const customerDialogRef = useRef<HTMLDivElement>(null);
  useDialogAccessibility(customerDialogRef, () => setSelectedCustomer(null), !!selectedCustomer);
  const [form, setForm] = useState({
    firstName: '', lastName: '', email: '', phone: '', tags: '', notes: '',
    emailMarketingOptIn: false, smsMarketingOptIn: false,
  });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [consentSaving, setConsentSaving] = useState(false);
  const [consentError, setConsentError] = useState<string | null>(null);

  const handleCreate = async () => {
    if (!form.firstName.trim() || !form.lastName.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await customersApi.create({
        firstName: form.firstName,
        lastName: form.lastName,
        email: form.email || undefined,
        phone: form.phone || undefined,
        tags: form.tags || undefined,
        notes: form.notes || undefined,
        emailMarketingOptIn: form.emailMarketingOptIn,
        smsMarketingOptIn: form.smsMarketingOptIn,
      });
      setShowModal(false);
      setForm({
        firstName: '', lastName: '', email: '', phone: '', tags: '', notes: '',
        emailMarketingOptIn: false, smsMarketingOptIn: false,
      });
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create customer');
    } finally {
      setCreating(false);
    }
  };

  const handleSearch = (e: React.FormEvent) => {
    e.preventDefault();
    setActiveSearch(search);
    setPage(1);
  };

  const updateMarketingConsent = async (
    channel: 'email' | 'sms',
    optedIn: boolean,
  ) => {
    if (!selectedCustomer) return;
    setConsentSaving(true);
    setConsentError(null);
    try {
      await customersApi.update(selectedCustomer.id, channel === 'email'
        ? { emailMarketingOptIn: optedIn }
        : { smsMarketingOptIn: optedIn });
      setSelectedCustomer({
        ...selectedCustomer,
        ...(channel === 'email'
          ? {
            emailMarketingOptIn: optedIn,
            emailMarketingConsentAt: new Date().toISOString(),
            emailMarketingConsentSource: 'CRM',
          }
          : {
            smsMarketingOptIn: optedIn,
            smsMarketingConsentAt: new Date().toISOString(),
            smsMarketingConsentSource: 'CRM',
          }),
      });
      refresh();
    } catch (err) {
      setConsentError(err instanceof Error ? err.message : 'Failed to update consent');
    } finally {
      setConsentSaving(false);
    }
  };

  if (loading) return <LoadingSpinner message="Loading customers..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allCustomers = customers?.items ?? [];

  return (
    <div className="space-y-6">
      {/* Stats */}
      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="card p-4">
          <p className="text-sm text-gray-500">Matching Customers</p>
          <p className="text-2xl font-bold text-gray-900">{customers?.totalCount ?? allCustomers.length}</p>
        </div>
        <div className="card p-4">
          <p className="text-sm text-gray-500">Lifetime Value on Page</p>
          <p className="text-2xl font-bold text-green-600">${allCustomers.reduce((s, c) => s + c.lifetimeValue, 0).toFixed(2)}</p>
        </div>
        <div className="card p-4">
          <p className="text-sm text-gray-500">Visits on Page</p>
          <p className="text-2xl font-bold text-brand-600">{allCustomers.reduce((s, c) => s + c.visitCount, 0)}</p>
        </div>
      </div>

      {/* Search & Add */}
      <div className="flex flex-col sm:flex-row gap-3 justify-between">
        <form onSubmit={handleSearch} className="flex-1 flex gap-2">
          <div className="relative flex-1 max-w-md">
            <Search size={16} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input
              type="text"
              placeholder="Search by name, email, or phone..."
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              className="input pl-9 w-full"
            />
          </div>
          <button type="submit" className="btn-secondary">Search</button>
        </form>
        <button onClick={() => setShowModal(true)} className="btn-primary flex items-center gap-2">
          <UserPlus size={16} /> Add Customer
        </button>
      </div>

      {/* Customer list */}
      {allCustomers.length === 0 ? (
        <EmptyState title="No customers found" description="Add your first customer to start building profiles." />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
          {allCustomers.map(c => (
            <div key={c.id} className="card p-4 hover:shadow-md transition-shadow cursor-pointer" onClick={() => setSelectedCustomer(c)}>
              <div className="flex items-start justify-between">
                <div className="flex items-center gap-3">
                  <div className="w-10 h-10 bg-brand-100 rounded-full flex items-center justify-center">
                    <span className="text-sm font-semibold text-brand-700">{c.firstName[0]}{c.lastName[0]}</span>
                  </div>
                  <div>
                    <p className="font-semibold text-gray-900">{c.firstName} {c.lastName}</p>
                    {c.email && <p className="text-xs text-gray-500 flex items-center gap-1"><Mail size={12} /> {c.email}</p>}
                    {c.phone && <p className="text-xs text-gray-500 flex items-center gap-1"><Phone size={12} /> {c.phone}</p>}
                  </div>
                </div>
              </div>
              <div className="mt-3 flex items-center gap-4 text-xs text-gray-500">
                <span className="flex items-center gap-1"><DollarSign size={12} /> ${c.lifetimeValue.toFixed(0)}</span>
                <span className="flex items-center gap-1"><Star size={12} /> {c.visitCount} visits</span>
              </div>
              {c.tags && (
                <div className="mt-2 flex flex-wrap gap-1">
                  {c.tags.split(',').map((tag, i) => (
                    <span key={tag} className={`text-xs px-2 py-0.5 rounded-full ${tagColors[i % tagColors.length]}`}>
                      {tag.trim()}
                    </span>
                  ))}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
      {customers && customers.totalPages > 1 && (
        <div className="flex items-center justify-between">
          <p className="text-sm text-gray-500">
            Page {customers.page} of {customers.totalPages}
          </p>
          <div className="flex gap-2">
            <button
              type="button"
              className="btn-secondary"
              disabled={page <= 1}
              onClick={() => setPage(current => current - 1)}
            >
              Previous
            </button>
            <button
              type="button"
              className="btn-secondary"
              disabled={page >= customers.totalPages}
              onClick={() => setPage(current => current + 1)}
            >
              Next
            </button>
          </div>
        </div>
      )}

      {/* Customer Detail Modal */}
      {selectedCustomer && (
        <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/50 sm:items-center sm:p-4" onClick={() => setSelectedCustomer(null)}>
          <div ref={customerDialogRef} role="dialog" aria-modal="true" aria-labelledby="customer-details-title" tabIndex={-1} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl bg-white p-5 shadow-xl sm:max-w-lg sm:rounded-2xl sm:p-6" onClick={(e) => e.stopPropagation()}>
            <div className="flex justify-between items-start mb-4">
              <h3 id="customer-details-title" className="text-lg font-semibold">{selectedCustomer.firstName} {selectedCustomer.lastName}</h3>
              <button onClick={() => setSelectedCustomer(null)} className="text-gray-400 hover:text-gray-600"><X size={20} /></button>
            </div>
            <div className="space-y-3 text-sm">
              {selectedCustomer.email && <p className="flex items-center gap-2"><Mail size={14} className="text-gray-400" /> {selectedCustomer.email}</p>}
              {selectedCustomer.phone && <p className="flex items-center gap-2"><Phone size={14} className="text-gray-400" /> {selectedCustomer.phone}</p>}
              <p className="flex items-center gap-2"><DollarSign size={14} className="text-gray-400" /> Lifetime Value: <span className="font-semibold">${selectedCustomer.lifetimeValue.toFixed(2)}</span></p>
              <p className="flex items-center gap-2"><Star size={14} className="text-gray-400" /> Visits: <span className="font-semibold">{selectedCustomer.visitCount}</span></p>
              {selectedCustomer.tags && <p className="flex items-center gap-2"><Tag size={14} className="text-gray-400" /> {selectedCustomer.tags}</p>}
              {selectedCustomer.notes && <p className="text-gray-600 bg-gray-50 p-2 rounded-sm">{selectedCustomer.notes}</p>}
              <div className="border-t pt-3 space-y-2">
                <p className="font-medium text-gray-800">Optional marketing consent</p>
                <p className="text-xs text-gray-500">Separate from transactional order and meal updates.</p>
                {consentError && <p role="alert" className="text-sm text-red-600">{consentError}</p>}
                <label className="flex items-center gap-2">
                  <input
                    type="checkbox"
                    checked={selectedCustomer.emailMarketingOptIn}
                    disabled={consentSaving || !selectedCustomer.email}
                    onChange={(e) => void updateMarketingConsent('email', e.target.checked)}
                  />
                  Email marketing opt-in
                  {selectedCustomer.emailMarketingConsentAt && <span className="text-xs text-gray-500"> · {selectedCustomer.emailMarketingConsentSource ?? 'recorded'} {new Date(selectedCustomer.emailMarketingConsentAt).toLocaleDateString()}</span>}
                </label>
                <label className="flex items-center gap-2">
                  <input
                    type="checkbox"
                    checked={selectedCustomer.smsMarketingOptIn}
                    disabled={consentSaving || !selectedCustomer.phone}
                    onChange={(e) => void updateMarketingConsent('sms', e.target.checked)}
                  />
                  SMS marketing opt-in
                  {selectedCustomer.smsMarketingConsentAt && <span className="text-xs text-gray-500"> · {selectedCustomer.smsMarketingConsentSource ?? 'recorded'} {new Date(selectedCustomer.smsMarketingConsentAt).toLocaleDateString()}</span>}
                </label>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Add Customer Modal */}
      {showModal && (
        <Modal title="Add Customer" onClose={() => setShowModal(false)}>
          {formError && <div role="alert" className="mb-3 text-sm text-red-600 bg-red-50 p-2 rounded-sm">{formError}</div>}
          <div className="space-y-3">
            <div className="grid grid-cols-2 gap-3">
              <input placeholder="First name *" value={form.firstName} onChange={(e) => setForm({ ...form, firstName: e.target.value })} className="input" />
              <input placeholder="Last name *" value={form.lastName} onChange={(e) => setForm({ ...form, lastName: e.target.value })} className="input" />
            </div>
            <input placeholder="Email" type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value, emailMarketingOptIn: false })} className="input" />
            <input placeholder="Phone" value={form.phone} onChange={(e) => setForm({ ...form, phone: e.target.value, smsMarketingOptIn: false })} className="input" />
            <div className="rounded border border-gray-200 p-3 space-y-2 text-sm">
              <p className="font-medium text-gray-800">Optional marketing consent</p>
              <p className="text-xs text-gray-500">Do not select unless the customer explicitly agrees. This is separate from transactional updates.</p>
              <label className="flex items-center gap-2">
                <input type="checkbox" checked={form.emailMarketingOptIn} disabled={!form.email} onChange={(e) => setForm({ ...form, emailMarketingOptIn: e.target.checked })} />
                Email marketing opt-in
              </label>
              <label className="flex items-center gap-2">
                <input type="checkbox" checked={form.smsMarketingOptIn} disabled={!form.phone} onChange={(e) => setForm({ ...form, smsMarketingOptIn: e.target.checked })} />
                SMS marketing opt-in
              </label>
            </div>
            <input placeholder="Tags (comma-separated, e.g. VIP,Regular)" value={form.tags} onChange={(e) => setForm({ ...form, tags: e.target.value })} className="input" />
            <textarea placeholder="Notes" value={form.notes} onChange={(e) => setForm({ ...form, notes: e.target.value })} className="input" rows={2} />
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Customer'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
