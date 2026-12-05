import { confirmAction, promptAction } from '../../components/shared';
import { useEffect, useMemo, useState } from 'react';
import { Clock, CheckCircle, Play, SkipForward, XCircle, Plus, Settings, Eye } from 'lucide-react';
import {
  inventoryApi,
  kitchenApi,
  menuItemsApi,
  type KitchenManualTicketDto,
  type KitchenProductionEntryDto,
  type KitchenStationDto,
  type KitchenTicketDto,
  type MenuItemDto,
} from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { useAuth } from '../../hooks/useAuth';
import { useMyPermissions } from '../../hooks/useMyPermissions';

const severityColors = { OnTime: 'border-t-green-500', Warning: 'border-t-amber-500', Late: 'border-t-red-500' };
const nextStatus: Record<string, { label: string; icon: React.ReactNode; color: string; newStatus: string }> = {
  New: { label: 'Start', icon: <Play size={14} />, color: 'btn-primary', newStatus: 'InProgress' },
  InProgress: { label: 'Ready', icon: <CheckCircle size={14} />, color: 'btn-primary', newStatus: 'Ready' },
  Ready: { label: 'Bump', icon: <SkipForward size={14} />, color: 'btn-secondary', newStatus: 'Bumped' },
};

interface ProductionIngredient {
  inventoryItemId: string;
  name: string;
  unit: string | null;
  requiredQuantity: number;
  currentStock: number | null;
  unitCost: number | null;
}

interface ProductionDish {
  menuItemId: string;
  name: string;
  ordered: number;
  pending: number;
  preparing: number;
  ready: number;
  handedOff: number;
  ingredients: Map<string, ProductionIngredient>;
}

function summarizeProduction(tickets: KitchenTicketDto[]) {
  const dishes = new Map<string, ProductionDish>();
  const ingredients = new Map<string, ProductionIngredient>();
  const orderIds = new Set<string>();
  let ordered = 0;
  let pending = 0;
  let preparing = 0;
  let ready = 0;
  let handedOff = 0;

  for (const ticket of tickets) {
    if (ticket.status === 'Voided' || ticket.orderStatus === 'Cancelled') continue;
    orderIds.add(ticket.orderId);

    for (const line of ticket.lines) {
      let dish = dishes.get(line.menuItemId);
      if (!dish) {
        dish = {
          menuItemId: line.menuItemId,
          name: line.menuItemName,
          ordered: 0,
          pending: 0,
          preparing: 0,
          ready: 0,
          handedOff: 0,
          ingredients: new Map(),
        };
        dishes.set(line.menuItemId, dish);
      }

      dish.ordered += line.quantity;
      ordered += line.quantity;
      if (ticket.status === 'New') {
        dish.pending += line.quantity;
        pending += line.quantity;
      } else if (ticket.status === 'InProgress') {
        dish.preparing += line.quantity;
        preparing += line.quantity;
      } else if (ticket.status === 'Ready') {
        dish.ready += line.quantity;
        ready += line.quantity;
      } else if (ticket.status === 'Bumped') {
        dish.handedOff += line.quantity;
        handedOff += line.quantity;
      }

      for (const recipeIngredient of line.recipeIngredients) {
        const ingredient = ingredients.get(recipeIngredient.inventoryItemId) ?? {
          ...recipeIngredient,
          requiredQuantity: 0,
        };
        ingredient.requiredQuantity += recipeIngredient.requiredQuantity;
        ingredients.set(recipeIngredient.inventoryItemId, ingredient);

        const dishIngredient = dish.ingredients.get(recipeIngredient.inventoryItemId) ?? {
          ...recipeIngredient,
          requiredQuantity: 0,
        };
        dishIngredient.requiredQuantity += recipeIngredient.requiredQuantity;
        dish.ingredients.set(recipeIngredient.inventoryItemId, dishIngredient);
      }
    }
  }

  const stockRequirements = [...ingredients.values()].sort((a, b) => a.name.localeCompare(b.name));
  const hasCompleteCosting = stockRequirements.every(ingredient => ingredient.unitCost !== null);
  const estimatedCost = hasCompleteCosting
    ? stockRequirements.reduce((total, ingredient) => total + ingredient.requiredQuantity * (ingredient.unitCost ?? 0), 0)
    : null;

  return {
    orderCount: orderIds.size,
    ordered,
    pending,
    preparing,
    ready,
    handedOff,
    dishes: [...dishes.values()].sort((a, b) => a.name.localeCompare(b.name)),
    stockRequirements,
    estimatedCost,
  };
}

function toLocalDateTimeInput(value: string) {
  const date = new Date(value);
  date.setMinutes(date.getMinutes() - date.getTimezoneOffset());
  return date.toISOString().slice(0, 16);
}

