import { useState } from 'react';
import { Truck, Plus, CheckCircle, XCircle, FileText, Send } from 'lucide-react';
import { suppliersApi, inventoryApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

const poStatusBadge: Record<string, string> = {
  Draft: 'bg-gray-100 text-gray-700', Submitted: 'bg-blue-100 text-blue-800',
  Received: 'bg-green-100 text-green-800', Cancelled: 'bg-red-100 text-red-700',
};

export function SuppliersPage() {
  const [venueId, setVenueId] = useState('');
  const [tab, setTab] = useState<'suppliers' | 'orders'>('suppliers');

  // Suppliers
  const { data: suppliers, loading: suppliersLoading, refresh: refreshSuppliers } = useApi(
    () => suppliersApi.listSuppliers(true, { page: 1, pageSize: 100 }),
    []
  );

  // Purchase Orders
  const { data: orders, loading: ordersLoading, refresh: refreshOrders } = useApi(
    () => suppliersApi.listPurchaseOrders({ ...(venueId ? { venueId } : {}), page: 1, pageSize: 100 }),
    [venueId]
  );

  // Inventory items (for PO lines)
  const { data: inventoryItems } = useApi(
    () => venueId
      ? inventoryApi.list({ venueId, page: 1, pageSize: 100 })
      : Promise.resolve({ items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0 }),
    [venueId]
  );

  const [showCreateSupplier, setShowCreateSupplier] = useState(false);
  const [showCreatePO, setShowCreatePO] = useState(false);
  const [supplierForm, setSupplierForm] = useState({ name: '', contactName: '', email: '', phone: '', address: '' });
  const [poForm, setPoForm] = useState({ supplierId: '', expectedDeliveryDate: '', notes: '' });
  const [poLines, setPoLines] = useState<{ inventoryItemId: string; quantityOrdered: string; unitCost: string }[]>([{ inventoryItemId: '', quantityOrdered: '1', unitCost: '0' }]);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const handleCreateSupplier = async () => {
    if (!supplierForm.name.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await suppliersApi.createSupplier({
        name: supplierForm.name,
        contactName: supplierForm.contactName || undefined,
        email: supplierForm.email || undefined,
        phone: supplierForm.phone || undefined,
        address: supplierForm.address || undefined,
      });
      setShowCreateSupplier(false);
      setSupplierForm({ name: '', contactName: '', email: '', phone: '', address: '' });
      setSuccessMsg('Supplier created successfully');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshSuppliers();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create supplier');
    } finally {
      setCreating(false);
    }
  };

  const handleCreatePO = async () => {
    if (!venueId || !poForm.supplierId || !poForm.expectedDeliveryDate) return;
    const validLines = poLines.filter(l => l.inventoryItemId && parseFloat(l.quantityOrdered) > 0);
    if (validLines.length === 0) { setFormError('Add at least one line item'); return; }
    setCreating(true);
    setFormError(null);
    try {
      await suppliersApi.createPurchaseOrder({
        venueId,
        supplierId: poForm.supplierId,
        expectedDeliveryDate: new Date(poForm.expectedDeliveryDate).toISOString(),
        notes: poForm.notes || undefined,
        lines: validLines.map(l => ({
          inventoryItemId: l.inventoryItemId,
          quantityOrdered: parseFloat(l.quantityOrdered),
          unitCost: parseFloat(l.unitCost) || 0,
        })),
      });
      setShowCreatePO(false);
      setPoForm({ supplierId: '', expectedDeliveryDate: '', notes: '' });
      setPoLines([{ inventoryItemId: '', quantityOrdered: '1', unitCost: '0' }]);
      setSuccessMsg('Purchase order created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshOrders();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create purchase order');
    } finally {
      setCreating(false);
    }
  };

  const handleReceive = async (id: string) => {
    try {
      await suppliersApi.receivePurchaseOrder(id);
      setSuccessMsg('Purchase order received — inventory updated. Create/link the supplier AP invoice in Finance > Workflows when required for accounting/settlement.');
      setTimeout(() => setSuccessMsg(null), 6000);
      refreshOrders();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to receive order');
    }
  };

  const handleSubmit = async (id: string) => {
    try {
      await suppliersApi.submitPurchaseOrder(id);
      setSuccessMsg('Purchase order submitted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshOrders();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to submit order');
    }
  };

  const handleCancel = async (id: string) => {
    try {
      await suppliersApi.cancelPurchaseOrder(id);
      setSuccessMsg('Purchase order cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshOrders();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel order');
    }
  };

  const addPOLine = () => setPoLines([...poLines, { inventoryItemId: '', quantityOrdered: '1', unitCost: '0' }]);
  const removePOLine = (idx: number) => setPoLines(poLines.filter((_, i) => i !== idx));
  const updatePOLine = (idx: number, field: string, value: string) => {
    setPoLines(poLines.map((l, i) => i === idx ? { ...l, [field]: value } : l));
  };

  const allSuppliers = suppliers?.items ?? [];
  const allOrders = orders?.items ?? [];
  const allItems = inventoryItems?.items ?? [];

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {/* Tabs */}
      <div className="flex gap-2 border-b border-gray-200">
        <button onClick={() => setTab('suppliers')} className={`px-4 py-2 text-sm font-medium border-b-2 transition-colors ${tab === 'suppliers' ? 'border-brand-500 text-brand-600' : 'border-transparent text-gray-500 hover:text-gray-700'}`}>
          <Truck size={14} className="inline mr-1" /> Suppliers ({allSuppliers.length})
        </button>
        <button onClick={() => setTab('orders')} className={`px-4 py-2 text-sm font-medium border-b-2 transition-colors ${tab === 'orders' ? 'border-brand-500 text-brand-600' : 'border-transparent text-gray-500 hover:text-gray-700'}`}>
          <FileText size={14} className="inline mr-1" /> Purchase Orders ({allOrders.length})
        </button>
      </div>

      {/* Suppliers Tab */}
      {tab === 'suppliers' && (
        <>
          <div className="flex justify-end">
            <button onClick={() => setShowCreateSupplier(true)} className="btn-primary flex items-center gap-2"><Plus size={16} /> Add Supplier</button>
          </div>
          {suppliersLoading ? <LoadingSpinner /> : allSuppliers.length === 0 ? (
            <EmptyState title="No suppliers" description="Add suppliers to manage purchase orders." />
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
              {allSuppliers.map(s => (
                <div key={s.id} className="card p-4">
                  <div className="flex items-center gap-3">
                    <div className="w-10 h-10 bg-blue-100 rounded-full flex items-center justify-center">
                      <Truck size={18} className="text-blue-600" />
                    </div>
                    <div>
                      <p className="font-semibold text-gray-900">{s.name}</p>
                      {s.contactName && <p className="text-xs text-gray-500">{s.contactName}</p>}
                    </div>
                  </div>
                  <div className="mt-2 text-xs text-gray-500 space-y-1">
                    {s.email && <p>{s.email}</p>}
                    {s.phone && <p>{s.phone}</p>}
                    {s.address && <p>{s.address}</p>}
                  </div>
                </div>
              ))}
            </div>
          )}
        </>
      )}

      {/* Purchase Orders Tab */}
      {tab === 'orders' && (
        <>
          <div className="flex justify-end">
            {venueId && <button onClick={() => setShowCreatePO(true)} className="btn-primary flex items-center gap-2"><Plus size={16} /> New PO</button>}
          </div>
          {ordersLoading ? <LoadingSpinner /> : allOrders.length === 0 ? (
            <EmptyState title="No purchase orders" description="Create a purchase order to restock inventory." />
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead><tr className="border-b text-left text-gray-500">
                  <th className="pb-2">Supplier</th><th className="pb-2">Status</th><th className="pb-2">Total</th>
                  <th className="pb-2">Expected</th><th className="pb-2">Received</th><th className="pb-2">Actions</th>
                </tr></thead>
                <tbody>
                  {allOrders.map(po => (
                    <tr key={po.id} className="border-b border-gray-100">
                      <td className="py-3 font-medium">{po.supplierName}</td>
                      <td className="py-3"><span className={`text-xs px-2 py-1 rounded-full ${poStatusBadge[po.status] || ''}`}>{po.status}</span></td>
                      <td className="py-3">${po.totalCost.toFixed(2)}</td>
                      <td className="py-3">{new Date(po.expectedDeliveryDate).toLocaleDateString()}</td>
                      <td className="py-3">{po.receivedAt ? new Date(po.receivedAt).toLocaleDateString() : '—'}</td>
                      <td className="py-3">
                        <div className="flex flex-wrap gap-2">
                          {po.status === 'Draft' && (
                            <button onClick={() => handleSubmit(po.id)} className="text-xs bg-blue-50 text-blue-700 px-2 py-1 rounded hover:bg-blue-100">
                              <Send size={12} className="inline mr-1" /> Submit
                            </button>
                          )}
                          {po.status === 'Submitted' && (
                            <button onClick={() => handleReceive(po.id)} className="text-xs bg-green-50 text-green-700 px-2 py-1 rounded hover:bg-green-100">
                              <CheckCircle size={12} className="inline mr-1" /> Receive
                            </button>
                          )}
                          {(po.status === 'Draft' || po.status === 'Submitted') && (
                            <button onClick={() => handleCancel(po.id)} className="text-xs bg-red-50 text-red-700 px-2 py-1 rounded hover:bg-red-100">
                              <XCircle size={12} className="inline mr-1" /> Cancel
                            </button>
                          )}
                        </div>
                        {po.status === 'Received' && (
                          <p className="text-xs text-gray-500 mt-1">
                            Inventory received. <a href="/finance" className="text-blue-600 hover:underline">Finance &gt; Workflows</a> can create/link supplier AP invoices for received POs.
                          </p>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      )}

      {/* Create Supplier Modal */}
      {showCreateSupplier && (
        <Modal title="Add Supplier" onClose={() => setShowCreateSupplier(false)}>
          <div className="space-y-3">
            <input placeholder="Supplier name *" value={supplierForm.name} onChange={(e) => setSupplierForm({ ...supplierForm, name: e.target.value })} className="input" />
            <input placeholder="Contact name" value={supplierForm.contactName} onChange={(e) => setSupplierForm({ ...supplierForm, contactName: e.target.value })} className="input" />
            <div className="grid grid-cols-2 gap-3">
              <input placeholder="Email" type="email" value={supplierForm.email} onChange={(e) => setSupplierForm({ ...supplierForm, email: e.target.value })} className="input" />
              <input placeholder="Phone" value={supplierForm.phone} onChange={(e) => setSupplierForm({ ...supplierForm, phone: e.target.value })} className="input" />
            </div>
            <input placeholder="Address" value={supplierForm.address} onChange={(e) => setSupplierForm({ ...supplierForm, address: e.target.value })} className="input" />
            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowCreateSupplier(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreateSupplier} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create'}</button>
            </div>
          </div>
        </Modal>
      )}

      {/* Create PO Modal */}
      {showCreatePO && (
        <Modal title="New Purchase Order" onClose={() => setShowCreatePO(false)}>
          <div className="space-y-3">
            <select value={poForm.supplierId} onChange={(e) => setPoForm({ ...poForm, supplierId: e.target.value })} className="input">
              <option value="">Select supplier *</option>
              {allSuppliers.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
            <div>
              <label className="text-xs text-gray-500">Expected delivery date *</label>
              <input type="date" value={poForm.expectedDeliveryDate} onChange={(e) => setPoForm({ ...poForm, expectedDeliveryDate: e.target.value })} className="input" />
            </div>
            <input placeholder="Notes" value={poForm.notes} onChange={(e) => setPoForm({ ...poForm, notes: e.target.value })} className="input" />

            <div>
              <div className="flex justify-between items-center mb-2">
                <label className="text-xs font-medium text-gray-700">Line Items</label>
                <button onClick={addPOLine} className="text-xs text-brand-600 hover:text-brand-700">+ Add line</button>
              </div>
              {poLines.map((line, idx) => (
                <div key={idx} className="flex gap-2 mb-2">
                  <select value={line.inventoryItemId} onChange={(e) => updatePOLine(idx, 'inventoryItemId', e.target.value)} className="input flex-1">
                    <option value="">Select item</option>
                    {allItems.map(i => <option key={i.id} value={i.id}>{i.name} ({i.unit})</option>)}
                  </select>
                  <input type="number" placeholder="Qty" value={line.quantityOrdered} onChange={(e) => updatePOLine(idx, 'quantityOrdered', e.target.value)} className="input w-20" />
                  <input type="number" step="0.01" placeholder="Cost" value={line.unitCost} onChange={(e) => updatePOLine(idx, 'unitCost', e.target.value)} className="input w-24" />
                  {poLines.length > 1 && (
                    <button onClick={() => removePOLine(idx)} className="text-red-500 hover:text-red-700"><XCircle size={16} /></button>
                  )}
                </div>
              ))}
            </div>

            <div className="flex justify-end gap-2 pt-2">
              <button onClick={() => setShowCreatePO(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleCreatePO} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create PO'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
