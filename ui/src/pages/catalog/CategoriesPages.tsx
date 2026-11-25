import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import { api } from '../../lib/api';
import type { InventoryCategoryDto, MenuCategoryDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { useAuth } from '../../hooks/useAuth';
import { EmptyState, ErrorBanner, LoadingSpinner, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';

type CategoryKind = 'inventory' | 'menu';
type Category = InventoryCategoryDto | MenuCategoryDto;

export function InventoryCategoriesPage() {
  return <CategoriesPage kind="inventory" />;
}

export function MenuCategoriesPage() {
  return <CategoriesPage kind="menu" />;
}

function CategoriesPage({ kind }: { kind: CategoryKind }) {
  const [venueId, setVenueId] = useState('');
  const { user } = useAuth();
  const canManage = user?.role === 'Owner' || user?.role === 'Manager';
  const { data: categories, loading, error, refresh } = useApi<Category[]>(
    () => {
      if (!venueId) return Promise.resolve([]);
      return kind === 'inventory'
        ? api.get<InventoryCategoryDto[]>('/inventory-categories', { venueId })
        : api.get<MenuCategoryDto[]>('/menu-categories', { venueId });
    },
    [kind, venueId],
    !!venueId,
  );
  const [editing, setEditing] = useState<Category | null>(null);
  const [name, setName] = useState('');
  const [displayOrder, setDisplayOrder] = useState('0');
  const [creating, setCreating] = useState(false);
  const [errorMessage, setErrorMessage] = useState('');
  const [success, setSuccess] = useState('');

  const title = kind === 'inventory' ? 'Inventory Categories' : 'Menu Categories';

  const openEdit = (category: Category) => {
    setEditing(category);
    setName(category.name);
    setDisplayOrder(String('displayOrder' in category ? category.displayOrder : 0));
    setErrorMessage('');
  };

  const create = async () => {
    const trimmed = name.trim();
    if (!venueId || !trimmed) return;
    setCreating(true);
    setErrorMessage('');
    setSuccess('');
    try {
      if (kind === 'inventory') {
        await api.post('/inventory-categories', { venueId, name: trimmed });
      } else {
        await api.post('/menu-categories', { venueId, name: trimmed, displayOrder: Number(displayOrder) || 0 });
      }
      setName('');
      setDisplayOrder('0');
      setSuccess('Category created.');
      await refresh();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Could not create category.');
    } finally {
      setCreating(false);
    }
  };

  const save = async () => {
    if (!editing || !name.trim()) return;
    setCreating(true);
    setErrorMessage('');
    setSuccess('');
    try {
      if (kind === 'inventory') {
        await api.put(`/inventory-categories/${editing.id}`, { name: name.trim() });
      } else {
        await api.put(`/menu-categories/${editing.id}`, {
          name: name.trim(),
          displayOrder: Number(displayOrder) || 0,
        });
      }
      setEditing(null);
      setSuccess('Category updated.');
      await refresh();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Could not update category.');
    } finally {
      setCreating(false);
    }
  };

  const remove = async (category: Category) => {
    const kindLabel = kind === 'menu' ? 'menu' : 'inventory';
    if (!await confirmAction(`Delete "${category.name}"? Items using this ${kindLabel} category will become uncategorized.`)) return;
    setErrorMessage('');
    setSuccess('');
    try {
      await api.delete(`/${kind}-categories/${category.id}`);
      setSuccess('Category deleted.');
      await refresh();
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Could not delete category.');
    }
  };

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">{title}</h1>
        <p className="mt-1 text-sm text-gray-500">
          Organize {kind === 'inventory' ? 'stock items' : 'menu items'} by venue.
          {kind === 'menu' && ' Menu categories can be renamed and ordered without retyping the category on each menu item.'}
        </p>
      </div>
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={setVenueId} />
      </div>
      {success && <p role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-700">{success}</p>}
      {errorMessage && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{errorMessage}</p>}

      {loading ? <LoadingSpinner message={`Loading ${title.toLowerCase()}...`} />
        : error ? <ErrorBanner error={error} onRetry={refresh} />
        : <>
      {canManage && venueId && (
        <form className="flex flex-wrap items-end gap-3 rounded-xl border border-gray-200 bg-white p-4" onSubmit={event => { event.preventDefault(); void create(); }}>
          <label className="min-w-56 flex-1 text-sm font-medium text-gray-700">
            Category name
            <input className="input-field mt-1" required maxLength={100} value={name} onChange={event => setName(event.target.value)} />
          </label>
          {kind === 'menu' && (
            <label className="w-36 text-sm font-medium text-gray-700">
              Display order
              <input className="input-field mt-1" type="number" step="1" value={displayOrder} onChange={event => setDisplayOrder(event.target.value)} />
            </label>
          )}
          <button className="btn-primary" disabled={creating || !name.trim()}><Plus size={16} className="mr-1" />Add category</button>
        </form>
      )}

      {!venueId ? <p className="text-sm text-gray-500">Select a venue to manage its categories.</p> : (categories ?? []).length === 0 ? (
        <EmptyState title={`No ${title.toLowerCase()} yet`} description="Add a category to organize this venue's items." />
      ) : (
        <div className="card divide-y divide-gray-100">
          {(categories ?? []).map(category => (
            <div key={category.id} className="flex items-center justify-between gap-4 p-4">
              <div>
                <p className="font-medium text-gray-900">{category.name}</p>
                {'displayOrder' in category && <p className="text-xs text-gray-500">Display order: {category.displayOrder}</p>}
              </div>
              {canManage && (
                <div className="flex gap-2">
                  <button type="button" className="btn-ghost text-sm" onClick={() => openEdit(category)}><Pencil size={14} className="mr-1" />Edit</button>
                  <button type="button" className="btn-ghost text-sm text-red-600" onClick={() => void remove(category)}><Trash2 size={14} className="mr-1" />Delete</button>
                </div>
              )}
            </div>
          ))}
        </div>
      )}
      </>}

      {editing && (
        <Modal onClose={() => setEditing(null)} title={`Edit ${kind === 'inventory' ? 'Inventory' : 'Menu'} Category`}>
          <div className="space-y-4">
            {errorMessage && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{errorMessage}</p>}
            <label className="block text-sm font-medium text-gray-700">
              Category name
              <input className="input-field mt-1" required maxLength={100} value={name} onChange={event => setName(event.target.value)} />
            </label>
            {kind === 'menu' && (
              <label className="block text-sm font-medium text-gray-700">
                Display order
                <input className="input-field mt-1" type="number" step="1" value={displayOrder} onChange={event => setDisplayOrder(event.target.value)} />
              </label>
            )}
            <div className="flex justify-end gap-3">
              <button type="button" className="btn-secondary" onClick={() => setEditing(null)}>Cancel</button>
              <button type="button" className="btn-primary" disabled={creating || !name.trim()} onClick={() => void save()}>{creating ? 'Saving…' : 'Save changes'}</button>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