export function KitchenPage() {
  const { user } = useAuth();
  const { canAccessAction } = useMyPermissions();
  const canOperateKitchen = canAccessAction('Kitchen', 'SaveProduction', 'PUT');
  const canManageKitchen = user?.role === 'Owner' || user?.role === 'Manager'
    || user?.jobRoles.includes('KitchenManager') === true;
  const [venueId, setVenueId] = useState('');
  const [stationFilter, setStationFilter] = useState('');
  const [productionDate, setProductionDate] = useState(() => new Date().toISOString().slice(0, 10));
  const { data: tickets, loading, error: ticketsError, refreshInBackground: refreshTicketsInBackground } = useApi(
    () => kitchenApi.listTickets({
      venueId: venueId || undefined,
      stationId: stationFilter && stationFilter !== 'unrouted' ? stationFilter : undefined,
      unroutedOnly: stationFilter === 'unrouted' ? true : undefined,
      activeOnly: true,
    }),
    [venueId, stationFilter],
    !!venueId
  );
  const { data: productionTickets, loading: productionLoading, error: productionError, refresh: refreshProduction, refreshInBackground: refreshProductionInBackground } = useApi(
    () => kitchenApi.listTickets({ venueId, date: productionDate, activeOnly: false }),
    [venueId, productionDate],
    !!venueId
  );
  const { data: stations, error: stationsError, refresh: refreshStations, refreshInBackground: refreshStationsInBackground } = useApi(
    () => kitchenApi.listStations(venueId),
    [venueId],
    !!venueId
  );
  const { data: venueTimingSettings, error: timingSettingsError, refresh: refreshVenueTimingSettings, refreshInBackground: refreshVenueTimingSettingsInBackground } = useApi(
    () => kitchenApi.getTimingSettings(venueId),
    [venueId],
    !!venueId
  );
  const { data: menuItems } = useApi<MenuItemDto[]>(
    () => menuItemsApi.list({ venueId }),
    [venueId],
    !!venueId,
  );
  const { data: inventoryPage, refresh: refreshInventory, refreshInBackground: refreshInventoryInBackground } = useApi(
    () => inventoryApi.list({ venueId, page: 1, pageSize: 200 }),
    [venueId],
    !!venueId,
  );
  const { data: productionEntries, refresh: refreshProductionEntries, refreshInBackground: refreshProductionEntriesInBackground } = useApi(
    () => kitchenApi.listProduction(venueId, productionDate),
    [venueId, productionDate],
    !!venueId,
  );
  const { data: manualTickets, refresh: refreshManualTickets, refreshInBackground: refreshManualTicketsInBackground } = useApi(
    () => kitchenApi.listManualTickets(venueId),
    [venueId],
    !!venueId,
  );
  const { data: teamMessages, refresh: refreshTeamMessages, refreshInBackground: refreshTeamMessagesInBackground } = useApi(
    () => kitchenApi.listTeamMessages(venueId),
    [venueId],
    !!venueId,
  );
  const error = ticketsError || stationsError || timingSettingsError;
  const refresh = () => Promise.all([
    refreshTicketsInBackground(), refreshProductionInBackground(),
    refreshStationsInBackground(), refreshVenueTimingSettingsInBackground(),
    refreshProductionEntriesInBackground(), refreshManualTicketsInBackground(),
    refreshTeamMessagesInBackground(), refreshInventoryInBackground(),
  ]);
  const productionSummary = useMemo(
    () => summarizeProduction(productionTickets ?? []),
    [productionTickets]
  );
  useEffect(() => {
    if (!venueId) return;
    let active = true;
    let timer: number;
    const poll = async () => {
      await Promise.all([
        refreshTicketsInBackground(),
        refreshProductionInBackground(),
        refreshProductionEntriesInBackground(),
        refreshManualTicketsInBackground(),
        refreshTeamMessagesInBackground(),
        refreshInventoryInBackground(),
      ]);
      if (active) timer = window.setTimeout(() => void poll(), 10000);
    };
    timer = window.setTimeout(() => void poll(), 10000);
    return () => {
      active = false;
      window.clearTimeout(timer);
    };
  }, [venueId, refreshTicketsInBackground, refreshProductionInBackground, refreshProductionEntriesInBackground, refreshManualTicketsInBackground, refreshTeamMessagesInBackground, refreshInventoryInBackground]);
  const venueSelector = (
    <div className="flex items-center gap-4">
      <label className="text-sm font-medium text-gray-700">Venue:</label>
      <VenueSelector value={venueId} onChange={setVenueId} />
    </div>
  );

  const [showStationModal, setShowStationModal] = useState(false);
  const [stationForm, setStationForm] = useState({
    name: '', displayOrder: '1', warningThresholdMinutes: '', lateThresholdMinutes: '',
  });
  const [venueTimingForm, setVenueTimingForm] = useState({ warningThresholdMinutes: '', lateThresholdMinutes: '' });
  const [savingVenueTimingSettings, setSavingVenueTimingSettings] = useState(false);
  const [creating, setCreating] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [editStation, setEditStation] = useState<KitchenStationDto | null>(null);
  const [editStationForm, setEditStationForm] = useState({
    name: '', displayOrder: '', warningThresholdMinutes: '', lateThresholdMinutes: '',
  });
  const [showManageStations, setShowManageStations] = useState(false);
  const [detailTicket, setDetailTicket] = useState<KitchenTicketDto | null>(null);
  const [updatingTicketId, setUpdatingTicketId] = useState<string | null>(null);
  const [savingWorkflow, setSavingWorkflow] = useState(false);
  const [productionForm, setProductionForm] = useState({
    menuItemId: '', plannedQuantity: '0', cookedQuantity: '0', readyQuantity: '0',
    servedQuantity: '0', leftoverQuantity: '0', dueAt: '', notes: '',
  });
  const [editingProductionId, setEditingProductionId] = useState<string | null>(null);
  const [manualForm, setManualForm] = useState({
    menuItemId: '', title: '', quantity: '1', stationId: '', dueAt: '', instructions: '',
  });
  const [messageContext, setMessageContext] = useState('general');
  const [messageDraft, setMessageDraft] = useState('');
  const [stockForm, setStockForm] = useState({
    inventoryItemId: '', movementType: 'Wasted' as 'Wasted' | 'Adjusted', quantity: '', notes: '',
  });
  const inventoryItems = inventoryPage?.items ?? [];

  useEffect(() => {
    if (!venueTimingSettings) return;
    setVenueTimingForm({
      warningThresholdMinutes: String(venueTimingSettings.warningThresholdMinutes),
      lateThresholdMinutes: String(venueTimingSettings.lateThresholdMinutes),
    });
  }, [venueTimingSettings]);

  const handleSaveVenueTimingSettings = async () => {
    const warningThresholdMinutes = Number(venueTimingForm.warningThresholdMinutes);
    const lateThresholdMinutes = Number(venueTimingForm.lateThresholdMinutes);
    if (!Number.isInteger(warningThresholdMinutes) || warningThresholdMinutes < 0
      || !Number.isInteger(lateThresholdMinutes) || lateThresholdMinutes <= warningThresholdMinutes) {
      setFormError('Enter whole-minute thresholds; late must be greater than warning.');
      return;
    }

    setSavingVenueTimingSettings(true);
    setFormError(null);
    try {
      await kitchenApi.updateTimingSettings(venueId, { warningThresholdMinutes, lateThresholdMinutes });
      await refreshVenueTimingSettings();
      await refreshTicketsInBackground();
      setSuccessMsg('Unrouted ticket thresholds saved.');
      setTimeout(() => setSuccessMsg(null), 3000);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save kitchen timing settings.');
    } finally {
      setSavingVenueTimingSettings(false);
    }
  };

  const handleStatusChange = async (ticket: KitchenTicketDto) => {
    const next = nextStatus[ticket.status];
    if (!next) return;
    setUpdatingTicketId(ticket.id);
    setFormError(null);
    try {
      await kitchenApi.updateTicketStatus(ticket.id, next.newStatus);
      setSuccessMsg(`Order #${ticket.orderNumber} moved to ${next.label.toLowerCase()}.`);
      setTimeout(() => setSuccessMsg(null), 3000);
      await refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update ticket status.');
    } finally {
      setUpdatingTicketId(null);
    }
  };

  const handleVoidTicket = async (ticket: KitchenTicketDto) => {
    const reason = await promptAction(`Add a reason for voiding kitchen ticket #${ticket.orderNumber}.`, { title: 'Void kitchen ticket', confirmLabel: 'Void ticket', placeholder: 'Reason for voiding', required: true });
    if (reason === null) return;
    const trimmed = reason.trim();
    if (!trimmed) {
      setFormError('A void reason is required.');
      return;
    }
    setFormError(null);
    try {
      await kitchenApi.voidTicket(ticket.id, trimmed);
      setSuccessMsg('Ticket voided');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to void ticket');
    }
  };

  const handleCreateStation = async () => {
    if (!stationForm.name.trim() || !venueId) return;
    setCreating(true);
    setFormError(null);
    try {
      const warningThresholdMinutes = Number(stationForm.warningThresholdMinutes);
      const lateThresholdMinutes = Number(stationForm.lateThresholdMinutes);
      if (!Number.isInteger(warningThresholdMinutes) || warningThresholdMinutes < 0
        || !Number.isInteger(lateThresholdMinutes) || lateThresholdMinutes <= warningThresholdMinutes) {
        setFormError('Enter whole-minute thresholds; late must be greater than warning.');
        return;
      }
      await kitchenApi.createStation({
        venueId,
        name: stationForm.name,
        displayOrder: parseInt(stationForm.displayOrder) || 1,
        warningThresholdMinutes,
        lateThresholdMinutes,
      });
      setShowStationModal(false);
      setStationForm({
        name: '',
        displayOrder: '1',
        warningThresholdMinutes: venueTimingSettings ? String(venueTimingSettings.warningThresholdMinutes) : '',
        lateThresholdMinutes: venueTimingSettings ? String(venueTimingSettings.lateThresholdMinutes) : '',
      });
      setSuccessMsg('Station created');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create station');
    } finally {
      setCreating(false);
    }
  };

  const handleEditStation = async () => {
    if (!editStation || !editStationForm.name.trim()) return;
    const warningThresholdMinutes = Number(editStationForm.warningThresholdMinutes);
    const lateThresholdMinutes = Number(editStationForm.lateThresholdMinutes);
    if (!Number.isInteger(warningThresholdMinutes) || warningThresholdMinutes < 0
      || !Number.isInteger(lateThresholdMinutes) || lateThresholdMinutes <= warningThresholdMinutes) {
      setFormError('Enter whole-minute thresholds; late must be greater than warning.');
      return;
    }
    setCreating(true);
    setFormError(null);
    try {
      await kitchenApi.updateStation(editStation.id, {
        name: editStationForm.name,
        displayOrder: parseInt(editStationForm.displayOrder) || 1,
        warningThresholdMinutes,
        lateThresholdMinutes,
      });
      setEditStation(null);
      setSuccessMsg('Station updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update station');
    } finally {
      setCreating(false);
    }
  };

  const handleDeactivateStation = async (station: KitchenStationDto) => {
    if (!await confirmAction(`Deactivate station "${station.name}"?`)) return;
    try {
      await kitchenApi.deactivateStation(station.id);
      setSuccessMsg('Station deactivated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to deactivate station');
    }
  };

  const handleMoveStation = async (stationId: string, direction: 'up' | 'down') => {
    const ordered = [...(stations ?? [])].sort((a, b) => a.displayOrder - b.displayOrder || a.name.localeCompare(b.name));
    const index = ordered.findIndex(s => s.id === stationId);
    const targetIndex = direction === 'up' ? index - 1 : index + 1;
    if (index < 0 || targetIndex < 0 || targetIndex >= ordered.length) return;
    const swapped = [...ordered];
    const [moved] = swapped.splice(index, 1);
    if (!moved) return;
    swapped.splice(targetIndex, 0, moved);
    try {
      await kitchenApi.reorderStations(swapped.map(s => s.id));
      setSuccessMsg('Station order updated');
      setTimeout(() => setSuccessMsg(null), 3000);
      refreshStations();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to reorder stations');
    }
  };

  const handleSaveProduction = async () => {
    const quantities = [
      productionForm.plannedQuantity,
      productionForm.cookedQuantity,
      productionForm.readyQuantity,
      productionForm.servedQuantity,
      productionForm.leftoverQuantity,
    ].map(Number);
    if (!productionForm.menuItemId || quantities.some(value => !Number.isInteger(value) || value < 0)) {
      setFormError('Choose a dish and enter whole, nonnegative production quantities.');
      return;
    }
    if (quantities[2]! + quantities[3]! + quantities[4]! > quantities[1]!) {
      setFormError('Ready, served, and leftover quantities cannot exceed the cooked quantity.');
      return;
    }

    setSavingWorkflow(true);
    setFormError(null);
    try {
      await kitchenApi.saveProduction({
        venueId,
        productionDate,
        menuItemId: productionForm.menuItemId,
        plannedQuantity: quantities[0]!,
        cookedQuantity: quantities[1]!,
        readyQuantity: quantities[2]!,
        servedQuantity: quantities[3]!,
        leftoverQuantity: quantities[4]!,
        dueAt: productionForm.dueAt ? new Date(productionForm.dueAt).toISOString() : undefined,
        notes: productionForm.notes.trim() || undefined,
      });
      setProductionForm({
        menuItemId: '', plannedQuantity: '0', cookedQuantity: '0', readyQuantity: '0',
        servedQuantity: '0', leftoverQuantity: '0', dueAt: '', notes: '',
      });
      setEditingProductionId(null);
      setSuccessMsg('Production plan and actuals saved.');
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshProductionEntries();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to save production entry.');
    } finally {
      setSavingWorkflow(false);
    }
  };

  const editProduction = (entry: KitchenProductionEntryDto) => {
    setEditingProductionId(entry.id);
    setProductionForm({
      menuItemId: entry.menuItemId,
      plannedQuantity: String(entry.plannedQuantity),
      cookedQuantity: String(entry.cookedQuantity),
      readyQuantity: String(entry.readyQuantity),
      servedQuantity: String(entry.servedQuantity),
      leftoverQuantity: String(entry.leftoverQuantity),
      dueAt: entry.dueAt ? toLocalDateTimeInput(entry.dueAt) : '',
      notes: entry.notes ?? '',
    });
  };

  const handleCreateManualTicket = async () => {
    const quantity = Number(manualForm.quantity);
    const menuItem = (menuItems ?? []).find(item => item.id === manualForm.menuItemId);
    const title = manualForm.title.trim() || menuItem?.name || '';
    if (!title || !Number.isInteger(quantity) || quantity <= 0) {
      setFormError('Enter a ticket title or choose a dish, and provide a positive whole quantity.');
      return;
    }
    setSavingWorkflow(true);
    setFormError(null);
    try {
      await kitchenApi.createManualTicket({
        venueId,
        stationId: manualForm.stationId || undefined,
        menuItemId: manualForm.menuItemId || undefined,
        title,
        quantity,
        dueAt: manualForm.dueAt ? new Date(manualForm.dueAt).toISOString() : undefined,
        instructions: manualForm.instructions.trim() || undefined,
      });
      setManualForm({ menuItemId: '', title: '', quantity: '1', stationId: '', dueAt: '', instructions: '' });
      setSuccessMsg('Manual kitchen ticket added.');
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshManualTickets();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to create kitchen ticket.');
    } finally {
      setSavingWorkflow(false);
    }
  };

  const handleManualTicketStatus = async (ticket: KitchenManualTicketDto, newStatus: string) => {
    let reason: string | undefined;
    if (newStatus === 'Voided') {
      const answer = await promptAction(`Why is "${ticket.title}" being removed from the kitchen queue?`, {
        title: 'Void manual ticket', confirmLabel: 'Void ticket', placeholder: 'Reason', required: true,
      });
      if (answer === null) return;
      reason = answer.trim();
    }
    setSavingWorkflow(true);
    setFormError(null);
    try {
      await kitchenApi.updateManualTicketStatus(ticket.id, newStatus, reason);
      setSuccessMsg(`"${ticket.title}" moved to ${newStatus.toLowerCase()}.`);
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshManualTickets();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update manual ticket.');
    } finally {
      setSavingWorkflow(false);
    }
  };

  const handleSendTeamMessage = async () => {
    const message = messageDraft.trim();
    if (!message) {
      setFormError('Write a message before sending.');
      return;
    }
    const [contextType, contextId] = messageContext.split(':');
    setSavingWorkflow(true);
    setFormError(null);
    try {
      await kitchenApi.createTeamMessage({
        venueId,
        ticketId: contextType === 'ticket' ? contextId : undefined,
        manualTicketId: contextType === 'manual' ? contextId : undefined,
        message,
      });
      setMessageDraft('');
      setSuccessMsg('Team update sent.');
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshTeamMessages();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to send team update.');
    } finally {
      setSavingWorkflow(false);
    }
  };

  const handleKitchenStockAdjustment = async () => {
    const enteredQuantity = Number(stockForm.quantity);
    if (!stockForm.inventoryItemId || !Number.isFinite(enteredQuantity) || enteredQuantity === 0 || !stockForm.notes.trim()) {
      setFormError('Choose an ingredient, enter a nonzero quantity, and provide a reason.');
      return;
    }
    const quantityDelta = stockForm.movementType === 'Wasted' ? -Math.abs(enteredQuantity) : enteredQuantity;
    setSavingWorkflow(true);
    setFormError(null);
    try {
      await kitchenApi.adjustInventory(
        stockForm.inventoryItemId, stockForm.movementType, quantityDelta, stockForm.notes.trim(),
      );
      setStockForm({ ...stockForm, quantity: '', notes: '' });
      setSuccessMsg('Ingredient stock updated and ledger entry recorded.');
      setTimeout(() => setSuccessMsg(null), 3000);
      await refreshInventory();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update ingredient stock.');
    } finally {
      setSavingWorkflow(false);
    }
  };

  const formatElapsed = (seconds: number) => {
    const m = Math.floor(seconds / 60);
    const s = seconds % 60;
    return `${m}:${s.toString().padStart(2, '0')}`;
  };

  if (!venueId) return <div className="space-y-6">{venueSelector}</div>;
  if (loading && tickets === null) return <div className="space-y-6">{venueSelector}<LoadingSpinner message="Loading kitchen display..." /></div>;
  if (error && tickets === null) return <div className="space-y-6">{venueSelector}<ErrorBanner error={error} onRetry={refresh} /></div>;

  const activeTickets = (tickets ?? []).filter(t => t.status !== 'Bumped' && t.status !== 'Voided');
  const allStations = stations ?? [];

  return (
    <div className="space-y-6">
      {venueSelector}

      {error && <ErrorBanner error={error} onRetry={refresh} />}
      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      {/* Station management */}
      {venueId && (
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <Settings size={16} className="text-gray-500" />
            <span className="text-sm font-medium text-gray-700">Stations ({allStations.length})</span>
            <div className="flex gap-1 ml-2">
              {allStations.map(s => (
                <span key={s.id} className="badge bg-gray-100 text-gray-700">{s.name}</span>
              ))}
            </div>
          </div>
          {canManageKitchen && <div className="flex gap-2">
            <button onClick={() => setShowManageStations(!showManageStations)} className="btn-ghost text-xs py-1.5">Manage Stations</button>
            <button onClick={() => {
              setStationForm({
                name: '',
                displayOrder: String(allStations.length + 1),
                warningThresholdMinutes: venueTimingSettings ? String(venueTimingSettings.warningThresholdMinutes) : '',
                lateThresholdMinutes: venueTimingSettings ? String(venueTimingSettings.lateThresholdMinutes) : '',
              });
              setShowStationModal(true);
              setFormError(null);
            }} className="btn-secondary text-xs py-1.5"><Plus size={12} className="mr-1" /> Add Station</button>
          </div>}
        </div>
      )}

      {canManageKitchen && showManageStations && (
        <div className="card overflow-hidden">
          {allStations.length === 0 ? (
            <p className="p-6 text-sm text-gray-500">No kitchen stations have been configured for this venue.</p>
          ) : (
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Station</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Order</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Warning / late (min)</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {allStations.map(s => (
                <tr key={s.id} className="hover:bg-gray-50">
                  <td className="px-6 py-3 font-medium text-sm">{s.name}</td>
                  <td className="px-6 py-3 text-sm text-gray-600">{s.displayOrder}</td>
                  <td className="px-6 py-3 text-sm text-gray-600">{s.warningThresholdMinutes} / {s.lateThresholdMinutes}</td>
                  <td className="px-6 py-3 flex gap-1 justify-end">
                    <button onClick={() => void handleMoveStation(s.id, 'up')} className="btn-ghost text-xs py-1" disabled={allStations[0]?.id === s.id}>Up</button>
                    <button onClick={() => void handleMoveStation(s.id, 'down')} className="btn-ghost text-xs py-1" disabled={allStations[allStations.length - 1]?.id === s.id}>Down</button>
                    <button onClick={() => {
                      setEditStation(s);
                      setEditStationForm({
                        name: s.name,
                        displayOrder: String(s.displayOrder),
                        warningThresholdMinutes: String(s.warningThresholdMinutes),
                        lateThresholdMinutes: String(s.lateThresholdMinutes),
                      });
                      setFormError(null);
                    }} className="btn-ghost text-xs py-1">Edit</button>
                    <button onClick={() => handleDeactivateStation(s)} className="btn-ghost text-xs py-1 text-red-600">Deactivate</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          )}
          <div className="border-t border-gray-200 p-6">
            <div className="mb-4">
              <h3 className="text-sm font-semibold text-gray-900">Unrouted ticket thresholds</h3>
              <p className="mt-1 text-sm text-gray-500">Used when an order item has no kitchen station assigned.</p>
            </div>
            <div className="flex flex-wrap items-end gap-4">
              <label className="block text-sm font-medium text-gray-700">
                Warning after (minutes)
                <input type="number" min={0} step={1} required value={venueTimingForm.warningThresholdMinutes}
                  onChange={e => setVenueTimingForm({ ...venueTimingForm, warningThresholdMinutes: e.target.value })}
                  className="input-field mt-1" />
              </label>
              <label className="block text-sm font-medium text-gray-700">
                Late after (minutes)
                <input type="number" min={1} step={1} required value={venueTimingForm.lateThresholdMinutes}
                  onChange={e => setVenueTimingForm({ ...venueTimingForm, lateThresholdMinutes: e.target.value })}
                  className="input-field mt-1" />
              </label>
              <button onClick={() => void handleSaveVenueTimingSettings()} className="btn-primary"
                disabled={savingVenueTimingSettings}>
                {savingVenueTimingSettings ? 'Saving...' : 'Save thresholds'}
              </button>
            </div>
          </div>
        </div>
      )}

      <section className="space-y-4">
        <div className="flex flex-wrap items-end justify-between gap-3">
          <div>
            <h2 className="text-xl font-semibold text-gray-900">Daily production plan</h2>
            <p className="text-sm text-gray-500">Confirmed kitchen demand, dish progress, and recipe-based ingredient estimates.</p>
          </div>
          <label className="text-sm font-medium text-gray-700">
            Production date (UTC)
            <input
              type="date"
              value={productionDate}
              onChange={event => setProductionDate(event.target.value)}
              className="input-field mt-1 block"
            />
          </label>
        </div>

        {productionError && <ErrorBanner error={productionError} onRetry={refreshProduction} />}
        {productionLoading ? (
          <LoadingSpinner message="Loading production plan..." />
        ) : (
          <>
            <dl className="grid grid-cols-2 gap-4 border-y border-gray-200 py-4 sm:grid-cols-6">
              <div><dt className="text-sm text-gray-500">Orders in kitchen</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.orderCount}</dd></div>
              <div><dt className="text-sm text-gray-500">Dishes ordered</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.ordered}</dd></div>
              <div><dt className="text-sm text-gray-500">Queued</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.pending}</dd></div>
              <div><dt className="text-sm text-gray-500">Preparing</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.preparing}</dd></div>
              <div><dt className="text-sm text-gray-500">Ready to serve / deliver</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.ready}</dd></div>
              <div><dt className="text-sm text-gray-500">Handed off</dt><dd className="text-2xl font-semibold tabular-nums">{productionSummary.handedOff}</dd></div>
            </dl>

            {productionSummary.dishes.length === 0 ? (
              <p className="rounded-lg border border-dashed border-gray-300 p-6 text-center text-sm text-gray-500">
                No kitchen tickets were fired for this production date.
              </p>
            ) : (
              <>
                <div className="overflow-x-auto rounded-lg border border-gray-200">
                  <table className="w-full min-w-[800px] text-sm">
                    <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500">
                      <tr>
                        <th className="px-4 py-3">Dish</th>
                        <th className="px-4 py-3 text-right">Ordered</th>
                        <th className="px-4 py-3 text-right">Queued</th>
                        <th className="px-4 py-3 text-right">Preparing</th>
                        <th className="px-4 py-3 text-right">Ready</th>
                        <th className="px-4 py-3 text-right">Handed off</th>
                        <th className="px-4 py-3">Recipe</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-gray-100">
                      {productionSummary.dishes.map(dish => (
                        <tr key={dish.menuItemId}>
                          <td className="px-4 py-3 font-medium text-gray-900">{dish.name}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{dish.ordered}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{dish.pending}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{dish.preparing}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{dish.ready}</td>
                          <td className="px-4 py-3 text-right tabular-nums">{dish.handedOff}</td>
                          <td className="px-4 py-3">
                            {dish.ingredients.size === 0 ? (
                              <span className="text-gray-500">No recipe recorded</span>
                            ) : (
                              <details>
                                <summary className="cursor-pointer font-medium text-brand-700">Ingredients</summary>
                                <ul className="mt-2 space-y-1 text-xs text-gray-600">
                                  {[...dish.ingredients.values()].map(ingredient => (
                                    <li key={ingredient.inventoryItemId}>
                                      {ingredient.name}: {ingredient.requiredQuantity.toLocaleString(undefined, { maximumFractionDigits: 3 })} {ingredient.unit ?? ''}
                                    </li>
                                  ))}
                                </ul>
                              </details>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>

                {productionSummary.stockRequirements.length > 0 && (
                  <div className="space-y-2">
                    <div className="flex flex-wrap items-baseline justify-between gap-2">
                      <h3 className="font-semibold text-gray-900">Ingredient demand and budget estimate</h3>
                      <p className="text-sm text-gray-600">
                        Estimated ingredient cost: {productionSummary.estimatedCost === null
                          ? 'incomplete - add unit costs to inventory items'
                          : productionSummary.estimatedCost.toFixed(2)}
                      </p>
                    </div>
                    <div className="overflow-x-auto rounded-lg border border-gray-200">
                      <table className="w-full min-w-[560px] text-sm">
                        <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500">
                          <tr>
                            <th className="px-4 py-3">Ingredient</th>
                            <th className="px-4 py-3 text-right">Required today</th>
                            <th className="px-4 py-3 text-right">On hand now</th>
                            <th className="px-4 py-3 text-right">Estimated cost</th>
                          </tr>
                        </thead>
                        <tbody className="divide-y divide-gray-100">
                          {productionSummary.stockRequirements.map(ingredient => (
                            <tr key={ingredient.inventoryItemId}>
                              <td className="px-4 py-3 font-medium">{ingredient.name}</td>
                              <td className="px-4 py-3 text-right tabular-nums">
                                {ingredient.requiredQuantity.toLocaleString(undefined, { maximumFractionDigits: 3 })} {ingredient.unit ?? ''}
                              </td>
                              <td className="px-4 py-3 text-right tabular-nums">
                                {ingredient.currentStock === null
                                  ? 'Unavailable'
                                  : `${ingredient.currentStock.toLocaleString(undefined, { maximumFractionDigits: 3 })} ${ingredient.unit ?? ''}`}
                              </td>
                              <td className="px-4 py-3 text-right tabular-nums">
                                {ingredient.unitCost === null
                                  ? 'Not costed'
                                  : (ingredient.requiredQuantity * ingredient.unitCost).toFixed(2)}
                              </td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                    <p className="text-xs text-gray-500">
                      Recipe quantities use the snapshot captured with each order. Stock is deducted when the order is placed; this plan is informational and does not deduct it again. Cost uses current inventory unit costs.
                    </p>
                  </div>
                )}
              </>
            )}
          </>
        )}
      </section>

      <section className="space-y-4 border-t border-gray-200 pt-5">
        <div>
          <h2 className="text-xl font-semibold text-gray-900">Kitchen prep entry</h2>
          <p className="text-sm text-gray-500">Set the dish target and keep cooked, ready, served, and leftover quantities current.</p>
        </div>
        {canOperateKitchen ? (
          <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-4">
            <label className="text-sm font-medium text-gray-700">
              Dish
              <select value={productionForm.menuItemId} onChange={event => setProductionForm({ ...productionForm, menuItemId: event.target.value })} className="input-field mt-1" disabled={!!editingProductionId}>
                <option value="">Choose a dish</option>
                {(menuItems ?? []).map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
              </select>
            </label>
            {([
              ['plannedQuantity', 'Planned'],
              ['cookedQuantity', 'Cooked'],
              ['readyQuantity', 'Ready'],
              ['servedQuantity', 'Served'],
              ['leftoverQuantity', 'Leftover'],
            ] as const).map(([field, label]) => (
              <label key={field} className="text-sm font-medium text-gray-700">
                {label}
                <input type="number" min="0" step="1" value={productionForm[field]} onChange={event => setProductionForm({ ...productionForm, [field]: event.target.value })} className="input-field mt-1" />
              </label>
            ))}
            <label className="text-sm font-medium text-gray-700">
              Prep due
              <input type="datetime-local" value={productionForm.dueAt} onChange={event => setProductionForm({ ...productionForm, dueAt: event.target.value })} className="input-field mt-1" />
            </label>
            <label className="text-sm font-medium text-gray-700 md:col-span-2">
              Prep notes
              <input value={productionForm.notes} onChange={event => setProductionForm({ ...productionForm, notes: event.target.value })} maxLength={2000} className="input-field mt-1" placeholder="Batch prep, dietary notes, or handoff details" />
            </label>
            <div className="flex items-end gap-2">
              <button onClick={() => void handleSaveProduction()} disabled={savingWorkflow} className="btn-primary">
                {savingWorkflow ? 'Saving...' : editingProductionId ? 'Update entry' : 'Save entry'}
              </button>
              {editingProductionId && <button onClick={() => { setEditingProductionId(null); setProductionForm({ menuItemId: '', plannedQuantity: '0', cookedQuantity: '0', readyQuantity: '0', servedQuantity: '0', leftoverQuantity: '0', dueAt: '', notes: '' }); }} className="btn-secondary">Cancel edit</button>}
            </div>
          </div>
        ) : <p className="text-sm text-gray-500">Your role can view production entries but cannot edit them.</p>}

        {(productionEntries ?? []).length > 0 && (
          <div className="overflow-x-auto rounded-lg border border-gray-200">
            <table className="w-full min-w-[760px] text-sm">
              <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500">
                <tr>
                  <th className="px-4 py-3">Dish</th><th className="px-4 py-3 text-right">Planned</th>
                  <th className="px-4 py-3 text-right">Cooked</th><th className="px-4 py-3 text-right">Ready</th>
                  <th className="px-4 py-3 text-right">Served</th><th className="px-4 py-3 text-right">Leftover</th>
                  <th className="px-4 py-3">Due / notes</th><th className="px-4 py-3"></th>
                </tr>
              </thead>
              <tbody className="divide-y divide-gray-100">
                {productionEntries!.map(entry => (
                  <tr key={entry.id}>
                    <td className="px-4 py-3 font-medium">{entry.menuItemName}</td>
                    <td className="px-4 py-3 text-right tabular-nums">{entry.plannedQuantity}</td>
                    <td className="px-4 py-3 text-right tabular-nums">{entry.cookedQuantity}</td>
                    <td className="px-4 py-3 text-right tabular-nums">{entry.readyQuantity}</td>
                    <td className="px-4 py-3 text-right tabular-nums">{entry.servedQuantity}</td>
                    <td className="px-4 py-3 text-right tabular-nums">{entry.leftoverQuantity}</td>
                    <td className="px-4 py-3 text-xs text-gray-600">{entry.dueAt ? new Date(entry.dueAt).toLocaleString() : '—'}{entry.notes && <span className="block">{entry.notes}</span>}</td>
                    <td className="px-4 py-3 text-right">{canOperateKitchen && <button onClick={() => editProduction(entry)} className="btn-ghost text-xs">Edit</button>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="space-y-4 border-t border-gray-200 pt-5">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="text-xl font-semibold text-gray-900">Manual kitchen tickets</h2>
            <p className="text-sm text-gray-500">Create prep work not tied to an order and track it through handoff.</p>
          </div>
          {canOperateKitchen && <details className="w-full rounded-lg border border-gray-200 p-4 sm:w-auto">
            <summary className="cursor-pointer font-medium text-brand-700">Add prep ticket</summary>
            <div className="mt-4 grid gap-3 sm:grid-cols-2">
              <label className="text-sm font-medium text-gray-700">Dish (optional)
                <select value={manualForm.menuItemId} onChange={event => {
                  const menuItemId = event.target.value;
                  const selected = (menuItems ?? []).find(item => item.id === menuItemId);
                  setManualForm({ ...manualForm, menuItemId, title: manualForm.title || selected?.name || '' });
                }} className="input-field mt-1">
                  <option value="">Other prep task</option>
                  {(menuItems ?? []).map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">Ticket title
                <input value={manualForm.title} onChange={event => setManualForm({ ...manualForm, title: event.target.value })} maxLength={200} className="input-field mt-1" placeholder="e.g. Staff meal or catering batch" />
              </label>
              <label className="text-sm font-medium text-gray-700">Quantity
                <input type="number" min="1" step="1" value={manualForm.quantity} onChange={event => setManualForm({ ...manualForm, quantity: event.target.value })} className="input-field mt-1" />
              </label>
              <label className="text-sm font-medium text-gray-700">Station
                <select value={manualForm.stationId} onChange={event => setManualForm({ ...manualForm, stationId: event.target.value })} className="input-field mt-1">
                  <option value="">Unassigned</option>{allStations.map(station => <option key={station.id} value={station.id}>{station.name}</option>)}
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">Due
                <input type="datetime-local" value={manualForm.dueAt} onChange={event => setManualForm({ ...manualForm, dueAt: event.target.value })} className="input-field mt-1" />
              </label>
              <label className="text-sm font-medium text-gray-700">Instructions
                <input value={manualForm.instructions} onChange={event => setManualForm({ ...manualForm, instructions: event.target.value })} maxLength={2000} className="input-field mt-1" placeholder="Special prep or handoff instructions" />
              </label>
              <button onClick={() => void handleCreateManualTicket()} disabled={savingWorkflow} className="btn-primary sm:col-span-2">{savingWorkflow ? 'Adding...' : 'Add ticket'}</button>
            </div>
          </details>}
        </div>
        {(manualTickets ?? []).length === 0 ? (
          <p className="rounded-lg border border-dashed border-gray-300 p-4 text-sm text-gray-500">No manual prep tickets.</p>
        ) : (
          <div className="divide-y divide-gray-200 border-y border-gray-200">
            {manualTickets!.map(ticket => {
              const next = nextStatus[ticket.status];
              return (
                <div key={ticket.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                  <div>
                    <p className="font-medium text-gray-900">{ticket.quantity}× {ticket.title} <span className="text-xs font-normal text-gray-500">· {ticket.stationName ?? 'Unassigned'} · {ticket.status}</span></p>
                    {ticket.instructions && <p className="text-sm text-gray-600">{ticket.instructions}</p>}
                    {ticket.dueAt && <p className="text-xs text-gray-500">Due {new Date(ticket.dueAt).toLocaleString()}</p>}
                  </div>
                  <div className="flex gap-2">
                    {canOperateKitchen && next && <button onClick={() => void handleManualTicketStatus(ticket, next.newStatus)} disabled={savingWorkflow} className="btn-secondary text-sm">{next.label}</button>}
                    {canOperateKitchen && !['Bumped', 'Voided'].includes(ticket.status) && <button onClick={() => void handleManualTicketStatus(ticket, 'Voided')} disabled={savingWorkflow} className="btn-ghost text-sm text-red-600">Void</button>}
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </section>

      <section className="grid gap-6 border-t border-gray-200 pt-5 lg:grid-cols-2">
        <div className="space-y-3">
          <div>
            <h2 className="text-xl font-semibold text-gray-900">Team handoff</h2>
            <p className="text-sm text-gray-500">Post shared updates against an order ticket, manual prep ticket, or the venue.</p>
          </div>
          {canOperateKitchen && <div className="space-y-2">
            <select value={messageContext} onChange={event => setMessageContext(event.target.value)} className="input-field">
              <option value="general">Venue-wide update</option>
              {activeTickets.map(ticket => <option key={ticket.id} value={`ticket:${ticket.id}`}>Order #{ticket.orderNumber} · {ticket.stationName ?? 'Unassigned'}</option>)}
              {(manualTickets ?? []).filter(ticket => !['Bumped', 'Voided'].includes(ticket.status)).map(ticket => <option key={ticket.id} value={`manual:${ticket.id}`}>Prep · {ticket.title}</option>)}
            </select>
            <div className="flex gap-2">
              <input value={messageDraft} onChange={event => setMessageDraft(event.target.value)} maxLength={2000} className="input-field" placeholder="Allergy, timing, substitution, or handoff update" />
              <button onClick={() => void handleSendTeamMessage()} disabled={savingWorkflow || !messageDraft.trim()} className="btn-primary">{savingWorkflow ? 'Sending...' : 'Send'}</button>
            </div>
          </div>}
          {(teamMessages ?? []).length === 0 ? <p className="text-sm text-gray-500">No team updates yet.</p> : (
            <div className="max-h-72 space-y-3 overflow-y-auto border-y border-gray-200 py-3">
              {teamMessages!.map(message => (
                <article key={message.id} className="text-sm">
                  <div className="flex justify-between gap-3"><strong>{message.authorName}</strong><time className="text-xs text-gray-500">{new Date(message.createdAt).toLocaleTimeString()}</time></div>
                  <p className="text-gray-700">{message.message}</p>
                  {(message.orderNumber || message.manualTicketId) && <p className="text-xs text-gray-500">{message.orderNumber ? `Order #${message.orderNumber}` : 'Manual prep ticket'}</p>}
                </article>
              ))}
            </div>
          )}
        </div>

        <div className="space-y-3">
          <div>
            <h2 className="text-xl font-semibold text-gray-900">Ingredient adjustments</h2>
            <p className="text-sm text-gray-500">Record kitchen waste or a signed stock-count correction with a reason.</p>
          </div>
          {canOperateKitchen ? (
            <div className="grid gap-3 sm:grid-cols-2">
              <label className="text-sm font-medium text-gray-700 sm:col-span-2">Ingredient
                <select value={stockForm.inventoryItemId} onChange={event => setStockForm({ ...stockForm, inventoryItemId: event.target.value })} className="input-field mt-1">
                  <option value="">Choose inventory item</option>
                  {inventoryItems.map(item => <option key={item.id} value={item.id}>{item.name} · {item.currentQuantity} {item.unit}</option>)}
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">Entry type
                <select value={stockForm.movementType} onChange={event => setStockForm({ ...stockForm, movementType: event.target.value as 'Wasted' | 'Adjusted' })} className="input-field mt-1">
                  <option value="Wasted">Waste (reduces stock)</option><option value="Adjusted">Stock correction (signed)</option>
                </select>
              </label>
              <label className="text-sm font-medium text-gray-700">Quantity {stockForm.movementType === 'Wasted' ? 'wasted' : 'change'}
                <input type="number" step="0.001" value={stockForm.quantity} onChange={event => setStockForm({ ...stockForm, quantity: event.target.value })} className="input-field mt-1" placeholder={stockForm.movementType === 'Wasted' ? 'Enter a positive amount' : 'Use a negative value to reduce'} />
              </label>
              <label className="text-sm font-medium text-gray-700 sm:col-span-2">Reason
                <input value={stockForm.notes} onChange={event => setStockForm({ ...stockForm, notes: event.target.value })} maxLength={500} className="input-field mt-1" placeholder="e.g. Burnt batch, breakage, or verified recount" />
              </label>
              <button onClick={() => void handleKitchenStockAdjustment()} disabled={savingWorkflow} className="btn-primary sm:col-span-2">{savingWorkflow ? 'Recording...' : 'Record stock movement'}</button>
            </div>
          ) : <p className="text-sm text-gray-500">Your role cannot adjust ingredient stock.</p>}
        </div>
      </section>

      <div className="flex items-center justify-between">
        <div className="flex items-center gap-4">
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-green-500" /><span className="text-gray-600">On Time</span></div>
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-amber-500" /><span className="text-gray-600">Warning (configured threshold)</span></div>
          <div className="flex items-center gap-2 text-sm"><div className="w-3 h-3 rounded-full bg-red-500" /><span className="text-gray-600">Late (configured threshold)</span></div>
        </div>
        <div className="flex items-center gap-3">
          <label className="text-sm text-gray-600">
            Station
            <select value={stationFilter} onChange={event => setStationFilter(event.target.value)} className="input-field ml-2 py-1.5">
              <option value="">All stations</option>
              <option value="unrouted">Unassigned</option>
              {allStations.map(station => <option key={station.id} value={station.id}>{station.name}</option>)}
            </select>
          </label>
          <div className="text-sm text-gray-500">{activeTickets.length} active tickets</div>
        </div>
      </div>

      {activeTickets.length === 0 ? (
        <EmptyState title="No active tickets" description="Tickets will appear here when orders are confirmed" />
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
          {activeTickets.map(ticket => (
            <div key={ticket.id} className={`card border-t-4 ${severityColors[ticket.ageSeverity]} p-4`}>
              <div className="flex items-center justify-between mb-3">
                <span className="text-lg font-bold text-gray-900">#{ticket.orderNumber}</span>
                <div className={`flex items-center gap-1 text-sm font-mono ${ticket.ageSeverity === 'Late' ? 'text-red-600' : ticket.ageSeverity === 'Warning' ? 'text-amber-600' : 'text-gray-600'}`}>
                  <Clock size={14} />{formatElapsed(ticket.elapsedSeconds)}
                </div>
              </div>
              <p className="mb-3 text-xs text-gray-500">
                {ticket.stationName ?? 'Unassigned station'} · {ticket.fulfillmentType} · Order {ticket.orderStatus}
                {ticket.deliveryStatus && ` · Delivery ${ticket.deliveryStatus}`}
              </p>
              <div className="space-y-2 mb-4">
                {ticket.lines.map((line, i) => (
                  <div key={i} className="flex items-start gap-2">
                    <span className="bg-gray-100 text-gray-700 text-xs font-bold px-1.5 py-0.5 rounded-sm">{line.quantity}x</span>
                    <div>
                      <p className="text-sm font-medium text-gray-900">{line.menuItemName}</p>
                      {line.notes && <p className="text-xs text-amber-600 italic">{line.notes}</p>}
                    </div>
                  </div>
                ))}
              </div>
              <div className="flex gap-2">
                {nextStatus[ticket.status] && (
                  <button
                    onClick={() => handleStatusChange(ticket)}
                    disabled={updatingTicketId === ticket.id}
                    className={`flex-1 ${nextStatus[ticket.status]!.color} text-sm py-2 flex items-center justify-center gap-2`}
                  >
                    {updatingTicketId === ticket.id ? 'Updating...' : <>{nextStatus[ticket.status]!.icon} {nextStatus[ticket.status]!.label}</>}
                  </button>
                )}
                <button onClick={() => setDetailTicket(ticket)} className="btn-ghost text-xs py-2 flex items-center gap-1">
                  <Eye size={14} /> Details
                </button>
                {canManageKitchen && ticket.status !== 'Bumped' && (
                  <button onClick={() => handleVoidTicket(ticket)} className="btn-ghost text-xs py-2 text-red-600 flex items-center gap-1">
                    <XCircle size={14} /> Void
                  </button>
                )}
              </div>
            </div>
          ))}
        </div>
      )}

      {canManageKitchen && showStationModal && (
        <Modal onClose={() => setShowStationModal(false)} title="Add Kitchen Station">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Station Name</label><input value={stationForm.name} onChange={e => setStationForm({ ...stationForm, name: e.target.value })} className="input-field" placeholder="e.g. Grill, Sauté, Salad" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Display Order</label><input type="number" min={1} value={stationForm.displayOrder} onChange={e => setStationForm({ ...stationForm, displayOrder: e.target.value })} className="input-field" /></div>
            <div className="grid gap-3 sm:grid-cols-2">
              <label className="block text-sm font-medium text-gray-700">Warning after (minutes)<input type="number" min={0} step={1} required value={stationForm.warningThresholdMinutes} onChange={e => setStationForm({ ...stationForm, warningThresholdMinutes: e.target.value })} className="input-field mt-1" /></label>
              <label className="block text-sm font-medium text-gray-700">Late after (minutes)<input type="number" min={1} step={1} required value={stationForm.lateThresholdMinutes} onChange={e => setStationForm({ ...stationForm, lateThresholdMinutes: e.target.value })} className="input-field mt-1" /></label>
            </div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setShowStationModal(false)} className="btn-secondary">Cancel</button><button onClick={handleCreateStation} disabled={creating} className="btn-primary">{creating ? 'Creating...' : 'Create Station'}</button></div>
          </div>
        </Modal>
      )}

      {canManageKitchen && editStation && (
        <Modal onClose={() => setEditStation(null)} title="Edit Station">
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Station Name</label><input value={editStationForm.name} onChange={e => setEditStationForm({ ...editStationForm, name: e.target.value })} className="input-field" /></div>
            <div><label className="block text-sm font-medium text-gray-700 mb-1.5">Display Order</label><input type="number" min={1} value={editStationForm.displayOrder} onChange={e => setEditStationForm({ ...editStationForm, displayOrder: e.target.value })} className="input-field" /></div>
            <div className="grid gap-3 sm:grid-cols-2">
              <label className="block text-sm font-medium text-gray-700">Warning after (minutes)<input type="number" min={0} step={1} value={editStationForm.warningThresholdMinutes} onChange={e => setEditStationForm({ ...editStationForm, warningThresholdMinutes: e.target.value })} className="input-field mt-1" /></label>
              <label className="block text-sm font-medium text-gray-700">Late after (minutes)<input type="number" min={1} step={1} value={editStationForm.lateThresholdMinutes} onChange={e => setEditStationForm({ ...editStationForm, lateThresholdMinutes: e.target.value })} className="input-field mt-1" /></label>
            </div>
            <div className="flex justify-end gap-3 pt-2"><button onClick={() => setEditStation(null)} className="btn-secondary">Cancel</button><button onClick={handleEditStation} disabled={creating} className="btn-primary">{creating ? 'Saving...' : 'Save Changes'}</button></div>
          </div>
        </Modal>
      )}

      {detailTicket && (
        <Modal onClose={() => setDetailTicket(null)} title={`Ticket #${detailTicket.orderNumber}`}>
          <div className="space-y-4">
            <div className="grid grid-cols-2 gap-3 text-sm">
              <div><p className="text-gray-500">Ticket / order</p><p className="font-medium">{detailTicket.status} / {detailTicket.orderStatus}</p></div>
              <div><p className="text-gray-500">Station / fulfillment</p><p className="font-medium">{detailTicket.stationName ?? 'Unassigned'} / {detailTicket.fulfillmentType}</p></div>
              {detailTicket.deliveryStatus && <div><p className="text-gray-500">Delivery</p><p className="font-medium">{detailTicket.deliveryStatus}</p></div>}
              <div><p className="text-gray-500">Age</p><p className="font-medium">{formatElapsed(detailTicket.elapsedSeconds)} ({detailTicket.ageSeverity})</p></div>
              <div><p className="text-gray-500">Fired at</p><p className="font-medium">{new Date(detailTicket.firedAt).toLocaleString()}</p></div>
              <div><p className="text-gray-500">Order</p><p className="font-medium font-mono text-xs">{detailTicket.orderId}</p></div>
            </div>
            <div>
              <p className="text-sm font-medium text-gray-700 mb-2">Lines</p>
              <div className="space-y-2">
                {detailTicket.lines.map((line, i) => (
                  <div key={i} className="flex items-start justify-between border border-gray-100 rounded-lg p-2">
                    <div>
                      <p className="text-sm font-medium text-gray-900">{line.menuItemName}</p>
                      {line.notes && <p className="text-xs text-amber-600 italic">{line.notes}</p>}
                      {line.recipeIngredients.length > 0 ? (
                        <ul className="mt-2 space-y-1 text-xs text-gray-600">
                          {line.recipeIngredients.map(ingredient => (
                            <li key={ingredient.inventoryItemId}>
                              {ingredient.name}: {ingredient.requiredQuantity.toLocaleString(undefined, { maximumFractionDigits: 3 })} {ingredient.unit ?? ''}
                            </li>
                          ))}
                        </ul>
                      ) : (
                        <p className="mt-1 text-xs text-gray-500">No recipe ingredients recorded.</p>
                      )}
                    </div>
                    <span className="bg-gray-100 text-gray-700 text-xs font-bold px-2 py-0.5 rounded-sm">{line.quantity}x</span>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </Modal>
      )}
    </div>
  );
}
