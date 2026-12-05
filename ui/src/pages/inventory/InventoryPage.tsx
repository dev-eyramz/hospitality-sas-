import { confirmAction } from '../../components/shared';
import { useEffect, useState } from 'react';
import { Plus, Search, AlertTriangle, Package, Edit2, Trash2, History, ClipboardList, CheckCircle } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { inventoryApi, inventoryCategoriesApi, type InventoryCategoryDto, type InventoryItemDto } from '../../lib/services';
import { VenueSelector, LoadingSpinner, ErrorBanner, EmptyState } from '../../components/shared';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';

export function InventoryPage() {
  const [venueId, setVenueId] = useState('');
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState('');
  const [activeSearch, setActiveSearch] = useState('');
  const [lowStockOnly, setLowStockOnly] = useState(false);
  const { user } = useAuth();
  const canManageCounts = user?.role === 'Owner' || user?.role === 'Manager';
  const { data: items, loading, error, refresh } = useApi(
    () => inventoryApi.list({
      venueId: venueId || undefined,
      lowStockOnly,
      search: activeSearch || undefined,
      page,
      pageSize: 25,
    }),
    [venueId, lowStockOnly, activeSearch, page]
  );
  const { data: categories } = useApi<InventoryCategoryDto[]>(
    () => venueId ? inventoryCategoriesApi.list(venueId) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const { data: counts, loading: countsLoading, error: countsError, refresh: refreshCounts } = useApi(
    () => venueId && canManageCounts ? inventoryApi.listCounts(venueId) : Promise.resolve([]),
    [venueId, canManageCounts]
  );
  const [selectedCountId, setSelectedCountId] = useState<string | null>(null);
  const { data: selectedCount, loading: countLoading, error: countError, refresh: refreshCount } = useApi(
    () => selectedCountId ? inventoryApi.getCount(selectedCountId) : Promise.resolve(null),
    [selectedCountId]
  );
  const [showStartCount, setShowStartCount] = useState(false);
  const [countNotes, setCountNotes] = useState('');
  const [countedValues, setCountedValues] = useState<Record<string, string>>({});
  const [savingCountLine, setSavingCountLine] = useState<string | null>(null);
  const [showModal, setShowModal] = useState(false);
  const [newItem, setNewItem] = useState({ name: '', sku: '', unit: 'Each', reorderThreshold: '', inventoryCategoryId: '' });
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [adjustItem, setAdjustItem] = useState<{ id: string; name: string } | null>(null);
  const [adjustForm, setAdjustForm] = useState({ movementType: 'Received', quantityDelta: '1', notes: '' });
  const [editItem, setEditItem] = useState<InventoryItemDto | null>(null);
  const [editForm, setEditForm] = useState({ name: '', sku: '', reorderThreshold: '', inventoryCategoryId: '' });
  const [movementsItem, setMovementsItem] = useState<{ id: string; name: string } | null>(null);
  const { data: movements, loading: movLoading } = useApi(
    () => movementsItem ? inventoryApi.listMovements(movementsItem.id) : Promise.resolve([]),
    [movementsItem?.id ?? '']
  );

  const inventoryItems = items?.items ?? [];
  const filtered = inventoryItems;

  const lowStockCount = inventoryItems.filter(i => i.currentQuantity <= i.reorderThreshold).length;

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setActiveSearch(search.trim());
      setPage(1);
    }, 300);
    return () => window.clearTimeout(timer);
  }, [search]);

  useEffect(() => {
    setPage(1);
  }, [venueId, lowStockOnly]);

  useEffect(() => {
    if (!selectedCount) return;
    setCountedValues(Object.fromEntries(
      selectedCount.lines.map(line => [
        line.inventoryItemId,
        line.isCounted ? String(line.countedQuantity) : '',
      ])
    ));
  }, [selectedCount]);

  useEffect(() => {
    setSelectedCountId(null);
  }, [venueId]);

  const handleStartCount = async () => {
    if (!venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      const { id } = await inventoryApi.startCount({ venueId, notes: countNotes.trim() || undefined });
      setShowStartCount(false);
      setCountNotes('');
      setSelectedCountId(id);
      setSuccessMsg('Inventory count started');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshCounts();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to start inventory count');
    } finally {
      setCreating(false);
    }
  };

  const handleRecordCountLine = async (inventoryItemId: string) => {
    if (!selectedCount) return;
    const rawCount = countedValues[inventoryItemId]?.trim();
    if (!rawCount) {
      setFormError('Enter a nonnegative counted quantity.');
      return;
    }
    const countedQuantity = Number(rawCount);
    if (!Number.isFinite(countedQuantity) || countedQuantity < 0) {
      setFormError('Enter a nonnegative counted quantity.');
      return;
    }

    setSavingCountLine(inventoryItemId);
    setFormError(null);
    try {
      await inventoryApi.recordCountLine(selectedCount.id, inventoryItemId, countedQuantity);
      await refreshCount();
      refreshCounts();
      setSuccessMsg('Count line recorded');
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to record count line');
    } finally {
      setSavingCountLine(null);
    }
  };

  const handleCompleteCount = async () => {
    if (!selectedCount) return;
    setCreating(true);
    setFormError(null);
    try {
      const result = await inventoryApi.completeCount(selectedCount.id);
      await refreshCount();
      refreshCounts();
      refresh();
      setSuccessMsg(`Inventory count completed (${result.adjustedLineCount} stock adjustments)`);
      setTimeout(() => setSuccessMsg(null), 4000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to complete inventory count');
    } finally {
      setCreating(false);
    }
  };

  const handleCreate = async () => {
    if (!newItem.name.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      await inventoryApi.create({
        venueId, name: newItem.name, unit: newItem.unit,
        reorderThreshold: parseFloat(newItem.reorderThreshold) || 0,
        inventoryCategoryId: newItem.inventoryCategoryId || undefined,
        sku: newItem.sku.trim() || undefined,
      });
      setShowModal(false);
      setNewItem({ name: '', sku: '', unit: 'Each', reorderThreshold: '', inventoryCategoryId: '' });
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
    const quantity = parseFloat(adjustForm.quantityDelta);
    if (!Number.isFinite(quantity) || quantity === 0) {
      setFormError('Enter a non-zero quantity.');
      return;
    }
    if (adjustForm.movementType === 'Received' && quantity < 0) {
      setFormError('Received stock must use a positive quantity. Use an adjustment to decrease stock.');
      return;
    }
    if (adjustForm.movementType === 'Wasted' && !adjustForm.notes.trim()) {
      setFormError('A reason is required when recording waste.');
      return;
    }
    setCreating(true);
    setFormError(null);
    try {
      if (adjustForm.movementType === 'Wasted') {
        await inventoryApi.recordWaste(adjustItem.id, Math.abs(quantity), adjustForm.notes.trim());
      } else {
        await inventoryApi.adjustStock(adjustItem.id, adjustForm.movementType, quantity, adjustForm.notes.trim() || undefined);
      }
      setAdjustItem(null);
      setAdjustForm({ movementType: 'Received', quantityDelta: '1', notes: '' });
      setSuccessMsg(adjustForm.movementType === 'Wasted' ? 'Waste recorded' : 'Stock adjusted');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : (adjustForm.movementType === 'Wasted' ? 'Failed to record waste' : 'Failed to adjust stock'));
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editItem || !editForm.name.trim()) return;
    setCreating(true);
    setFormError(null);
    try {
      await inventoryApi.update(editItem.id, {
        name: editForm.name,
        sku: editForm.sku.trim() || undefined,
        clearSku: !editForm.sku.trim(),
        reorderThreshold: parseFloat(editForm.reorderThreshold) || 0,
        inventoryCategoryId: editForm.inventoryCategoryId || undefined,
        clearInventoryCategory: !editForm.inventoryCategoryId,
      });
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
    if (!await confirmAction(`Deactivate "${item.name}"? It will be removed from active inventory.`)) return;
    try {
      await inventoryApi.deactivate(item.id);
      setSuccessMsg('Item deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate item');
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center gap-3 sm:gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading inventory..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>

      <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Matching Items</p><p className="text-2xl font-bold">{items?.totalCount ?? inventoryItems.length}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Low Stock on Page</p><p className="text-2xl font-bold text-red-600">{lowStockCount}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500 mb-1">Units on Page</p><p className="text-2xl font-bold">{inventoryItems.reduce((sum, i) => sum + i.currentQuantity, 0).toFixed(0)}</p></div>
      </div>

      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex w-full flex-col items-stretch gap-3 sm:flex-row sm:items-center sm:flex-1">
          <div className="relative w-full max-w-sm flex-1">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search inventory..." className="input-field pl-10" />
          </div>
          <label className="flex items-center gap-2 text-sm text-gray-600 cursor-pointer">
            <input type="checkbox" checked={lowStockOnly} onChange={e => setLowStockOnly(e.target.checked)} className="rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500" />
            Low stock only
          </label>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary self-stretch sm:self-auto"><Plus size={18} className="mr-2" /> Add Item</button>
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
                        <div>
                          <span className="font-medium text-gray-900">{item.name}</span>
                          {item.sku && <p className="text-xs text-gray-500">SKU: {item.sku}</p>}
                          {item.inventoryCategoryId && <p className="text-xs text-gray-500">{categories?.find(category => category.id === item.inventoryCategoryId)?.name ?? 'Category'}</p>}
                        </div>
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
                      <button onClick={() => { setEditItem(item); setEditForm({ name: item.name, sku: item.sku ?? '', reorderThreshold: String(item.reorderThreshold), inventoryCategoryId: item.inventoryCategoryId ?? '' }); setFormError(null); }} className="btn-ghost text-xs py-1.5 flex items-center gap-0.5"><Edit2 size={10} /></button>
                      <button onClick={() => handleDeactivate(item)} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-0.5"><Trash2 size={10} /></button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      {items && items.totalPages > 1 && (
        <div className="flex items-center justify-between">
          <p className="text-sm text-gray-500">
            Page {items.page} of {items.totalPages}
          </p>
          <div className="flex gap-2">
            <button className="btn-secondary" disabled={page <= 1} onClick={() => setPage(current => current - 1)}>Previous</button>
            <button className="btn-secondary" disabled={page >= items.totalPages} onClick={() => setPage(current => current + 1)}>Next</button>
          </div>
        </div>
      )}

      {canManageCounts && (
        <section className="space-y-3">
          <div className="flex items-center justify-between">
            <h2 className="text-lg font-semibold flex items-center gap-2"><ClipboardList size={18} /> Inventory Counts</h2>
            {venueId && <button onClick={() => { setFormError(null); setShowStartCount(true); }} className="btn-primary"><Plus size={16} className="mr-2" /> Start Count</button>}
          </div>
          {!venueId ? (
            <p className="text-sm text-gray-500">Select a venue to view and start inventory counts.</p>
          ) : countsLoading ? <LoadingSpinner message="Loading inventory counts..." /> : countsError ? (
            <ErrorBanner error={countsError} onRetry={refreshCounts} />
          ) : (counts ?? []).length === 0 ? (
            <EmptyState title="No inventory counts" description="Start a count to record physical stock and reconcile differences." />
          ) : (
            <div className="card divide-y divide-gray-100">
              {(counts ?? []).map(count => (
                <button key={count.id} onClick={() => { setFormError(null); setSelectedCountId(count.id); }} className="w-full flex items-center justify-between p-4 text-left hover:bg-gray-50">
                  <div>
                    <p className="font-medium text-gray-900">{count.notes || 'Inventory count'}</p>
                    <p className="text-xs text-gray-500">{new Date(count.createdAt).toLocaleString()}</p>
                  </div>
                  <span className={`badge ${count.status === 'Completed' ? 'bg-green-100 text-green-800' : 'bg-yellow-100 text-yellow-800'}`}>{count.status}</span>
                </button>
              ))}
            </div>
          )}
        </section>
      )}

      {showStartCount && (
        <Modal onClose={() => setShowStartCount(false)} title="Start Inventory Count">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <p className="text-sm text-gray-600">Active inventory items at this venue will be included. Every item must be physically counted before the count can be completed.</p>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Notes</label><input value={countNotes} onChange={e => setCountNotes(e.target.value)} className="input-field" placeholder="Optional notes for this count" /></div>
            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowStartCount(false)} className="btn-secondary">Cancel</button>
              <button onClick={handleStartCount} disabled={creating} className="btn-primary">{creating ? 'Starting...' : 'Start Count'}</button>
            </div>
          </div>
        </Modal>
      )}

      {selectedCountId && (
        <Modal onClose={() => setSelectedCountId(null)} title="Inventory Count">
          {countLoading ? <LoadingSpinner message="Loading count..." /> : countError ? (
            <ErrorBanner error={countError} onRetry={refreshCount} />
          ) : selectedCount ? (
            <div className="space-y-4">
              {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
              <div className="flex items-start justify-between gap-4">
                <div>
                  <p className="text-sm text-gray-600">{selectedCount.notes || 'No notes'}</p>
                  <p className="text-xs text-gray-500">Started {new Date(selectedCount.createdAt).toLocaleString()}</p>
                  {selectedCount.completedAt && <p className="text-xs text-gray-500">Completed {new Date(selectedCount.completedAt).toLocaleString()}</p>}
                </div>
                <span className={`badge ${selectedCount.status === 'Completed' ? 'bg-green-100 text-green-800' : 'bg-yellow-100 text-yellow-800'}`}>{selectedCount.status}</span>
              </div>
              <p className="text-sm text-gray-600">{selectedCount.lines.filter(line => line.isCounted).length} of {selectedCount.lines.length} items counted</p>
              <div className="max-h-96 overflow-auto">
                <table className="w-full text-sm">
                  <thead><tr className="border-b text-left text-gray-500">
                    <th className="py-2">Item</th><th className="py-2">System</th><th className="py-2">Physical count</th><th className="py-2"></th>
                  </tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {selectedCount.lines.map(line => (
                      <tr key={line.inventoryItemId}>
                        <td className="py-2 pr-2">{line.name}</td>
                        <td className="py-2 pr-2">{line.systemQuantity}</td>
                        <td className="py-2 pr-2">
                          <input
                            aria-label={`Counted quantity for ${line.name}`}
                            type="number"
                            min="0"
                            step="0.01"
                            value={countedValues[line.inventoryItemId] ?? ''}
                            onChange={e => setCountedValues(values => ({ ...values, [line.inventoryItemId]: e.target.value }))}
                            disabled={selectedCount.status !== 'Draft' || savingCountLine === line.inventoryItemId}
                            className="input-field w-28"
                          />
                        </td>
                        <td className="py-2 text-right">
                          {selectedCount.status === 'Draft' && (
                            <button onClick={() => handleRecordCountLine(line.inventoryItemId)} disabled={savingCountLine === line.inventoryItemId} className="btn-secondary text-xs">
                              {savingCountLine === line.inventoryItemId ? 'Saving...' : line.isCounted ? 'Update' : 'Record'}
                            </button>
                          )}
                          {selectedCount.status === 'Completed' && line.isCounted && <CheckCircle size={16} className="text-green-600 ml-auto" />}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="flex justify-end gap-3 pt-2">
                <button onClick={() => setSelectedCountId(null)} className="btn-secondary">Close</button>
                {selectedCount.status === 'Draft' && (
                  <button
                    onClick={handleCompleteCount}
                    disabled={creating || !selectedCount.lines.every(line => line.isCounted)}
                    className="btn-primary"
                  >
                    {creating ? 'Completing...' : 'Complete Count'}
                  </button>
                )}
              </div>
            </div>
          ) : null}
        </Modal>
      )}

      {adjustItem && (
        <Modal onClose={() => setAdjustItem(null)} title={`Adjust Stock — ${adjustItem.name}`}>
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Movement Type</label>
              <select value={adjustForm.movementType} onChange={e => setAdjustForm({ ...adjustForm, movementType: e.target.value })} className="input-field">
                <option value="Received">Received</option>
                <option value="Wasted">Wasted</option>
                <option value="Adjusted">Adjustment / correction</option>
              </select>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">{adjustForm.movementType === 'Wasted' ? 'Quantity wasted' : 'Quantity (+/-)'}</label><input type="number" min={adjustForm.movementType === 'Wasted' ? '0.01' : undefined} step="0.01" value={adjustForm.quantityDelta} onChange={e => setAdjustForm({ ...adjustForm, quantityDelta: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">{adjustForm.movementType === 'Wasted' ? 'Reason (required)' : 'Notes'}</label><input value={adjustForm.notes} onChange={e => setAdjustForm({ ...adjustForm, notes: e.target.value })} className="input-field" placeholder={adjustForm.movementType === 'Wasted' ? 'e.g. Spoilage, breakage, expired' : 'e.g. Delivery received, correction...'} /></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setAdjustItem(null)} className="btn-secondary">Cancel</button><button onClick={handleAdjust} disabled={creating} className="btn-primary">{creating ? (adjustForm.movementType === 'Wasted' ? 'Recording...' : 'Adjusting...') : (adjustForm.movementType === 'Wasted' ? 'Record Waste' : 'Adjust Stock')}</button></div>
          </div>
        </Modal>
      )}

      {editItem && (
        <Modal onClose={() => setEditItem(null)} title="Edit Inventory Item">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={editForm.name} onChange={e => setEditForm({ ...editForm, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">SKU</label><input value={editForm.sku} onChange={e => setEditForm({ ...editForm, sku: e.target.value })} className="input-field" maxLength={100} /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reorder Threshold</label><input type="number" value={editForm.reorderThreshold} onChange={e => setEditForm({ ...editForm, reorderThreshold: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Category</label><select value={editForm.inventoryCategoryId} onChange={e => setEditForm({ ...editForm, inventoryCategoryId: e.target.value })} className="input-field"><option value="">Uncategorized</option>{(categories ?? []).map(category => <option key={category.id} value={category.id}>{category.name}</option>)}</select></div>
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
              <div className="max-h-96 overflow-y-auto">
                <table className="w-full">
                  <thead><tr className="border-b border-gray-200 bg-gray-50">
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Type</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Delta</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Reference</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Notes</th>
                    <th className="text-left text-xs font-medium text-gray-500 uppercase px-4 py-2">Date</th>
                  </tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {(movements ?? []).map(m => (
                      <tr key={m.id} className="align-top">
                        <td className="px-4 py-2 text-sm"><span className="badge bg-gray-100 text-gray-700">{m.movementType}</span></td>
                        <td className={`px-4 py-2 text-sm font-medium ${m.quantityDelta > 0 ? 'text-green-700' : m.quantityDelta < 0 ? 'text-red-700' : 'text-gray-700'}`}>{m.quantityDelta > 0 ? '+' : ''}{m.quantityDelta}</td>
                        <td className="px-4 py-2 text-sm text-gray-500">{m.referenceOrderId ? <span className="font-mono text-xs">Order {m.referenceOrderId.slice(0, 8)}</span> : '—'}</td>
                        <td className="px-4 py-2 text-sm text-gray-500 whitespace-pre-wrap">{m.notes || '—'}</td>
                        <td className="px-4 py-2 text-sm text-gray-500 whitespace-nowrap">{new Date(m.createdAt).toLocaleString([], { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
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
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={newItem.name} onChange={e => setNewItem({ ...newItem, name: e.target.value })} className="input-field" placeholder="e.g. San Marzano Tomatoes" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">SKU (optional)</label><input value={newItem.sku} onChange={e => setNewItem({ ...newItem, sku: e.target.value })} className="input-field" maxLength={100} /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Unit</label><select value={newItem.unit} onChange={e => setNewItem({ ...newItem, unit: e.target.value })} className="input-field"><option>Each</option><option>Kg</option><option>G</option><option>L</option><option>Ml</option><option>Oz</option><option>Lb</option></select></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Reorder Threshold</label><input type="number" value={newItem.reorderThreshold} onChange={e => setNewItem({ ...newItem, reorderThreshold: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Category</label><select value={newItem.inventoryCategoryId} onChange={e => setNewItem({ ...newItem, inventoryCategoryId: e.target.value })} className="input-field"><option value="">Uncategorized</option>{(categories ?? []).map(category => <option key={category.id} value={category.id}>{category.name}</option>)}</select></div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Item'}</button></div>
          </div>
        </Modal>
      )}
      </>}
    </div>
  );
}
