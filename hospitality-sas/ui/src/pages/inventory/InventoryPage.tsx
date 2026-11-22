import { useState } from 'react';
import { Plus, Search, AlertTriangle, Package, Edit2, Trash2, History } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { inventoryApi, type InventoryItemDto } from '../../lib/services';
import { VenueSelector, LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { useApi } from '../../hooks/useApi';

export function InventoryPage() {
  const [venueId, setVenueId] = useState('');
  const { data: items, loading, error, refresh } = useApi(
    () => inventoryApi.list({ venueId: venueId || undefined }),
    [venueId]
  );
  const [search, setSearch] = useState('');
  const [lowStockOnly, setLowStockOnly] = useState(false);
  const [showModal, setShowModal] = useState(false);
  const [newItem, setNewItem] = useState({ name: '', unit: 'Each', reorderThreshold: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [adjustItem, setAdjustItem] = useState<{ id: string; name: string } | null>(null);
  const [adjustForm, setAdjustForm] = useState({ movementType: 'Received', quantityDelta: '1', notes: '' });
  const [editItem, setEditItem] = useState<InventoryItemDto | null>(null);
  const [editForm, setEditForm] = useState({ name: '', reorderThreshold: '' });
  const [movementsItem, setMovementsItem] = useState<{ id: string; name: string } | null>(null);
  const { data: movements, loading: movLoading } = useApi(
    () => movementsItem ? inventoryApi.listMovements(movementsItem.id) : Promise.resolve([]),
    [movementsItem?.id ?? '']
  );

  const filtered = (items ?? []).filter(i => {
    const matchesSearch = i.name.toLowerCase().includes(search.toLowerCase());
    const isLow = i.currentQuantity <= i.reorderThreshold;
    const matchesLowStock = !lowStockOnly || isLow;
    return matchesSearch && matchesLowStock;
  });

  const lowStockCount = (items ?? []).filter(i => i.currentQuantity <= i.reorderThreshold).length;

  const handleCreate = async () => {
    if (!newItem.name.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await inventoryApi.create({ venueId, name: newItem.name, unit: newItem.unit, reorderThreshold: parseFloat(newItem.reorderThreshold) || 0 });
      setShowModal(false);
      setNewItem({ name: '', unit: 'Each', reorderThreshold: '' });
      setSuccessMsg('Item created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create item');
    } finally {
      setCreating(false);
    }
  };

  const handleAdjust = async () => {
    if (!adjustItem || !adjustForm.quantityDelta) return;
    setCreating(true);
    setFormError(null);
    try {
      await inventoryApi.adjustStock(adjustItem.id, adjustForm.movementType, parseFloat(adjustForm.quantityDelta) || 0, adjustForm.notes || undefined);
      setAdjustItem(null);
      setAdjustForm({ movementType: 'Received', quantityDelta: '1', notes: '' });
      setSuccessMsg('Stock adjusted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to adjust stock');
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editItem || !editForm.name.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await inventoryApi.update(editItem.id, { name: editForm.name, reorderThreshold: parseFloat(editForm.reorderThreshold) || 0 });
      setEditItem(null);
      setSuccessMsg('Item updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update item');
    } finally {
      setCreating(false);
    }
  };

  const handleDeactivate = async (item: InventoryItemDto) => {
    if (!confirm(`Deactivate "${item.name}"? It will be removed from active inventory.`)) return;
    try {
      await inventoryApi.deactivate(item.id);
      setSuccessMsg('Item deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate item');
    }
  };

  if (loading) return <LoadingSpinner message="Loading inventory..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Total Items</p><p className="text-2xl font-bold">{(items ?? []).length}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Low Stock Alerts</p><p className="text-2xl font-bold text-red-600">{lowStockCount}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Total Units</p><p className="text-2xl font-bold">{(items ?? []).reduce((sum, i) => sum + i.currentQuantity, 0).toFixed(0)}</p></div>
      </div>

      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex items-center gap-3 flex-1">
          <div className="relative flex-1 max-w-sm">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search inventory..." className="input-field pl-10" />
          </div>
          <label className="flex items-center gap-2 text-sm text-gray-600 cursor-pointer">
            <input type="checkbox" checked={lowStockOnly} onChange={e => setLowStockOnly(e.target.checked)} className="rounded border-gray-300 text-brand-600 focus:ring-brand-500" />
            Low stock only
          </label>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Item</button>
      </div>

      {filtered.length === 0 ? (
        <EmptyState title="No inventory items found" description="Create your first inventory item to start tracking stock" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead>
              <tr className="border-b border-gray-200 bg-gray-50">
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Item</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Quantity</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Unit</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Reorder At</th>
                <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
                <th className="px-6 py-3"></th>
              </tr>
            </thead>
            <tbody className="divide-y divide-gray-100">
              {filtered.map(item => {
                const isLow = item.currentQuantity <= item.reorderThreshold;
                return (
                  <tr key={item.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4">
                      <div className="flex items-center gap-3">
                        <Package size={18} className={isLow ? 'text-red-500' : 'text-gray-400'} />
                        <span className="font-medium text-gray-900">{item.name}</span>
                      </div>
                    </td>
                    <td className="px-6 py-4 text-sm font-medium">{item.currentQuantity}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{item.unit}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{item.reorderThreshold}</td>
                    <td className="px-6 py-4">
                      {isLow
                        ? <span className="badge bg-red-100 text-red-700 flex items-center gap-1 w-fit"><AlertTriangle size={12} /> Low Stock</span>
                        : <span className="badge bg-green-100 text-green-800">In Stock</span>}
                    </td>
                    <td className="px-6 py-4 flex gap-1">
                      <button onClick={() => setAdjustItem({ id: item.id, name: item.name })} className="btn-ghost text-xs py-1.5">Adjust</button>
                      <button onClick={() => setMovementsItem({ id: item.id, name: item.name })} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><History size={10} /></button>
                      <button onClick={() => { setEditItem(item); setEditForm({ name: item.name, reorderThreshold: String(item.reorderThreshold) }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Edit2 size={10} /></button>
                      <button onClick={() => handleDeactivate(item)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-0.5"><Trash2 size={10} /></button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {adjustItem && (
        <Modal onClose={() => setAdjustItem(null)} title={`Adjust Stock — ${adjustItem.name}`}>
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Movement Type</label>
              <select value={adjustForm.movementType} onChange={e => setAdjustForm({ ...adjustForm, movementType: e.target.value })} className="input-field">
                <option>Received</option><option>Used</option><option>Wasted</option><option>Returned</option><option>Correction</option>
              </select>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Quantity (+/-)</label><input type="number" step="0.01" value={adjustForm.quantityDelta} onChange={e => setAdjustForm({ ...adjustForm, quantityDelta: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><input value={adjustForm.notes} onChange={e => setAdjustForm({ ...adjustForm, notes: e.target.value })} className="input-field" placeholder="e.g. Delivery received, spoilage..." /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setAdjustItem(null)} className="btn-secondary">Cancel</button><button onClick={handleAdjust} disabled={creating} className="btn-primary">{creating ? 'Adjusting...' : 'Adjust Stock'}</button></div>
          </div>
        </Modal>
      )}

      {editItem && (
        <Modal onClose={() => setEditItem(null)} title="Edit Inventory Item">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={editForm.name} onChange={e => setEditForm({ ...editForm, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reorder Threshold</label><input type="number" value={editForm.reorderThreshold} onChange={e => setEditForm({ ...editForm, reorderThreshold: e.target.value })} className="input-field" /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setEditItem(null)} className="btn-secondary">Cancel</button><button onClick={handleEdit} disabled={creating} className="btn-primary">{creating ? 'Saving...' : 'Save Changes'}</button></div>
          </div>
        </Modal>
      )}

      {movementsItem && (
        <Modal onClose={() => setMovementsItem(null)} title={`Stock Movements — ${movementsItem.name}`}>
          <div className="space-y-4">
            {movLoading ? <LoadingSpinner message="Loading movements..." /> : (movements ?? []).length === 0 ? (
              <EmptyState title="No movements yet" description="Stock movements will appear after adjustments" />
            ) : (
              <div className="max-h-80 overflow-y-auto">
                <table className="w-full">
                  <thead><tr className="border-b border-gray-200 bg-gray-50">
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Type</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Delta</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Notes</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Date</th>
                  </tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {(movements ?? []).map(m => (
                      <tr key={m.id}>
                        <td className="px-4 py-2 text-sm"><span className="badge bg-gray-100 text-gray-700">{m.movementType}</span></td>
                        <td className="px-4 py-2 text-sm font-medium">{m.quantityDelta > 0 ? '+' : ''}{m.quantityDelta}</td>
                        <td className="px-4 py-2 text-sm text-gray-500">{m.notes || '—'}</td>
                        <td className="px-4 py-2 text-sm text-gray-500">{new Date(m.createdAt).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <div className="flex justify-end pt-2"><button onClick={() => setMovementsItem(null)} className="btn-secondary">Close</button></div>
          </div>
        </Modal>
      )}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Inventory Item">
          <div className="space-y-4">
            {formError && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={newItem.name} onChange={e => setNewItem({ ...newItem, name: e.target.value })} className="input-field" placeholder="e.g. San Marzano Tomatoes" /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Unit</label><select value={newItem.unit} onChange={e => setNewItem({ ...newItem, unit: e.target.value })} className="input-field"><option>Each</option><option>Kg</option><option>G</option><option>L</option><option>Ml</option><option>Oz</option><option>Lb</option></select></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reorder Threshold</label><input type="number" value={newItem.reorderThreshold} onChange={e => setNewItem({ ...newItem, reorderThreshold: e.target.value })} className="input-field" /></div>
            </div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Item'}</button></div>
          </div>
        </Modal>
      )}
    </div>
  );
}
