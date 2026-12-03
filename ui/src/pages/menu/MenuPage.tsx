import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Plus, Search, UtensilsCrossed, Edit2, Trash2 } from 'lucide-react';
import { Modal } from '../venues/VenuesPage';
import { menuCategoriesApi, menuItemsApi, type MenuCategoryDto, type MenuItemDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';

export function MenuItemsPage() {
  const [venueId, setVenueId] = useState('');
  const { data: items, loading, error, refresh } = useApi(
    () => menuItemsApi.list({ venueId: venueId || undefined }),
    [venueId]
  );
  const { data: managedCategories } = useApi<MenuCategoryDto[]>(
    () => venueId ? menuCategoriesApi.list(venueId) : Promise.resolve([]),
    [venueId],
    !!venueId,
  );
  const [search, setSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState('all');
  const [showModal, setShowModal] = useState(false);
  const [newItem, setNewItem] = useState({ name: '', sku: '', category: '', menuCategoryId: '', price: '', description: '' });
  const [newPhoto, setNewPhoto] = useState<File | null>(null);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [editItem, setEditItem] = useState<MenuItemDto | null>(null);
  const [editForm, setEditForm] = useState({ name: '', sku: '', category: '', menuCategoryId: '', price: '', description: '' });
  const [editPhoto, setEditPhoto] = useState<File | null>(null);

  const categories = ['all', ...new Set((items ?? []).map(i => i.category).filter(Boolean) as string[])];
  const filtered = (items ?? []).filter(i => {
    const matchesSearch = i.name.toLowerCase().includes(search.toLowerCase());
    const managedCategoryName = managedCategories?.find(category => category.id === i.menuCategoryId)?.name;
    const matchesCategory = categoryFilter === 'all' || (managedCategoryName ?? i.category) === categoryFilter;
    return matchesSearch && matchesCategory;
  });
  const categoryName = (item: MenuItemDto) =>
    managedCategories?.find(category => category.id === item.menuCategoryId)?.name ?? item.category;

  const handleToggleAvailability = async (item: MenuItemDto) => {
    setFormError(null);
    try {
      await menuItemsApi.setAvailability(item.id, !item.isAvailable);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update menu availability.');
    }
  };

  const handleCreate = async () => {
    if (!newItem.name.trim() || !venueId) return;
    const price = Number(newItem.price);
    if (!newItem.price.trim() || !Number.isFinite(price) || price < 0) {
      setFormError('Enter a valid menu price of zero or greater.');
      return;
    }
    setCreating(true);
    setFormError(null);
    try {
      const created = await menuItemsApi.create({
        venueId, name: newItem.name, category: newItem.category || undefined,
        menuCategoryId: newItem.menuCategoryId || undefined,
        price, description: newItem.description || undefined,
        sku: newItem.sku.trim() || undefined,
      });
      if (newPhoto) {
        try {
          await menuItemsApi.uploadPhoto(created.id, newPhoto);
        } catch (photoError) {
          setShowModal(false);
          setNewPhoto(null);
          setSuccessMsg('Menu item created, but its photo could not be uploaded.');
          setFormError(photoError instanceof Error ? photoError.message : 'Photo upload failed.');
          refresh();
          return;
        }
      }
      setShowModal(false);
      setNewPhoto(null);
      setNewItem({ name: '', sku: '', category: '', menuCategoryId: '', price: '', description: '' });
      setSuccessMsg('Menu item created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create item');
    } finally {
      setCreating(false);
    }
  };

  const handleEdit = async () => {
    if (!editItem || !editForm.name.trim()) return;
    const price = Number(editForm.price);
    if (!editForm.price.trim() || !Number.isFinite(price) || price < 0) {
      setFormError('Enter a valid menu price of zero or greater.');
      return;
    }
    setCreating(true);
    setFormError(null);
    try {
      await menuItemsApi.update(editItem.id, {
        name: editForm.name, category: editForm.category || undefined,
        menuCategoryId: editForm.menuCategoryId || undefined,
        clearMenuCategory: !editForm.menuCategoryId,
        price, description: editForm.description || undefined,
        sku: editForm.sku.trim() || undefined, clearSku: !editForm.sku.trim(),
      });
      if (editPhoto) {
        try {
          await menuItemsApi.uploadPhoto(editItem.id, editPhoto);
        } catch (photoError) {
          setEditItem(null);
          setEditPhoto(null);
          setSuccessMsg('Menu item updated, but its photo could not be uploaded.');
          setFormError(photoError instanceof Error ? photoError.message : 'Photo upload failed.');
          refresh();
          return;
        }
      }
      setEditItem(null);
      setEditPhoto(null);
      setSuccessMsg('Menu item updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update item');
    } finally {
      setCreating(false);
    }
  };

  const handleDeactivate = async (item: MenuItemDto) => {
    if (!await confirmAction(`Remove "${item.name}" from the menu? It will be deactivated.`)) return;
    try {
      await menuItemsApi.deactivate(item.id);
      setSuccessMsg('Menu item deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate item');
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {loading ? <LoadingSpinner message="Loading menu..." />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex items-center gap-3 flex-1">
          <div className="relative flex-1 max-w-sm">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search menu..." className="input-field pl-10" />
          </div>
          <select value={categoryFilter} onChange={e => setCategoryFilter(e.target.value)} className="input-field w-auto">
            {categories.map(c => <option key={c} value={c}>{c === 'all' ? 'All Categories' : c}</option>)}
          </select>
        </div>
        <button onClick={() => setShowModal(true)} className="btn-primary"><Plus size={18} className="mr-2" /> Add Item</button>
      </div>

      {filtered.length === 0 ? (
        <EmptyState title="No menu items found" description="Create your first menu item to get started" />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
          {filtered.map(item => (
            <div key={item.id} className={`card p-5 transition-all hover:shadow-md ${!item.isAvailable ? 'opacity-60' : ''}`}>
              <div className="mb-3 overflow-hidden rounded-lg bg-orange-50">
                {item.photoUrl
                  ? <img src={item.photoUrl} alt={item.name} className="h-40 w-full object-cover" />
                  : <div className="flex h-24 items-center justify-center"><UtensilsCrossed size={24} className="text-orange-600" /></div>}
              </div>
              <div className="flex items-start justify-between mb-3">
                <button onClick={() => handleToggleAvailability(item)} className={`text-xs font-medium px-2 py-0.5 rounded-full cursor-pointer transition-colors ${item.isAvailable ? 'bg-green-100 text-green-800 hover:bg-green-200' : 'bg-red-100 text-red-700 hover:bg-red-200'}`}>
                  {item.isAvailable ? 'Available' : "86'd"}
                </button>
              </div>
              <h3 className="font-semibold text-gray-900">{item.name}</h3>
              {item.sku && <p className="text-xs text-gray-500">SKU: {item.sku}</p>}
              {categoryName(item) && <p className="text-xs text-gray-500 mt-0.5">{categoryName(item)}</p>}
              <div className="flex items-center justify-between mt-3 pt-3 border-t border-gray-100">
                <span className="text-lg font-bold text-brand-600">
                  {item.currencyCode
                    ? new Intl.NumberFormat(undefined, { style: 'currency', currency: item.currencyCode }).format(item.price)
                    : item.price.toFixed(2)}
                </span>
                <div className="flex gap-1">
                  <button onClick={() => { setEditItem(item); setEditPhoto(null); setEditForm({ name: item.name, sku: item.sku ?? '', category: item.category ?? '', menuCategoryId: item.menuCategoryId ?? '', price: String(item.price), description: item.description ?? '' }); setFormError(null); }} className="btn-ghost text-xs py-1 flex items-center gap-0.5"><Edit2 size={10} /> Edit</button>
                  <button onClick={() => handleDeactivate(item)} className="btn-ghost text-xs py-1 text-red-600 flex items-center gap-0.5"><Trash2 size={10} /></button>
                </div>
              </div>
            </div>
          ))}
        </div>
      )}
      </>}

      {showModal && (
        <Modal onClose={() => setShowModal(false)} title="Add Menu Item">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={newItem.name} onChange={e => setNewItem({ ...newItem, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">SKU (optional)</label><input value={newItem.sku} onChange={e => setNewItem({ ...newItem, sku: e.target.value })} className="input-field" maxLength={100} /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Managed Category</label><select value={newItem.menuCategoryId} onChange={e => setNewItem({ ...newItem, menuCategoryId: e.target.value })} className="input-field"><option value="">Uncategorized</option>{(managedCategories ?? []).map(category => <option key={category.id} value={category.id}>{category.name}</option>)}</select></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Price</label><input type="number" min="0" step="0.01" required value={newItem.price} onChange={e => setNewItem({ ...newItem, price: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Legacy category text (optional)</label><input value={newItem.category} onChange={e => setNewItem({ ...newItem, category: e.target.value })} className="input-field" placeholder="Existing free-text classification" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Description</label><textarea value={newItem.description} onChange={e => setNewItem({ ...newItem, description: e.target.value })} className="input-field" rows={2} /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Menu photo</label><input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={e => setNewPhoto(e.target.files?.[0] ?? null)} className="input-field" />{newPhoto && <p className="mt-1 text-xs text-gray-500">{newPhoto.name}</p>}</div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreate} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Item'}</button></div>
          </div>
        </Modal>
      )}

      {editItem && (
        <Modal onClose={() => setEditItem(null)} title="Edit Menu Item">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Name</label><input value={editForm.name} onChange={e => setEditForm({ ...editForm, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">SKU</label><input value={editForm.sku} onChange={e => setEditForm({ ...editForm, sku: e.target.value })} className="input-field" maxLength={100} /></div>
            <div className="grid grid-cols-2 gap-4">
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Managed Category</label><select value={editForm.menuCategoryId} onChange={e => setEditForm({ ...editForm, menuCategoryId: e.target.value })} className="input-field"><option value="">Uncategorized</option>{(managedCategories ?? []).map(category => <option key={category.id} value={category.id}>{category.name}</option>)}</select></div>
              <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Price</label><input type="number" min="0" step="0.01" required value={editForm.price} onChange={e => setEditForm({ ...editForm, price: e.target.value })} className="input-field" /></div>
            </div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Legacy category text (optional)</label><input value={editForm.category} onChange={e => setEditForm({ ...editForm, category: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Description</label><textarea value={editForm.description} onChange={e => setEditForm({ ...editForm, description: e.target.value })} className="input-field" rows={2} /></div>
            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Menu photo</label>
              <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={e => setEditPhoto(e.target.files?.[0] ?? null)} className="input-field" />
              {editPhoto && <p className="mt-1 text-xs text-gray-500">{editPhoto.name}</p>}
              {!editPhoto && editItem.photoUrl && <img src={editItem.photoUrl} alt={editItem.name} className="mt-2 h-24 w-32 rounded-md object-cover" />}
            </div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setEditItem(null)} className="btn-secondary">Cancel</button><button onClick={handleEdit} disabled={creating} className="btn-primary">{creating ? 'Saving...' : 'Save Changes'}</button></div>
          </div>
        </Modal>
      )}
    </div>
  );
}
