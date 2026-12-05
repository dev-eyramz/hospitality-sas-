import { confirmAction, promptAction } from '../../components/shared';
import { useEffect, useMemo, useState } from 'react';
import { Plus, Search, X, Minus } from 'lucide-react';
import { ordersApi, menuItemsApi, promotionsApi, staffApi, diningTablesApi, paymentsApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, EmptyState, VenueSelector } from '../../components/shared';
import { Modal } from '../venues/VenuesPage';
import { OrderSplitsPanel } from './OrderSplitsPanel';

type CollectionOrder = {
  id: string; orderNumber: number; total: number; paymentStatus: string; latestPaymentStatus: string | null;
};
type CollectionForm = {
  partnerCode: string; accountNumber: string; accountName: string; email: string;
  expiryMonth: string; expiryYear: string; cvv: string;
};

const statusBadge: Record<string, string> = {
  Placed: 'bg-gray-100 text-gray-800', Confirmed: 'bg-blue-100 text-blue-800', Preparing: 'bg-yellow-100 text-yellow-800',
  Ready: 'bg-green-100 text-green-800', OutForDelivery: 'bg-indigo-100 text-indigo-800', Completed: 'bg-gray-100 text-gray-700', Cancelled: 'bg-red-100 text-red-700',
};
const typeBadge: Record<string, string> = { DineIn: 'bg-blue-50 text-blue-700', Pickup: 'bg-green-50 text-green-700', Delivery: 'bg-purple-50 text-purple-700' };

export function OrdersPage() {
  const [venueId, setVenueId] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const { data: workflowOptions, loading: workflowOptionsLoading, error: workflowOptionsError, refresh: refreshWorkflowOptions } = useApi(
    () => ordersApi.workflowOptions(venueId || undefined),
    [venueId]
  );
  const { data: orders, loading, error, refresh } = useApi(
    () => venueId ? ordersApi.list(venueId, statusFilter || undefined) : Promise.resolve([]),
    [venueId, statusFilter]
  );
  const { data: menuItems } = useApi(
    () => venueId ? menuItemsApi.list({ venueId }) : Promise.resolve([]),
    [venueId]
  );
  const { data: diningTables, loading: tablesLoading, error: tablesError } = useApi(
    () => venueId ? diningTablesApi.list(venueId) : Promise.resolve([]),
    [venueId],
    !!venueId
  );

  const [search, setSearch] = useState('');
  const [showCreate, setShowCreate] = useState(false);
  const [collectionOrder, setCollectionOrder] = useState<CollectionOrder | null>(null);
  const [collectionResult, setCollectionResult] = useState<{
    paymentId: string; status: string; clientSecret: string | null; redirectHtml: string | null;
  } | null>(null);
  const [collectionStatusError, setCollectionStatusError] = useState<string | null>(null);
  const [manualPaymentReference, setManualPaymentReference] = useState('');
  const [manualPaymentMessage, setManualPaymentMessage] = useState<string | null>(null);
  const [collectionForm, setCollectionForm] = useState<CollectionForm>({
    partnerCode: '', accountNumber: '', accountName: '', email: '',
    expiryMonth: '', expiryYear: '', cvv: '',
  });
  const [selectedOrder, setSelectedOrder] = useState<string | null>(null);
  const [orderDetail, setOrderDetail] = useState<Awaited<ReturnType<typeof ordersApi.get>> | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [actionLoading, setActionLoading] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [promotionCode, setPromotionCode] = useState('');
  const [promotionError, setPromotionError] = useState('');
  const [promotionMessage, setPromotionMessage] = useState('');
  const [staffMembers, setStaffMembers] = useState<{ id: string; firstName: string; lastName: string }[]>([]);
  const [tipAmount, setTipAmount] = useState('');
  const [discountAmount, setDiscountAmount] = useState('');
  const [discountReason, setDiscountReason] = useState('');
  const [compStaffId, setCompStaffId] = useState('');
  const [compReason, setCompReason] = useState('');
  const [voidReason, setVoidReason] = useState('');
  const [voidLineId, setVoidLineId] = useState<string | null>(null);
  const [addMenuItemId, setAddMenuItemId] = useState('');
  const [addQty, setAddQty] = useState('1');
  const [receipt, setReceipt] = useState<Awaited<ReturnType<typeof ordersApi.getReceipt>> | null>(null);

  // Order form state
  const [orderForm, setOrderForm] = useState({
    fulfillmentType: '', channel: '', customerName: '', customerPhone: '', paymentMethod: '',
    diningTableId: '',
  });
  const {
    data: collectionOptions,
    loading: collectionOptionsLoading,
    error: collectionOptionsError,
  } = useApi(
    () => paymentsApi.collectionOptions(),
    [],
    showCreate && orderForm.paymentMethod !== ''
      && !['cash', 'bank_transfer'].includes(orderForm.paymentMethod)
  );
  const fulfillmentType = orderForm.fulfillmentType || workflowOptions?.fulfillmentTypes[0] || '';
  const channel = orderForm.channel || workflowOptions?.channels[0] || '';
  const collectionPartnerType = orderForm.paymentMethod === 'card' ? 'card' : 'momo';
  const collectionPartners = (collectionOptions?.partners ?? [])
    .filter(partner => partner.accountType.toLowerCase() === collectionPartnerType);
  const selectedCollectionPartner = collectionPartners.find(partner => partner.code === collectionForm.partnerCode);
  const collectionAttemptFailed = collectionOrder?.paymentStatus !== 'Paid'
    && (collectionOrder?.latestPaymentStatus === 'Failed'
      || collectionOrder?.latestPaymentStatus === 'Cancelled');
  const usesHostedCardCheckout = orderForm.paymentMethod === 'card'
    && collectionOptions?.supportsHostedCardCheckout === true
    && collectionPartners.length === 0;
  const isManualPaymentMethod = orderForm.paymentMethod === 'cash' || orderForm.paymentMethod === 'bank_transfer';
  const canCollectPaymentMethod = isManualPaymentMethod
    || (orderForm.paymentMethod === 'mobile_money' && collectionPartners.length > 0)
    || (orderForm.paymentMethod === 'card' && (collectionPartners.length > 0 || usesHostedCardCheckout));
  const statusTransitions = workflowOptions?.allowedTransitions ?? {};
  const currencyFormatter = useMemo(
    () => workflowOptions ? new Intl.NumberFormat(undefined, { style: 'currency', currency: workflowOptions.currencyCode }) : null,
    [workflowOptions?.currencyCode]
  );
  const formatMoney = (amount: number) => currencyFormatter?.format(amount) ?? amount.toFixed(2);
  const [deliveryAddress, setDeliveryAddress] = useState({
    street: '', city: '', region: '', postalCode: '', country: '', notes: '',
  });
  const [orderLines, setOrderLines] = useState<{ menuItemId: string; quantity: number; notes: string }[]>([{ menuItemId: '', quantity: 1, notes: '' }]);

  useEffect(() => {
    if (!collectionOrder || !collectionResult || collectionOrder.paymentStatus === 'Paid' || collectionAttemptFailed) return;
    let active = true;
    const timer = window.setInterval(async () => {
      try {
        const order = await ordersApi.get(collectionOrder.id);
        if (active) {
          setCollectionOrder({
            id: order.id,
            orderNumber: Number(order.orderNumber),
            total: order.total,
            paymentStatus: order.paymentStatus,
            latestPaymentStatus: order.latestPaymentStatus,
          });
          setCollectionStatusError(null);
          if (order.paymentStatus === 'Paid') refresh();
        }
      } catch (err) {
        if (active) setCollectionStatusError(err instanceof Error ? err.message : 'Could not refresh payment status.');
      }
    }, 5000);
    return () => {
      active = false;
      window.clearInterval(timer);
    };
  }, [collectionOrder?.id, collectionOrder?.paymentStatus, collectionOrder?.latestPaymentStatus, collectionAttemptFailed, collectionResult?.paymentId, refresh]);

  const filtered = (orders ?? []).filter(o =>
    o.orderNumber.toString().toLowerCase().includes(search.toLowerCase())
  );

  const activeCount = filtered.filter(o => !['Completed', 'Cancelled'].includes(o.status)).length;
  const totalRevenue = filtered.filter(o => o.status !== 'Cancelled').reduce((s, o) => s + o.total, 0);

  const handlePlaceOrder = async () => {
    if (!venueId) return;
    if (!workflowOptions || !fulfillmentType || !channel) {
      setFormError('Order setup options are not available. Refresh and try again.');
      return;
    }
    const validLines = orderLines.filter(l => l.menuItemId && l.quantity > 0);
    if (validLines.length === 0) { setFormError('Add at least one item'); return; }
    if (!orderForm.customerName.trim() || !orderForm.customerPhone.trim() || !orderForm.paymentMethod) {
      setFormError('Enter the customer name and phone number, then choose a payment method.');
      return;
    }
    if (fulfillmentType === 'DineIn' && !orderForm.diningTableId) {
      setFormError('Choose an available table for a dine-in order.');
      return;
    }
    if (fulfillmentType === 'Delivery' && !deliveryAddress.street.trim()) {
      setFormError('Enter a delivery street address.');
      return;
    }
    if (!isManualPaymentMethod) {
      if (collectionOptionsLoading) {
        setFormError('Wait for the tenant payment providers to load, then try again.');
        return;
      }
      if (collectionOptionsError) {
        setFormError(`Could not load the tenant payment providers: ${collectionOptionsError}`);
        return;
      }
      if (!canCollectPaymentMethod) {
        setFormError('This tenant has no active provider for the selected payment method. Configure a collection provider or choose cash.');
        return;
      }
    }
    setActionLoading(true);
    setFormError(null);
    try {
      const placedOrder = await ordersApi.place({
        venueId,
        fulfillmentType,
        channel,
        diningTableId: fulfillmentType === 'DineIn' ? orderForm.diningTableId : undefined,
        lines: validLines.map(l => ({ menuItemId: l.menuItemId, quantity: l.quantity, notes: l.notes || undefined })),
        customerName: orderForm.customerName.trim(),
        customerPhone: orderForm.customerPhone.trim(),
        paymentMethod: orderForm.paymentMethod,
        deliveryAddress: fulfillmentType === 'Delivery'
          ? {
              street: deliveryAddress.street.trim(),
              city: deliveryAddress.city.trim() || undefined,
              region: deliveryAddress.region.trim() || undefined,
              postalCode: deliveryAddress.postalCode.trim() || undefined,
              country: deliveryAddress.country.trim() || undefined,
              notes: deliveryAddress.notes.trim() || undefined,
            }
          : undefined,
      });
      setCollectionOrder({
        id: placedOrder.id,
        orderNumber: placedOrder.orderNumber,
        total: placedOrder.total,
        paymentStatus: 'Unpaid',
        latestPaymentStatus: null,
      });
      setCollectionForm({
        partnerCode: '', accountNumber: '', accountName: '', email: '',
        expiryMonth: '', expiryYear: '', cvv: '',
      });
      setCollectionResult(null);
      setManualPaymentReference('');
      setManualPaymentMessage(null);
      refresh();
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to place order');
    } finally {
      setActionLoading(false);
    }
  };

  const handleInitiateCollection = async () => {
    if (!collectionOrder) return;
    const paymentChannel = orderForm.paymentMethod === 'card' ? 'card' : 'mobile_money';
    const selectedPartner = collectionPartners.find(partner => partner.code === collectionForm.partnerCode);
    if (orderForm.paymentMethod === 'mobile_money' && !selectedPartner) {
      setFormError('Choose an active mobile-money paypartner.');
      return;
    }
    if (!usesHostedCardCheckout && !selectedPartner) {
      setFormError('Choose an active paypartner for this card payment.');
      return;
    }
    if (!usesHostedCardCheckout && !collectionForm.accountNumber.trim()) {
      setFormError(orderForm.paymentMethod === 'card'
        ? 'Enter the customer card number.'
        : 'Enter the customer mobile-money account number.');
      return;
    }
    if (orderForm.paymentMethod === 'card' && selectedPartner
      && (!collectionForm.accountName.trim()
        || !collectionForm.expiryMonth
        || !collectionForm.expiryYear
        || !collectionForm.cvv.trim())) {
      setFormError('Complete the cardholder name, expiry date, and security code.');
      return;
    }
    if (orderForm.paymentMethod === 'card' && selectedPartner) {
      const expiryMonth = Number(collectionForm.expiryMonth);
      const expiryYear = Number(collectionForm.expiryYear);
      const securityCode = collectionForm.cvv.trim();
      const currentDate = new Date();
      const currentYear = currentDate.getFullYear() % 100;
      const currentMonth = currentDate.getMonth() + 1;
      if (!Number.isInteger(expiryMonth) || expiryMonth < 1 || expiryMonth > 12
        || !Number.isInteger(expiryYear) || expiryYear < currentYear || expiryYear > 99
        || (expiryYear === currentYear && expiryMonth < currentMonth)
        || !/^\d{3,4}$/.test(securityCode)) {
        setFormError('Enter a valid card expiry date and a 3- or 4-digit security code.');
        return;
      }
    }
    if (usesHostedCardCheckout && !collectionForm.email.trim()) {
      setFormError('Enter the customer email to continue to secure card checkout.');
      return;
    }

    setActionLoading(true);
    setFormError(null);
    setCollectionStatusError(null);
    setCollectionResult(null);
    setCollectionOrder(current => current ? { ...current, latestPaymentStatus: null } : current);
    try {
      const payment = await paymentsApi.initiate(collectionOrder.id, {
        channel: paymentChannel,
        partnerCode: selectedPartner?.code,
        accountNumber: collectionForm.accountNumber.trim() || undefined,
        accountName: collectionForm.accountName.trim() || undefined,
        email: collectionForm.email.trim() || undefined,
        narration: `Order ${collectionOrder.orderNumber}`,
        expiryDateMonth: Number(collectionForm.expiryMonth) || 0,
        expiryDateYear: Number(collectionForm.expiryYear) || 0,
        cvv: collectionForm.cvv || undefined,
      });
      setCollectionResult(payment);
      setCollectionForm(current => ({
        ...current,
        accountNumber: '',
        accountName: '',
        expiryMonth: '',
        expiryYear: '',
        cvv: '',
      }));
      if (payment.status.toLowerCase() === 'successful') {
        setCollectionOrder(current => current ? {
          ...current,
          paymentStatus: 'Paid',
          latestPaymentStatus: 'Succeeded',
        } : current);
        refresh();
      }
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not initiate collection.');
    } finally {
      setActionLoading(false);
    }
  };

  const handleRecordManualPayment = async () => {
    if (!collectionOrder) return;
    if (orderForm.paymentMethod === 'bank_transfer' && !manualPaymentReference.trim()) {
      setFormError('Enter the bank reference after verifying the funds were received.');
      return;
    }

    setActionLoading(true);
    setFormError(null);
    setManualPaymentMessage(null);
    try {
      const result = await paymentsApi.recordManualOrderPayment(collectionOrder.id, {
        idempotencyKey: crypto.randomUUID(),
        amount: collectionOrder.total,
        paymentMethod: orderForm.paymentMethod as 'cash' | 'bank_transfer',
        reference: manualPaymentReference.trim() || undefined,
      });
      setCollectionOrder(current => current ? {
        ...current,
        paymentStatus: 'Paid',
        latestPaymentStatus: 'Succeeded',
      } : current);
      setManualPaymentMessage(result.accountingPending
        ? `Payment recorded, but its Finance journal is pending: ${result.error || 'check Finance reconciliation.'}`
        : 'Payment recorded. The Finance journal follows the tenant posting policy.');
      refresh();
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Could not record the manual payment.');
    } finally {
      setActionLoading(false);
    }
  };

  const closeNewOrder = () => {
    setShowCreate(false);
    setCollectionOrder(null);
    setCollectionResult(null);
    setCollectionStatusError(null);
    setFormError(null);
    setManualPaymentReference('');
    setManualPaymentMessage(null);
    setOrderForm({ fulfillmentType: '', channel: '', customerName: '', customerPhone: '', paymentMethod: '', diningTableId: '' });
    setDeliveryAddress({ street: '', city: '', region: '', postalCode: '', country: '', notes: '' });
    setOrderLines([{ menuItemId: '', quantity: 1, notes: '' }]);
    setCollectionForm({
      partnerCode: '', accountNumber: '', accountName: '', email: '',
      expiryMonth: '', expiryYear: '', cvv: '',
    });
  };

  const openNewOrder = () => {
    closeNewOrder();
    setShowCreate(true);
  };

  const handleStatusUpdate = async (orderId: string, newStatus: string) => {
    setActionLoading(true);
    try {
      await ordersApi.updateStatus(orderId, newStatus);
      setSuccessMsg(`Order status updated to ${newStatus}`);
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
      if (selectedOrder === orderId) loadOrderDetail(orderId);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to update status');
    } finally {
      setActionLoading(false);
    }
  };

  const handleCancelOrder = async (orderId: string) => {
    const reason = await promptAction('Add a short reason so the cancellation is clear in the order history.', { title: 'Cancel order', confirmLabel: 'Cancel order', placeholder: 'Cancellation reason', required: true });
    if (!reason) return;
    setActionLoading(true);
    try {
      await ordersApi.cancel(orderId, reason);
      setSuccessMsg('Order cancelled');
      setTimeout(() => setSuccessMsg(null), 3000);
      refresh();
      if (selectedOrder === orderId) setSelectedOrder(null);
    } catch (err) {
      setFormError(err instanceof Error ? err.message : 'Failed to cancel order');
    } finally {
      setActionLoading(false);
    }
  };

  const handleRedeemPromotion = async () => {
    if (!orderDetail || !promotionCode.trim()) return;
    setActionLoading(true);
    setPromotionError('');
    setPromotionMessage('');
    try {
      const result = await promotionsApi.redeem(orderDetail.id, promotionCode.trim().toUpperCase());
      const refreshedOrder = await ordersApi.get(orderDetail.id);
      setOrderDetail(refreshedOrder);
      setPromotionCode('');
      setPromotionMessage(`Promotion applied: ${formatMoney(result.discountAmount)} discount.`);
      refresh();
    } catch (err) {
      setPromotionError(err instanceof Error ? err.message : 'Could not redeem promotion.');
    } finally {
      setActionLoading(false);
    }
  };

  const loadOrderDetail = async (id: string) => {
    setSelectedOrder(id);
    setDetailLoading(true);
    setPromotionCode('');
    setPromotionError('');
    setPromotionMessage('');
    setTipAmount('');
    setDiscountAmount('');
    setDiscountReason('');
    setCompStaffId('');
    setCompReason('');
    setVoidLineId(null);
    setVoidReason('');
    setAddMenuItemId('');
    setAddQty('1');
    setReceipt(null);
    try {
      const [detail, staffList] = await Promise.all([
        ordersApi.get(id),
        staffApi.list().catch(() => [] as any[]),
      ]);
      setOrderDetail(detail);
      setStaffMembers((staffList ?? []).map((s: any) => ({ id: s.id, firstName: s.firstName, lastName: s.lastName })));
    } catch (err) {
      setOrderDetail(null);
      setFormError(err instanceof Error ? err.message : 'Could not load order details.');
    }
    finally { setDetailLoading(false); }
  };

  const handleSetTip = async () => {
    if (!orderDetail) return;
    const amount = parseFloat(tipAmount);
    if (Number.isNaN(amount) || amount < 0) { setFormError('Enter a valid tip amount'); return; }
    setActionLoading(true); setFormError(null);
    try {
      await ordersApi.setTip(orderDetail.id, amount);
      setSuccessMsg('Tip updated'); setTimeout(() => setSuccessMsg(null), 3000);
      await loadOrderDetail(orderDetail.id); refresh();
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to set tip'); }
    finally { setActionLoading(false); }
  };

  const handleManualDiscount = async () => {
    if (!orderDetail) return;
    const amount = parseFloat(discountAmount);
    if (Number.isNaN(amount) || amount <= 0 || !discountReason.trim()) { setFormError('Enter discount amount and reason'); return; }
    setActionLoading(true); setFormError(null);
    try {
      await ordersApi.applyDiscount(orderDetail.id, amount, discountReason.trim());
      setSuccessMsg('Discount applied'); setTimeout(() => setSuccessMsg(null), 3000);
      await loadOrderDetail(orderDetail.id); refresh();
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to apply discount'); }
    finally { setActionLoading(false); }
  };

  const handleComp = async () => {
    if (!orderDetail) return;
    if (!compStaffId || !compReason.trim()) { setFormError('Select staff member and enter comp reason'); return; }
    if (!await confirmAction('Comp this order? This applies a 100% discount and records the comp reason.')) return;
    setActionLoading(true); setFormError(null);
    try {
      await ordersApi.comp(orderDetail.id, compStaffId, compReason.trim());
      setSuccessMsg('Order comped'); setTimeout(() => setSuccessMsg(null), 3000);
      await loadOrderDetail(orderDetail.id); refresh();
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to comp order'); }
    finally { setActionLoading(false); }
  };

  const handleViewReceipt = async () => {
    if (!orderDetail) return;
    setActionLoading(true); setFormError(null);
    try {
      const r = await ordersApi.getReceipt(orderDetail.id);
      setReceipt(r);
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to load receipt'); }
    finally { setActionLoading(false); }
  };

  const handleAddLineToOrder = async () => {
    if (!orderDetail || !addMenuItemId) return;
    const qty = parseInt(addQty, 10) || 1;
    setActionLoading(true); setFormError(null);
    try {
      await ordersApi.addLine(orderDetail.id, addMenuItemId, qty);
      setSuccessMsg('Line added to order'); setTimeout(() => setSuccessMsg(null), 3000);
      setAddMenuItemId(''); setAddQty('1');
      await loadOrderDetail(orderDetail.id); refresh();
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to add line (order may not be editable)'); }
    finally { setActionLoading(false); }
  };

  const handleVoidLine = async (lineId: string) => {
    if (!orderDetail || !voidReason.trim()) { setFormError('Enter a void reason'); return; }
    setActionLoading(true); setFormError(null);
    try {
      await ordersApi.voidLine(orderDetail.id, lineId, voidReason.trim());
      setSuccessMsg('Line voided'); setTimeout(() => setSuccessMsg(null), 3000);
      setVoidLineId(null); setVoidReason('');
      await loadOrderDetail(orderDetail.id); refresh();
    } catch (err) { setFormError(err instanceof Error ? err.message : 'Failed to void line'); }
    finally { setActionLoading(false); }
  };

  const addLine = () => setOrderLines([...orderLines, { menuItemId: '', quantity: 1, notes: '' }]);
  const removeLine = (idx: number) => setOrderLines(orderLines.filter((_, i) => i !== idx));
  const updateLine = (idx: number, field: string, value: string | number) =>
    setOrderLines(orderLines.map((l, i) => i === idx ? { ...l, [field]: value } : l));

  if (workflowOptionsLoading) return <LoadingSpinner message="Loading order setup..." />;
  if (workflowOptionsError) return <ErrorBanner error={workflowOptionsError} onRetry={refreshWorkflowOptions} />;
  if (!workflowOptions) return <ErrorBanner error="Order setup options are unavailable." onRetry={refreshWorkflowOptions} />;
  if (loading) return <LoadingSpinner message="Loading orders..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const allMenuItems = menuItems ?? [];

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center gap-3 sm:gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector value={venueId} onChange={id => {
          setVenueId(id);
          setOrderForm(current => ({ ...current, diningTableId: '' }));
          setOrderLines([{ menuItemId: '', quantity: 1, notes: '' }]);
        }} />
      </div>

      {successMsg && <div className="bg-green-50 text-green-700 text-sm p-3 rounded-lg">{successMsg}</div>}
      {formError && <div role="alert" className="bg-red-50 text-red-600 text-sm p-3 rounded-lg">{formError}</div>}

      <div className="grid grid-cols-1 gap-3 min-[420px]:grid-cols-2 sm:grid-cols-3 sm:gap-4">
        <div className="stat-card"><p className="text-sm text-gray-500">Active Orders</p><p className="text-2xl font-bold mt-1">{activeCount}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Total Revenue</p><p className="text-2xl font-bold mt-1">{formatMoney(totalRevenue)}</p></div>
        <div className="stat-card"><p className="text-sm text-gray-500">Total Orders</p><p className="text-2xl font-bold mt-1">{filtered.length}</p></div>
      </div>

      <div className="flex flex-col sm:flex-row justify-between items-start sm:items-center gap-4">
        <div className="flex w-full flex-col gap-3 sm:flex-row sm:items-center sm:flex-1">
          <div className="relative w-full max-w-sm flex-1">
            <Search size={18} className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400" />
            <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Search orders..." className="input-field pl-10" />
          </div>
          <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} className="input-field w-full sm:w-auto">
            <option value="">All Status</option>
            {workflowOptions.statuses.map(status => <option key={status} value={status}>{status}</option>)}
          </select>
        </div>
        <button onClick={openNewOrder} className="btn-primary self-stretch sm:self-auto"><Plus size={18} className="mr-2" /> New Order</button>
      </div>

      {filtered.length === 0 ? (
        <EmptyState title="No orders found" description="Orders will appear here when customers place orders" />
      ) : (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Order</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Type</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Total</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Placed</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {filtered.map(o => (
                <tr key={o.id} className="hover:bg-gray-50 cursor-pointer" onClick={() => loadOrderDetail(o.id)}>
                  <td className="px-6 py-4 font-medium text-gray-900">
                    <div>#{o.orderNumber}</div>
                    <div className="mt-1 text-xs font-normal text-gray-500">
                      {o.customerName || 'Customer'}{o.customerPhone ? ` · ${o.customerPhone}` : ''}
                    </div>
                  </td>
                  <td className="px-6 py-4"><span className={`badge ${typeBadge[o.fulfillmentType] ?? 'bg-gray-100 text-gray-700'}`}>{o.fulfillmentType}</span></td>
                  <td className="px-6 py-4"><span className={`badge ${statusBadge[o.status] ?? 'bg-gray-100 text-gray-700'}`}>{o.status}</span></td>
                  <td className="px-6 py-4 text-right font-medium">{formatMoney(o.total)}</td>
                  <td className="px-6 py-4 text-right text-sm text-gray-500">{new Date(o.placedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</td>
                  <td className="px-6 py-4">
                    <div className="flex gap-1" onClick={e => e.stopPropagation()}>
                      {(statusTransitions[o.status] ?? []).filter(s => s !== 'Cancelled').map(next => (
                        <button key={next} onClick={() => handleStatusUpdate(o.id, next)} disabled={actionLoading} className="btn-ghost text-xs py-1">{next}</button>
                      ))}
                      {(statusTransitions[o.status] ?? []).includes('Cancelled') && (
                        <button onClick={() => handleCancelOrder(o.id)} disabled={actionLoading} className="btn-ghost text-xs py-1 text-red-600">Cancel</button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* Order Detail Modal */}
      {selectedOrder && orderDetail && (
        <Modal onClose={() => { setSelectedOrder(null); setOrderDetail(null); setReceipt(null); }} title={`Order #${orderDetail.orderNumber}`}>
          {detailLoading ? <LoadingSpinner message="Loading..." /> : (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="grid grid-cols-2 gap-x-4 gap-y-1 text-sm">
                  <div><span className="text-gray-500">Status:</span> <span className={`badge ${statusBadge[orderDetail.status] ?? ''}`}>{orderDetail.status}</span></div>
                  <div><span className="text-gray-500">Type:</span> <span className={`badge ${typeBadge[orderDetail.fulfillmentType] ?? ''}`}>{orderDetail.fulfillmentType}</span></div>
                  <div><span className="text-gray-500">Channel:</span> {orderDetail.channel}</div>
                  <div><span className="text-gray-500">Payment:</span> {orderDetail.paymentStatus}</div>
                  <div><span className="text-gray-500">Customer:</span> {orderDetail.customerName || '—'}</div>
                  <div><span className="text-gray-500">Phone:</span> {orderDetail.customerPhone || '—'}</div>
                  <div><span className="text-gray-500">Method:</span> {orderDetail.paymentMethod?.replace('_', ' ') || '—'}</div>
                </div>
                <button type="button" className="btn-secondary text-sm" onClick={() => void handleViewReceipt()} disabled={actionLoading}>View receipt</button>
              </div>

              <div>
                <h4 className="text-sm font-semibold mb-2">Items</h4>
                <div className="space-y-2">
                  {orderDetail.lines.map((l) => (
                    <div key={l.id} className={`text-sm border rounded-lg p-2 ${l.isVoided ? 'bg-red-50 border-red-100 opacity-80' : 'border-gray-100'}`}>
                      <div className="flex justify-between gap-2">
                        <span>{l.quantity}x {l.menuItemNameSnapshot} {l.isVoided && <span className="text-red-700 text-xs font-medium">(voided{l.voidReason ? `: ${l.voidReason}` : ''})</span>}</span>
                        <span className="font-medium">{formatMoney(l.lineTotal)}</span>
                      </div>
                      {!l.isVoided && workflowOptions.lineMutableStatuses.includes(orderDetail.status) && (
                        <div className="mt-2">
                          {voidLineId === l.id ? (
                            <div className="flex flex-wrap gap-2 items-center">
                              <input className="input-field flex-1 min-w-[160px]" placeholder="Void reason" value={voidReason} onChange={e => setVoidReason(e.target.value)} />
                              <button className="btn-secondary text-xs" disabled={actionLoading} onClick={() => void handleVoidLine(l.id)}>Confirm void</button>
                              <button className="btn-ghost text-xs" onClick={() => { setVoidLineId(null); setVoidReason(''); }}>Cancel</button>
                            </div>
                          ) : (
                            <button className="text-xs text-red-600 hover:underline" onClick={() => { setVoidLineId(l.id); setVoidReason(''); }}>Void line</button>
                          )}
                        </div>
                      )}
                    </div>
                  ))}
                </div>
              </div>

              {workflowOptions.lineMutableStatuses.includes(orderDetail.status) && (
                <section className="rounded-lg border border-gray-200 bg-gray-50 p-3 space-y-2">
                  <h4 className="text-sm font-semibold text-gray-900">Add item to open order</h4>
                  <div className="flex flex-wrap gap-2">
                    <select className="input-field flex-1 min-w-[180px]" value={addMenuItemId} onChange={e => setAddMenuItemId(e.target.value)}>
                      <option value="">Select menu item...</option>
                      {allMenuItems.filter(m => m.isAvailable).map(m => <option key={m.id} value={m.id}>{m.name} — {formatMoney(m.price)}</option>)}
                    </select>
                    <input type="number" min={1} className="input-field w-20" value={addQty} onChange={e => setAddQty(e.target.value)} />
                    <button className="btn-primary text-sm" disabled={actionLoading || !addMenuItemId} onClick={() => void handleAddLineToOrder()}>Add</button>
                  </div>
                </section>
              )}

              <div className="border-t pt-3 space-y-1 text-sm">
                <div className="flex justify-between"><span className="text-gray-500">Subtotal</span><span>{formatMoney(orderDetail.subtotal)}</span></div>
                <div className="flex justify-between"><span className="text-gray-500">Tax</span><span>{formatMoney(orderDetail.tax)}</span></div>
                {orderDetail.discountAmount > 0 && <div className="flex justify-between text-green-700"><span>Discount{orderDetail.discountReason ? ` — ${orderDetail.discountReason}` : ''}</span><span>−{formatMoney(orderDetail.discountAmount)}</span></div>}
                <div className="flex justify-between"><span className="text-gray-500">Tip</span><span>{formatMoney(orderDetail.tipAmount)}</span></div>
                <div className="flex justify-between font-semibold text-base"><span>Total</span><span>{formatMoney(orderDetail.total)}</span></div>
              </div>

              {orderDetail.paymentStatus !== 'Paid' && (
                <section className="rounded-lg border border-gray-200 bg-gray-50 p-3 space-y-2">
                  <h4 className="text-sm font-semibold text-gray-900">Tip</h4>
                  <div className="flex gap-2">
                    <input type="number" min={0} step="0.01" className="input-field w-32" placeholder="Amount" value={tipAmount} onChange={e => setTipAmount(e.target.value)} />
                    <button className="btn-secondary text-sm" disabled={actionLoading} onClick={() => void handleSetTip()}>Set tip</button>
                  </div>
                </section>
              )}

              {orderDetail.paymentStatus !== 'Paid' && !orderDetail.discountReason && (
                <>
                  <section className="rounded-lg border border-gray-200 bg-gray-50 p-4">
                    <h4 className="text-sm font-semibold text-gray-900">Redeem promotion</h4>
                    <p className="mt-1 text-xs text-gray-500">Promo codes cannot be combined with a manual discount or another code.</p>
                    {promotionError && <p role="alert" className="mt-2 text-sm text-red-700">{promotionError}</p>}
                    {promotionMessage && <p role="status" className="mt-2 text-sm text-green-700">{promotionMessage}</p>}
                    <div className="mt-3 flex gap-2">
                      <input aria-label="Promotion code" className="input-field" value={promotionCode} onChange={event => setPromotionCode(event.target.value)} placeholder="Promo code" />
                      <button type="button" className="btn-primary shrink-0" disabled={actionLoading || !promotionCode.trim()} onClick={() => void handleRedeemPromotion()}>{actionLoading ? 'Applying...' : 'Apply'}</button>
                    </div>
                  </section>
                  <section className="rounded-lg border border-amber-200 bg-amber-50 p-4 space-y-2">
                    <h4 className="text-sm font-semibold text-gray-900">Manual discount / comp</h4>
                    <p className="text-xs text-gray-600">Manager/owner actions. Manual discount and comp are mutually exclusive with promo codes.</p>
                    <div className="flex flex-wrap gap-2">
                      <input type="number" min={0} step="0.01" className="input-field w-28" placeholder="Discount $" value={discountAmount} onChange={e => setDiscountAmount(e.target.value)} />
                      <input className="input-field flex-1 min-w-[160px]" placeholder="Discount reason" value={discountReason} onChange={e => setDiscountReason(e.target.value)} />
                      <button className="btn-secondary text-sm" disabled={actionLoading} onClick={() => void handleManualDiscount()}>Apply discount</button>
                    </div>
                    <div className="flex flex-wrap gap-2 pt-1 border-t border-amber-200">
                      <select className="input-field min-w-[180px]" value={compStaffId} onChange={e => setCompStaffId(e.target.value)}>
                        <option value="">Comped by (staff)</option>
                        {staffMembers.map(s => <option key={s.id} value={s.id}>{s.firstName} {s.lastName}</option>)}
                      </select>
                      <input className="input-field flex-1 min-w-[160px]" placeholder="Comp reason" value={compReason} onChange={e => setCompReason(e.target.value)} />
                      <button className="btn-secondary text-sm" disabled={actionLoading} onClick={() => void handleComp()}>Comp order</button>
                    </div>
                  </section>
                </>
              )}
              {orderDetail.paymentStatus !== 'Paid' && orderDetail.discountReason && (
                <p className="text-xs text-gray-500">A discount is already applied to this order{orderDetail.discountReason.startsWith('Promo:') ? ' (promotion redeemed)' : ''}.</p>
              )}

              {receipt && (
                <section className="rounded-lg border border-gray-200 bg-white p-4 space-y-2">
                  <div className="flex justify-between items-center">
                    <h4 className="text-sm font-semibold text-gray-900">Receipt · #{receipt.orderNumber}</h4>
                    <button className="btn-ghost text-xs" onClick={() => setReceipt(null)}>Close</button>
                  </div>
                  <div className="text-xs text-gray-500">Placed {new Date(receipt.placedAt).toLocaleString()} · Payment: {receipt.paymentStatus}{receipt.paymentMethod ? ` · ${receipt.paymentMethod.replace('_', ' ')}` : ''}{receipt.customerName ? ` · ${receipt.customerName}` : ''}{receipt.customerPhone ? ` · ${receipt.customerPhone}` : ''}</div>
                  <div className="divide-y divide-gray-100 text-sm">
                    {receipt.lines.map((l, i) => (
                      <div key={i} className="flex justify-between py-1"><span>{l.quantity}x {l.menuItemNameSnapshot}</span><span>{formatMoney(l.lineTotal)}</span></div>
                    ))}
                  </div>
                  <div className="border-t pt-2 space-y-1 text-sm">
                    <div className="flex justify-between"><span>Subtotal</span><span>{formatMoney(receipt.subtotal)}</span></div>
                    <div className="flex justify-between"><span>Tax</span><span>{formatMoney(receipt.tax)}</span></div>
                    {receipt.discountAmount > 0 && <div className="flex justify-between text-green-700"><span>Discount</span><span>−{formatMoney(receipt.discountAmount)}</span></div>}
                    <div className="flex justify-between"><span>Tip</span><span>{formatMoney(receipt.tipAmount)}</span></div>
                    <div className="flex justify-between font-semibold"><span>Total</span><span>{formatMoney(receipt.total)}</span></div>
                  </div>
                </section>
              )}

              <OrderSplitsPanel order={orderDetail} currencyCode={workflowOptions.currencyCode} />
            </div>
          )}
        </Modal>
      )}

      {/* New Order Modal */}
      {showCreate && (
        <Modal
          onClose={closeNewOrder}
          title={collectionOrder ? `Collect payment · #${collectionOrder.orderNumber}` : 'New Order'}
        >
          {collectionOrder && !isManualPaymentMethod ? (
            <div className="space-y-4">
              <p className="text-sm text-gray-600">
                Order #{collectionOrder.orderNumber} has been created. It stays unpaid until the tenant&apos;s provider confirms this collection.
              </p>
              <label className="block text-sm font-medium text-gray-700">
                Amount to collect
                <input readOnly aria-readonly="true" className="input-field mt-1" value={formatMoney(collectionOrder.total)} />
              </label>

              {formError && <p role="alert" className="rounded-md bg-red-50 p-3 text-sm text-red-800">{formError}</p>}
              {collectionOptionsLoading && <p role="status" className="text-sm text-gray-600">Loading tenant payment providers…</p>}
              {collectionOptionsError && <p role="alert" className="rounded-md bg-red-50 p-3 text-sm text-red-800">Could not load tenant payment providers: {collectionOptionsError}</p>}
              {!collectionOptionsLoading && !collectionOptionsError && !canCollectPaymentMethod && (
                <p role="alert" className="rounded-md bg-amber-50 p-3 text-sm text-amber-900">
                  The configured tenant provider does not support this payment method. Choose another method or configure a provider in Integrations.
                </p>
              )}

              {collectionResult && collectionAttemptFailed && (
                <div role="alert" className="rounded-md bg-red-50 p-3 text-sm text-red-800">
                  The provider did not complete the collection ({collectionOrder.latestPaymentStatus}). Re-enter the payment details to try again.
                </div>
              )}
              {collectionResult && !collectionAttemptFailed && (
                <div role="status" className={`rounded-md p-3 text-sm ${collectionOrder.paymentStatus === 'Paid' ? 'bg-green-50 text-green-800' : 'bg-blue-50 text-blue-900'}`}>
                  {collectionOrder.paymentStatus === 'Paid'
                    ? 'Payment confirmed by the provider.'
                    : 'Collection started. Approve the payment prompt or continue with the secure provider checkout; this order will update after confirmation.'}
                </div>
              )}
              {collectionStatusError && <p role="alert" className="text-sm text-red-700">Could not refresh payment status: {collectionStatusError}</p>}

              {collectionResult?.clientSecret && !collectionAttemptFailed && (
                <a href={collectionResult.clientSecret} target="_blank" rel="noreferrer" className="inline-flex text-sm font-medium text-blue-700 underline underline-offset-2">
                  Continue to secure provider checkout
                </a>
              )}
              {collectionResult?.redirectHtml && !collectionAttemptFailed && (
                <iframe
                  title="Secure payment verification"
                  sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation"
                  srcDoc={collectionResult.redirectHtml}
                  className="h-72 w-full rounded-md border"
                />
              )}

              {(!collectionResult || collectionAttemptFailed) && (
                <>
                  {!usesHostedCardCheckout && (
                    <>
                      <label className="block text-sm font-medium text-gray-700">
                        Paypartner
                        <select
                          required
                          className="input-field mt-1"
                          value={collectionForm.partnerCode}
                          onChange={event => setCollectionForm(current => ({ ...current, partnerCode: event.target.value }))}
                          disabled={collectionOptionsLoading || !!collectionOptionsError || collectionPartners.length === 0}
                        >
                          <option value="">Choose paypartner…</option>
                          {collectionPartners.map(partner => (
                            <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>
                          ))}
                        </select>
                      </label>
                      <label className="block text-sm font-medium text-gray-700">
                        {orderForm.paymentMethod === 'card' ? 'Card number' : 'Customer account number'}
                        <input
                          required
                          type={orderForm.paymentMethod === 'card' ? 'text' : 'tel'}
                          inputMode={orderForm.paymentMethod === 'card' ? 'numeric' : 'tel'}
                          autoComplete={orderForm.paymentMethod === 'card' ? 'cc-number' : 'tel'}
                          className="input-field mt-1"
                          value={collectionForm.accountNumber}
                          onChange={event => setCollectionForm(current => ({ ...current, accountNumber: event.target.value }))}
                        />
                      </label>
                    </>
                  )}
                  {orderForm.paymentMethod === 'card' && selectedCollectionPartner && (
                    <>
                      <label className="block text-sm font-medium text-gray-700">
                        Name on card
                        <input required autoComplete="cc-name" className="input-field mt-1" value={collectionForm.accountName} onChange={event => setCollectionForm(current => ({ ...current, accountName: event.target.value }))} />
                      </label>
                      <div className="grid grid-cols-3 gap-3">
                        <label className="block text-sm font-medium text-gray-700">
                          Expiry month
                          <input required type="number" min="1" max="12" autoComplete="cc-exp-month" className="input-field mt-1" value={collectionForm.expiryMonth} onChange={event => setCollectionForm(current => ({ ...current, expiryMonth: event.target.value }))} />
                        </label>
                        <label className="block text-sm font-medium text-gray-700">
                          Expiry year (YY)
                          <input required type="number" min="0" max="99" autoComplete="cc-exp-year" className="input-field mt-1" value={collectionForm.expiryYear} onChange={event => setCollectionForm(current => ({ ...current, expiryYear: event.target.value }))} />
                        </label>
                        <label className="block text-sm font-medium text-gray-700">
                          CVV
                          <input required type="password" inputMode="numeric" autoComplete="cc-csc" maxLength={4} className="input-field mt-1" value={collectionForm.cvv} onChange={event => setCollectionForm(current => ({ ...current, cvv: event.target.value }))} />
                        </label>
                      </div>
                    </>
                  )}
                  {(usesHostedCardCheckout || collectionOptions?.provider === 'Paystack') && (
                    <label className="block text-sm font-medium text-gray-700">
                      Customer email{usesHostedCardCheckout || orderForm.paymentMethod === 'mobile_money' ? ' (required)' : ' (optional)'}
                      <input
                        type="email"
                        required={usesHostedCardCheckout || orderForm.paymentMethod === 'mobile_money'}
                        autoComplete="email"
                        className="input-field mt-1"
                        value={collectionForm.email}
                        onChange={event => setCollectionForm(current => ({ ...current, email: event.target.value }))}
                      />
                    </label>
                  )}
                  {usesHostedCardCheckout && (
                    <p className="text-xs text-gray-600">Card details are entered on the provider&apos;s secure checkout page, not stored by this app.</p>
                  )}
                  {orderForm.paymentMethod === 'card' && selectedCollectionPartner && (
                    <p className="text-xs text-gray-600">Card details are sent to the configured tenant provider to initiate payment and are not stored by this app.</p>
                  )}
                  <div className="flex justify-end gap-3 pt-2">
                    <button type="button" onClick={closeNewOrder} className="btn-secondary">Close</button>
                    <button
                      type="button"
                      onClick={() => void handleInitiateCollection()}
                      disabled={actionLoading || collectionOptionsLoading || !!collectionOptionsError || !canCollectPaymentMethod}
                      className="btn-primary"
                    >
                      {actionLoading ? 'Starting collection…' : collectionAttemptFailed ? 'Retry collection' : 'Initiate collection'}
                    </button>
                  </div>
                </>
              )}
              {collectionResult && !collectionAttemptFailed && (
                <div className="flex justify-end pt-2">
                  <button type="button" onClick={closeNewOrder} className="btn-secondary">Close</button>
                </div>
              )}
            </div>
          ) : collectionOrder ? (
            <div className="space-y-4">
              <p className="text-sm text-gray-600">
                Order #{collectionOrder.orderNumber} stays unpaid until you record cash received or verify the bank transfer.
              </p>
              <label className="block text-sm font-medium text-gray-700">
                Amount received
                <input readOnly aria-readonly="true" className="input-field mt-1" value={formatMoney(collectionOrder.total)} />
              </label>
              {orderForm.paymentMethod === 'bank_transfer' && (
                <label className="block text-sm font-medium text-gray-700">
                  Verified bank reference
                  <input
                    required
                    maxLength={120}
                    className="input-field mt-1"
                    value={manualPaymentReference}
                    onChange={event => setManualPaymentReference(event.target.value)}
                  />
                </label>
              )}
              {formError && <p role="alert" className="rounded-md bg-red-50 p-3 text-sm text-red-800">{formError}</p>}
              {manualPaymentMessage && <p role="status" className="rounded-md bg-green-50 p-3 text-sm text-green-800">{manualPaymentMessage}</p>}
              <div className="flex justify-end gap-3 pt-2">
                <button type="button" onClick={closeNewOrder} className="btn-secondary">Close</button>
                {collectionOrder.paymentStatus !== 'Paid' && (
                  <button
                    type="button"
                    onClick={() => void handleRecordManualPayment()}
                    disabled={actionLoading || (orderForm.paymentMethod === 'bank_transfer' && !manualPaymentReference.trim())}
                    className="btn-primary"
                  >
                    {actionLoading ? 'Recording…' : orderForm.paymentMethod === 'cash' ? 'Confirm cash received' : 'Confirm verified bank payment'}
                  </button>
                )}
              </div>
            </div>
          ) : (
          <div className="space-y-4">
            {formError && <div role="alert" className="bg-red-50 border border-red-200 rounded-lg p-3 text-sm text-red-800">{formError}</div>}
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Type</label>
                <select value={fulfillmentType} onChange={e => setOrderForm({ ...orderForm, fulfillmentType: e.target.value })} className="input-field">
                  {workflowOptions.fulfillmentTypes.map(type => <option key={type} value={type}>{type}</option>)}
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Channel</label>
                <select value={channel} onChange={e => setOrderForm({ ...orderForm, channel: e.target.value })} className="input-field">
                  {workflowOptions.channels.map(orderChannel => <option key={orderChannel} value={orderChannel}>{orderChannel}</option>)}
                </select>
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Customer name</label>
                <input required maxLength={120} value={orderForm.customerName} onChange={e => setOrderForm({ ...orderForm, customerName: e.target.value })} className="input-field" placeholder="Name" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Phone number</label>
                <input required type="tel" maxLength={40} value={orderForm.customerPhone} onChange={e => setOrderForm({ ...orderForm, customerPhone: e.target.value })} className="input-field" placeholder="Contact number" />
              </div>
              <div>
                <label className="block text-sm font-medium text-gray-700 mb-1.5">Payment method</label>
                <select required value={orderForm.paymentMethod} onChange={e => setOrderForm({ ...orderForm, paymentMethod: e.target.value })} className="input-field">
                  <option value="">Choose method...</option>
                  <option value="cash">Cash</option>
                  <option value="mobile_money">Mobile Money</option>
                  <option value="card">Card</option>
                  <option value="bank_transfer">Bank transfer</option>
                </select>
                {orderForm.paymentMethod === 'bank_transfer' && (
                  <p className="mt-1 text-xs text-gray-600">Confirm only after verifying the funds reached the tenant bank account.</p>
                )}
                {orderForm.paymentMethod !== '' && !['cash', 'bank_transfer'].includes(orderForm.paymentMethod) && (
                  <p className="mt-1 text-xs text-gray-600">
                    {collectionOptionsLoading
                      ? 'Loading the tenant’s collection providers…'
                      : collectionOptionsError
                        ? `Provider options could not be loaded: ${collectionOptionsError}`
                        : canCollectPaymentMethod
                          ? `Collection will use this tenant’s ${collectionOptions?.provider} account.`
                          : 'No active tenant provider supports this method. Configure one in Integrations or choose cash.'}
                  </p>
                )}
              </div>
              {fulfillmentType === 'DineIn' && (
                <div>
                  <label className="block text-sm font-medium text-gray-700 mb-1.5">Available table</label>
                  <select
                    value={orderForm.diningTableId}
                    onChange={e => setOrderForm({ ...orderForm, diningTableId: e.target.value })}
                    className="input-field"
                    disabled={tablesLoading || !!tablesError || !(diningTables ?? []).some(table => table.status === 'Available')}
                  >
                    <option value="">Select a table...</option>
                    {(diningTables ?? []).filter(table => table.status === 'Available').map(table => (
                      <option key={table.id} value={table.id}>{table.label} · {table.seatCapacity} seats</option>
                    ))}
                  </select>
                  {tablesError && <p role="alert" className="mt-1 text-xs">Could not load tables: {tablesError}</p>}
                  {!tablesLoading && !tablesError && !(diningTables ?? []).some(table => table.status === 'Available') && (
                    <p className="mt-1 text-xs text-gray-500">No tables are available. Choose pickup/delivery or update table status.</p>
                  )}
                </div>
              )}
            </div>

            {fulfillmentType === 'Delivery' && (
              <fieldset className="space-y-3">
                <legend className="text-sm font-medium text-gray-700">Delivery address</legend>
                <input
                  required
                  aria-label="Street address"
                  className="input-field w-full"
                  placeholder="Street address"
                  value={deliveryAddress.street}
                  onChange={e => setDeliveryAddress({ ...deliveryAddress, street: e.target.value })}
                />
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <input aria-label="City" className="input-field" placeholder="City" value={deliveryAddress.city} onChange={e => setDeliveryAddress({ ...deliveryAddress, city: e.target.value })} />
                  <input aria-label="Region" className="input-field" placeholder="Region / state" value={deliveryAddress.region} onChange={e => setDeliveryAddress({ ...deliveryAddress, region: e.target.value })} />
                  <input aria-label="Postal code" className="input-field" placeholder="Postal code" value={deliveryAddress.postalCode} onChange={e => setDeliveryAddress({ ...deliveryAddress, postalCode: e.target.value })} />
                  <input aria-label="Country" className="input-field" placeholder="Country" value={deliveryAddress.country} onChange={e => setDeliveryAddress({ ...deliveryAddress, country: e.target.value })} />
                </div>
                <input aria-label="Delivery notes" className="input-field w-full" placeholder="Delivery notes (optional)" value={deliveryAddress.notes} onChange={e => setDeliveryAddress({ ...deliveryAddress, notes: e.target.value })} />
              </fieldset>
            )}

            <div>
              <div className="flex justify-between items-center mb-2">
                <label className="text-sm font-medium text-gray-700">Items</label>
                <button onClick={addLine} className="text-xs text-brand-600 hover:text-brand-800 flex items-center gap-1"><Plus size={12} /> Add item</button>
              </div>
              <div className="space-y-2 max-h-48 overflow-y-auto">
                {orderLines.map((line, idx) => (
                  <div key={idx} className="flex items-center gap-2">
                    <select value={line.menuItemId} onChange={e => updateLine(idx, 'menuItemId', e.target.value)} className="input-field flex-1">
                      <option value="">Select item...</option>
                      {allMenuItems.filter(m => m.isAvailable).map(m => <option key={m.id} value={m.id}>{m.name} — {formatMoney(m.price)}</option>)}
                    </select>
                    <div className="flex items-center gap-1">
                      <button onClick={() => updateLine(idx, 'quantity', Math.max(1, line.quantity - 1))} className="p-1 text-gray-400 hover:text-gray-600"><Minus size={14} /></button>
                      <input type="number" min="1" value={line.quantity} onChange={e => updateLine(idx, 'quantity', parseInt(e.target.value) || 1)} className="input-field w-14 text-center" />
                      <button onClick={() => updateLine(idx, 'quantity', line.quantity + 1)} className="p-1 text-gray-400 hover:text-gray-600"><Plus size={14} /></button>
                    </div>
                    {orderLines.length > 1 && (
                      <button onClick={() => removeLine(idx)} className="p-1 text-red-400 hover:text-red-600"><X size={14} /></button>
                    )}
                  </div>
                ))}
              </div>
            </div>

            <div className="flex justify-end gap-3 pt-2">
              <button onClick={() => setShowCreate(false)} className="btn-secondary">Cancel</button>
              <button
                onClick={handlePlaceOrder}
                disabled={
                  actionLoading
                  || (orderForm.paymentMethod !== '' && !['cash', 'bank_transfer'].includes(orderForm.paymentMethod)
                    && (collectionOptionsLoading || !!collectionOptionsError || !canCollectPaymentMethod))
                  || (fulfillmentType === 'DineIn'
                    && (tablesLoading || !!tablesError || !(diningTables ?? []).some(table => table.status === 'Available')))
                  || (fulfillmentType === 'Delivery' && !deliveryAddress.street.trim())
                }
                className="btn-primary"
              >
                {actionLoading ? 'Placing...' : orderForm.paymentMethod !== '' && !isManualPaymentMethod ? 'Create order & continue to collection' : 'Create order & collect payment'}
              </button>
            </div>
          </div>
          )}
        </Modal>
      )}
    </div>
  );
}
