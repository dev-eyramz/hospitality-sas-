import { useCallback, useEffect, useState } from 'react';
import { Check, Plus, RefreshCw } from 'lucide-react';
import {
  customersApi,
  financeApi,
  suppliersApi,
  type CustomerDto,
  type FinanceAccountDto,
  type FinanceBankAccountDto,
  type FinanceBankReconciliationDto,
  type FinanceInvoiceDto,
  type FinanceSettingsDto,
  type PurchaseOrderDto,
  type SupplierDto,
  type VenueDto,
} from '../../lib/services';
import { EmptyState, LoadingSpinner } from '../../components/shared';

type Props = {
  accounts: FinanceAccountDto[];
  currencies: { code: string; name: string; minorUnits: string }[];
  settings: FinanceSettingsDto | null;
  venues: VenueDto[];
  selectedVenueId: string;
};

type InvoiceForm = {
  partyId: string;
  invoiceNumber: string;
  invoiceDate: string;
  currencyCode: string;
  subtotal: string;
  tax: string;
  subledgerAccountId: string;
  operationAccountId: string;
  taxAccountId: string;
  dueDate: string;
  memo: string;
};

type SettlementForm = {
  bankAccountId: string;
  invoiceAmount: string;
  amount: string;
  transactionDate: string;
  paymentMethod: string;
  reference: string;
};

type ReconciliationForm = {
  bankAccountId: string;
  statementFrom: string;
  statementTo: string;
  openingBalance: string;
  closingBalance: string;
};

type StatementTransactionForm = {
  transactionDate: string;
  description: string;
  amount: string;
  externalReference: string;
};

function localDate() {
  const date = new Date();
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

const emptyInvoiceForm = (currencyCode: string): InvoiceForm => ({
  partyId: '',
  invoiceNumber: '',
  invoiceDate: localDate(),
  currencyCode,
  subtotal: '',
  tax: '0',
  subledgerAccountId: '',
  operationAccountId: '',
  taxAccountId: '',
  dueDate: '',
  memo: '',
});

const emptySettlement = (): SettlementForm => ({
  bankAccountId: '',
  invoiceAmount: '',
  amount: '',
  transactionDate: localDate(),
  paymentMethod: '',
  reference: '',
});

export function FinanceWorkflows({ accounts, currencies, settings, venues, selectedVenueId }: Props) {
  const defaultCurrencyCode = settings?.baseCurrencyCode ?? '';
  const [section, setSection] = useState<'ar' | 'ap' | 'bank'>('ar');
  const [customers, setCustomers] = useState<CustomerDto[]>([]);
  const [suppliers, setSuppliers] = useState<SupplierDto[]>([]);
  const [purchaseOrders, setPurchaseOrders] = useState<PurchaseOrderDto[]>([]);
  const [selectedApPurchaseOrderId, setSelectedApPurchaseOrderId] = useState('');
  const [arInvoices, setArInvoices] = useState<FinanceInvoiceDto[]>([]);
  const [apInvoices, setApInvoices] = useState<FinanceInvoiceDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<FinanceBankAccountDto[]>([]);
  const [reconciliations, setReconciliations] = useState<FinanceBankReconciliationDto[]>([]);
  const [selectedReconciliation, setSelectedReconciliation] = useState<FinanceBankReconciliationDto | null>(null);
  const [selectedReconciliationId, setSelectedReconciliationId] = useState<string | null>(null);
  const [matchOptions, setMatchOptions] = useState<Record<string, {
    id: string; journalDate: string; description: string | null; code: string; name: string;
    debit: number; credit: number; transactionCurrencyCode: string | null; transactionAmount: number | null;
  }[]>>({});
  const [selectedMatches, setSelectedMatches] = useState<Record<string, string>>({});
  const [arForm, setArForm] = useState<InvoiceForm>(emptyInvoiceForm(defaultCurrencyCode));
  const [apForm, setApForm] = useState<InvoiceForm>(emptyInvoiceForm(defaultCurrencyCode));
  const [editingApDraftId, setEditingApDraftId] = useState<string | null>(null);
  const [settlementForm, setSettlementForm] = useState<SettlementForm>(emptySettlement());
  const [settlementInvoiceId, setSettlementInvoiceId] = useState<string | null>(null);
  const [settlementType, setSettlementType] = useState<'ar' | 'ap'>('ar');
  const [bankAccountForm, setBankAccountForm] = useState({
    name: '', glAccountId: '', accountNumberMask: '', currencyCode: defaultCurrencyCode,
    openingBalance: '0',
  });
  const [reconciliationForm, setReconciliationForm] = useState<ReconciliationForm>({
    bankAccountId: '', statementFrom: '', statementTo: '', openingBalance: '', closingBalance: '',
  });
  const [statementForm, setStatementForm] = useState<StatementTransactionForm>({
    transactionDate: localDate(), description: '', amount: '', externalReference: '',
  });
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(async () => {
    setError(null);
    try {
      const [customerPage, supplierPage, purchaseOrderPage, arRows, apRows, bankRows, reconciliationRows] = await Promise.all([
        customersApi.list({ page: 1, pageSize: 100 }),
        suppliersApi.listSuppliers(true, { page: 1, pageSize: 100 }),
        suppliersApi.listPurchaseOrders({ status: 'Received', page: 1, pageSize: 100 }),
        financeApi.arInvoices(),
        financeApi.apInvoices(),
        financeApi.bankAccounts(),
        financeApi.bankReconciliations(),
      ]);
      setCustomers(customerPage.items);
      setSuppliers(supplierPage.items);
      setPurchaseOrders(purchaseOrderPage.items);
      setArInvoices(arRows);
      setApInvoices(apRows);
      setBankAccounts(bankRows);
      setReconciliations(reconciliationRows);
      if (selectedReconciliationId) {
        const detail = await financeApi.bankReconciliation(selectedReconciliationId);
        setSelectedReconciliation(detail);
      }
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Finance workflows could not be loaded.');
    } finally {
      setLoading(false);
    }
  }, [selectedReconciliationId]);

  useEffect(() => { void load(); }, [load]);

  useEffect(() => {
    if (!defaultCurrencyCode) return;
    setArForm(form => ({ ...form, currencyCode: form.currencyCode || defaultCurrencyCode }));
    setApForm(form => ({ ...form, currencyCode: form.currencyCode || defaultCurrencyCode }));
    setBankAccountForm(form => ({ ...form, currencyCode: form.currencyCode || defaultCurrencyCode }));
  }, [defaultCurrencyCode]);

  useEffect(() => {
    if (selectedApPurchaseOrderId &&
        !purchaseOrders.some(order =>
          order.id === selectedApPurchaseOrderId &&
          (!selectedVenueId || order.venueId === selectedVenueId))) {
      setSelectedApPurchaseOrderId('');
      setApForm(form => ({ ...form, operationAccountId: '' }));
    }
  }, [purchaseOrders, selectedVenueId, selectedApPurchaseOrderId]);

  const runAction = async (action: () => Promise<unknown>, message: string) => {
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      setNotice(message);
      await load();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Finance operation failed.');
    } finally {
      setSaving(false);
    }
  };

  const activeBankAccounts = bankAccounts.filter(account => account.isActive);
  const availablePurchaseOrders = purchaseOrders.filter(order =>
    !selectedVenueId || order.venueId === selectedVenueId);
  const availableAccounts = accounts.filter(account =>
    account.isActive && (account.venueId === null || account.venueId === selectedVenueId));
  const accountsOfType = (type: string) => availableAccounts.filter(account => account.accountType === type);

  const createInvoice = (type: 'ar' | 'ap') => runAction(async () => {
    const form = type === 'ar' ? arForm : apForm;
    if (!form.currencyCode) throw new Error('Select a supported currency before creating the invoice.');
    const linkedPurchaseOrder = type === 'ap'
      ? availablePurchaseOrders.find(order => order.id === selectedApPurchaseOrderId)
      : undefined;
    if (type === 'ap' && selectedApPurchaseOrderId && !linkedPurchaseOrder)
      throw new Error('The selected purchase order is no longer available. Refresh and select it again.');
    const data = {
      idempotencyKey: crypto.randomUUID(),
      partyId: form.partyId,
      venueId: linkedPurchaseOrder?.venueId ?? (selectedVenueId || null),
      invoiceNumber: form.invoiceNumber.trim(),
      currencyCode: form.currencyCode,
      invoiceDate: form.invoiceDate,
      subtotal: Number(form.subtotal),
      tax: Number(form.tax || 0),
      subledgerAccountId: form.subledgerAccountId || null,
      operationAccountId: form.operationAccountId,
      taxAccountId: form.taxAccountId || null,
      dueDate: form.dueDate || null,
      memo: form.memo.trim() || null,
    };
    if (type === 'ar') {
      await financeApi.createArInvoice({
        idempotencyKey: data.idempotencyKey, customerId: data.partyId, venueId: data.venueId,
        invoiceNumber: data.invoiceNumber, currencyCode: data.currencyCode, invoiceDate: data.invoiceDate,
        subtotal: data.subtotal, tax: data.tax, receivableAccountId: data.subledgerAccountId,
        revenueAccountId: data.operationAccountId, taxAccountId: data.taxAccountId,
        dueDate: data.dueDate, memo: data.memo,
      });
      setArForm(emptyInvoiceForm(defaultCurrencyCode));
    } else {
      const payload = {
        supplierId: data.partyId, venueId: data.venueId,
        invoiceNumber: data.invoiceNumber, currencyCode: data.currencyCode, invoiceDate: data.invoiceDate,
        subtotal: data.subtotal, tax: data.tax, payableAccountId: data.subledgerAccountId,
        expenseAccountId: data.operationAccountId, taxAccountId: data.taxAccountId,
        dueDate: data.dueDate, memo: data.memo, purchaseOrderId: linkedPurchaseOrder?.id ?? null,
      };
      if (editingApDraftId) {
        await financeApi.updateDraftApInvoice(editingApDraftId, payload);
        setEditingApDraftId(null);
      } else {
        await financeApi.createApInvoice({ idempotencyKey: data.idempotencyKey, ...payload });
      }
      setApForm(emptyInvoiceForm(defaultCurrencyCode));
      setSelectedApPurchaseOrderId('');
    }
  }, `${type === 'ar' ? 'AR invoice posted.' : editingApDraftId ? 'Draft AP invoice updated.' : 'AP invoice posted.'}`);

  const editApDraft = (invoice: FinanceInvoiceDto) => runAction(async () => {
    const detail = await financeApi.apInvoice(invoice.id);
    setEditingApDraftId(invoice.id);
    setSelectedApPurchaseOrderId(detail.purchaseOrderId ?? '');
    setApForm({
      partyId: detail.supplierId ?? '',
      invoiceNumber: detail.invoiceNumber ?? '',
      currencyCode: detail.currencyCode ?? defaultCurrencyCode,
      invoiceDate: detail.invoiceDate ?? localDate(),
      subtotal: String(detail.subtotal ?? ''),
      tax: String(detail.tax ?? 0),
      subledgerAccountId: detail.payableAccountId ?? '',
      operationAccountId: detail.expenseAccountId ?? '',
      taxAccountId: detail.taxAccountId ?? '',
      dueDate: detail.dueDate ?? '',
      memo: '',
    });
  }, 'Draft AP invoice loaded for editing.');

  const postApDraft = (invoice: FinanceInvoiceDto) => runAction(async () => {
    await financeApi.postDraftApInvoice(invoice.id);
    if (editingApDraftId === invoice.id) {
      setEditingApDraftId(null);
      setApForm(emptyInvoiceForm(defaultCurrencyCode));
      setSelectedApPurchaseOrderId('');
    }
  }, 'Draft AP invoice posted.');

  const settleInvoice = () => {
    if (!settlementInvoiceId) return;
    return runAction(async () => {
      const data = {
        idempotencyKey: crypto.randomUUID(),
        bankAccountId: settlementForm.bankAccountId,
        invoiceAmount: Number(settlementForm.invoiceAmount),
        amount: Number(settlementForm.amount),
        transactionDate: settlementForm.transactionDate,
        paymentMethod: settlementForm.paymentMethod.trim() || null,
        reference: settlementForm.reference.trim() || null,
      };
      if (settlementType === 'ar')
        await financeApi.receiveArPayment(settlementInvoiceId, data);
      else
        await financeApi.payApInvoice(settlementInvoiceId, data);
      setSettlementInvoiceId(null);
      setSettlementForm(emptySettlement());
    }, settlementType === 'ar' ? 'Customer receipt posted.' : 'Supplier payment posted.');
  };

  const createBankAccount = () => runAction(async () => {
    if (!bankAccountForm.currencyCode) throw new Error('Select a supported currency before creating the bank account.');
    await financeApi.createBankAccount({
      venueId: selectedVenueId || null,
      glAccountId: bankAccountForm.glAccountId,
      name: bankAccountForm.name.trim(),
      accountNumberMask: bankAccountForm.accountNumberMask.trim() || null,
      currencyCode: bankAccountForm.currencyCode,
      openingBalance: Number(bankAccountForm.openingBalance),
    });
    setBankAccountForm({
      name: '', glAccountId: '', accountNumberMask: '',
      currencyCode: defaultCurrencyCode, openingBalance: '0',
    });
  }, 'Bank account created.');

  const createReconciliation = () => runAction(async () => {
    const result = await financeApi.createBankReconciliation({
      bankAccountId: reconciliationForm.bankAccountId,
      statementFrom: reconciliationForm.statementFrom,
      statementTo: reconciliationForm.statementTo,
      openingBalance: Number(reconciliationForm.openingBalance),
      closingBalance: Number(reconciliationForm.closingBalance),
    });
    const detail = await financeApi.bankReconciliation(result.id);
    setSelectedReconciliationId(result.id);
    setSelectedReconciliation(detail);
    setStatementForm({ transactionDate: detail.statementFrom, description: '', amount: '', externalReference: '' });
    setReconciliationForm({
      bankAccountId: '', statementFrom: '', statementTo: '', openingBalance: '', closingBalance: '',
    });
  }, 'Bank reconciliation created.');

  const importTransaction = () => {
    if (!selectedReconciliation) return;
    return runAction(async () => {
      await financeApi.importBankTransaction(selectedReconciliation.id, {
        idempotencyKey: crypto.randomUUID(),
        transactionDate: statementForm.transactionDate,
        description: statementForm.description.trim() || null,
        amount: Number(statementForm.amount),
        externalReference: statementForm.externalReference.trim() || null,
      });
      setStatementForm(form => ({ ...form, description: '', amount: '', externalReference: '' }));
    }, 'Statement transaction imported.');
  };

  const loadMatchOptions = async (transactionId: string) => {
    setError(null);
    try {
      const options = await financeApi.bankTransactionMatchOptions(transactionId);
      setMatchOptions(current => ({ ...current, [transactionId]: options }));
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Matching journal lines could not be loaded.');
    }
  };

  const matchTransaction = (transactionId: string) => {
    const journalLineId = selectedMatches[transactionId];
    if (!journalLineId) return;
    return runAction(
      () => financeApi.matchBankTransaction(transactionId, journalLineId),
      'Bank transaction matched.',
    );
  };

  const selectReconciliation = async (id: string) => {
    setError(null);
    try {
      setSelectedReconciliationId(id);
      setSelectedReconciliation(await financeApi.bankReconciliation(id));
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Bank reconciliation could not be loaded.');
    }
  };

  const sectionTabs: { id: typeof section; label: string }[] = [
    { id: 'ar', label: 'Accounts receivable' },
    { id: 'ap', label: 'Accounts payable' },
    { id: 'bank', label: 'Bank reconciliation' },
  ];

  if (loading) return <LoadingSpinner message="Loading AR, AP, and bank workflows..." />;

  return (
    <section className="space-y-5">
      {error && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}
      {notice && <div role="status" className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-700">{notice}</div>}
      <nav className="flex flex-wrap gap-2">
        {sectionTabs.map(item => (
          <button key={item.id} type="button" onClick={() => setSection(item.id)}
            className={`rounded-lg px-3 py-2 text-sm font-medium ${section === item.id ? 'bg-gray-900 text-white' : 'bg-gray-100 text-gray-700 hover:bg-gray-200'}`}>
            {item.label}
          </button>
        ))}
        <button type="button" className="btn-secondary ml-auto" disabled={saving} onClick={() => void load()}>
          <RefreshCw size={15} className="mr-1 inline" />Refresh
        </button>
      </nav>

      {section === 'ar' && (
        <div className="space-y-5">
          <InvoiceEditor
            type="ar" form={arForm} onChange={setArForm} onSubmit={() => createInvoice('ar')}
            parties={customers.map(customer => ({ id: customer.id, name: `${customer.firstName} ${customer.lastName}` }))}
            accounts={availableAccounts} currencies={currencies} venues={venues} selectedVenueId={selectedVenueId}
            basis={settings?.accountingBasis ?? 'Accrual'} saving={saving}
          />
          <InvoiceTable
            type="ar" invoices={arInvoices}
            parties={customers.map(customer => ({ id: customer.id, name: `${customer.firstName} ${customer.lastName}` }))}
            saving={saving} onSettle={invoice => {
              setSettlementInvoiceId(invoice.id);
              setSettlementType('ar');
              setSettlementForm({ ...emptySettlement(), invoiceAmount: String(invoice.balance) });
            }}
          />
          {settlementType === 'ar' && settlementInvoiceId && (
            <SettlementEditor invoice={arInvoices.find(item => item.id === settlementInvoiceId)!}
              bankAccounts={activeBankAccounts} form={settlementForm} onChange={setSettlementForm}
              onSubmit={settleInvoice} saving={saving} />
          )}
        </div>
      )}

      {section === 'ap' && (
        <div className="space-y-5">
          {editingApDraftId && (
            <div className="rounded-lg border border-amber-200 bg-amber-50 px-4 py-3 text-sm text-amber-800">
              Editing draft AP invoice. Assign GL accounts, review totals, then save draft or post it from the table.
              <button className="ml-3 font-medium underline" onClick={() => { setEditingApDraftId(null); setApForm(emptyInvoiceForm(defaultCurrencyCode)); setSelectedApPurchaseOrderId(''); }}>Cancel edit</button>
            </div>
          )}
          <InvoiceEditor
            type="ap" form={apForm}
            onChange={form => {
              const supplierChanged = form.partyId !== apForm.partyId;
              if (supplierChanged) {
                setSelectedApPurchaseOrderId('');
              }
              setApForm(supplierChanged ? { ...form, operationAccountId: '' } : form);
            }}
            onSubmit={() => createInvoice('ap')}
            parties={suppliers.map(supplier => ({ id: supplier.id, name: supplier.name }))}
            accounts={availableAccounts} currencies={currencies} venues={venues} selectedVenueId={selectedVenueId}
            basis={settings?.accountingBasis ?? 'Accrual'} saving={saving}
            purchaseOrders={availablePurchaseOrders}
            purchaseOrderId={selectedApPurchaseOrderId}
            onPurchaseOrderChange={id => {
              setSelectedApPurchaseOrderId(id);
              const purchaseOrder = availablePurchaseOrders.find(order => order.id === id);
              setApForm(form => ({
                ...form,
                partyId: purchaseOrder?.supplierId ?? form.partyId,
                subtotal: purchaseOrder ? String(purchaseOrder.totalCost) : form.subtotal,
                currencyCode: purchaseOrder
                  ? settings?.baseCurrencyCode ?? form.currencyCode
                  : form.currencyCode,
                operationAccountId: '',
              }));
            }}
            title={editingApDraftId ? 'Edit draft AP invoice' : undefined}
            submitLabel={editingApDraftId ? 'Save draft AP' : undefined}
          />
          <InvoiceTable
            type="ap" invoices={apInvoices}
            parties={suppliers.map(supplier => ({ id: supplier.id, name: supplier.name }))}
            saving={saving} onSettle={invoice => {
              setSettlementInvoiceId(invoice.id);
              setSettlementType('ap');
              setSettlementForm({ ...emptySettlement(), invoiceAmount: String(invoice.balance) });
            }}
            onEditDraft={invoice => { void editApDraft(invoice); }}
            onPostDraft={invoice => { void postApDraft(invoice); }}
          />
          {settlementType === 'ap' && settlementInvoiceId && (
            <SettlementEditor invoice={apInvoices.find(item => item.id === settlementInvoiceId)!}
              bankAccounts={activeBankAccounts} form={settlementForm} onChange={setSettlementForm}
              onSubmit={settleInvoice} saving={saving} />
          )}
        </div>
      )}

      {section === 'bank' && (
        <div className="space-y-5">
          <div className="card space-y-3 p-5">
            <h2 className="font-semibold">Configure bank account</h2>
            <div className="grid gap-3 md:grid-cols-6">
              <input className="input-field" placeholder="Account name" value={bankAccountForm.name} onChange={event => setBankAccountForm(form => ({ ...form, name: event.target.value }))} />
              <select className="input-field" value={bankAccountForm.glAccountId} onChange={event => setBankAccountForm(form => ({ ...form, glAccountId: event.target.value }))}>
                <option value="">GL cash account</option>{accountsOfType('Asset').filter(account => account.normalBalance === 'Debit').map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
              </select>
              <input className="input-field" placeholder="Account mask (optional)" value={bankAccountForm.accountNumberMask} onChange={event => setBankAccountForm(form => ({ ...form, accountNumberMask: event.target.value }))} />
              <select required className="input-field" value={bankAccountForm.currencyCode} onChange={event => setBankAccountForm(form => ({ ...form, currencyCode: event.target.value }))}>
                <option value="">Select currency...</option>{currencies.map(currency => <option key={currency.code} value={currency.code}>{currency.code}</option>)}
              </select>
              <input className="input-field" type="number" step="0.0001" placeholder="Opening balance" value={bankAccountForm.openingBalance} onChange={event => setBankAccountForm(form => ({ ...form, openingBalance: event.target.value }))} />
              <button className="btn-primary" disabled={saving || !bankAccountForm.name.trim() || !bankAccountForm.glAccountId || !bankAccountForm.currencyCode} onClick={createBankAccount}><Plus size={15} className="mr-1 inline" />Add bank</button>
            </div>
          </div>
          <div className="card overflow-x-auto">
            <div className="border-b border-gray-100 p-5"><h2 className="font-semibold">Bank accounts</h2></div>
            <table className="w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-5 py-3">Account</th><th className="px-5 py-3">Currency</th><th className="px-5 py-3">Opening balance</th><th className="px-5 py-3">GL account</th><th className="px-5 py-3">Status</th></tr></thead>
              <tbody className="divide-y divide-gray-100">{bankAccounts.map(account => <tr key={account.id}>
                <td className="px-5 py-3">{account.name}{account.accountNumberMask ? ` · ${account.accountNumberMask}` : ''}</td>
                <td className="px-5 py-3">{account.currencyCode}</td><td className="px-5 py-3">{account.openingBalance.toFixed(4)}</td>
                <td className="px-5 py-3">{accounts.find(item => item.id === account.glAccountId)?.code ?? 'Unmapped'}</td>
                <td className="px-5 py-3">{account.isActive ? 'Active' : 'Inactive'}</td>
              </tr>)}</tbody>
            </table>
            {bankAccounts.length === 0 && <EmptyState title="No bank accounts" description="Map a tenant chart-of-accounts asset to enable settlement and reconciliation." />}
          </div>

          <div className="card space-y-3 p-5">
            <h2 className="font-semibold">Start statement reconciliation</h2>
            <div className="grid gap-3 md:grid-cols-6">
              <select className="input-field" value={reconciliationForm.bankAccountId} onChange={event => setReconciliationForm(form => ({ ...form, bankAccountId: event.target.value }))}>
                <option value="">Bank account</option>{activeBankAccounts.map(account => <option key={account.id} value={account.id}>{account.name} ({account.currencyCode})</option>)}
              </select>
              <input className="input-field" type="date" value={reconciliationForm.statementFrom} onChange={event => setReconciliationForm(form => ({ ...form, statementFrom: event.target.value }))} />
              <input className="input-field" type="date" value={reconciliationForm.statementTo} onChange={event => setReconciliationForm(form => ({ ...form, statementTo: event.target.value }))} />
              <input className="input-field" type="number" step="0.0001" placeholder="Opening balance" value={reconciliationForm.openingBalance} onChange={event => setReconciliationForm(form => ({ ...form, openingBalance: event.target.value }))} />
              <input className="input-field" type="number" step="0.0001" placeholder="Closing balance" value={reconciliationForm.closingBalance} onChange={event => setReconciliationForm(form => ({ ...form, closingBalance: event.target.value }))} />
              <button className="btn-primary" disabled={saving || !reconciliationForm.bankAccountId || !reconciliationForm.statementFrom || !reconciliationForm.statementTo} onClick={createReconciliation}>Start reconciliation</button>
            </div>
          </div>

          <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.3fr)]">
            <div className="card overflow-x-auto">
              <div className="border-b border-gray-100 p-5"><h2 className="font-semibold">Statements</h2></div>
              <table className="w-full text-left text-sm">
                <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-4 py-3">Period</th><th className="px-4 py-3">Account</th><th className="px-4 py-3">Status</th><th className="px-4 py-3">Open</th></tr></thead>
                <tbody className="divide-y divide-gray-100">{reconciliations.map(item => <tr key={item.id}>
                  <td className="px-4 py-3">{item.statementFrom} – {item.statementTo}</td>
                  <td className="px-4 py-3">{bankAccounts.find(account => account.id === item.bankAccountId)?.name ?? 'Bank'}</td>
                  <td className="px-4 py-3">{item.status}</td>
                  <td className="px-4 py-3"><button className="text-brand-700" onClick={() => void selectReconciliation(item.id)}>Review</button></td>
                </tr>)}</tbody>
              </table>
              {reconciliations.length === 0 && <EmptyState title="No statements" description="Start a statement reconciliation to import bank activity." />}
            </div>
            {selectedReconciliation && (
              <div className="card space-y-4 p-5">
                <div className="flex flex-wrap items-start justify-between gap-2">
                  <div><h2 className="font-semibold">Statement {selectedReconciliation.statementFrom} – {selectedReconciliation.statementTo}</h2>
                    <p className="text-sm text-gray-500">Opening {selectedReconciliation.openingBalance.toFixed(4)} · Closing {selectedReconciliation.closingBalance.toFixed(4)} · {selectedReconciliation.status}</p>
                  </div>
                  {selectedReconciliation.status === 'Draft' && <button className="btn-primary" disabled={saving} onClick={() => void runAction(() => financeApi.completeBankReconciliation(selectedReconciliation.id), 'Bank reconciliation completed.')}>Complete</button>}
                </div>
                {selectedReconciliation.status === 'Draft' && (
                  <div className="grid gap-2 sm:grid-cols-2">
                    <input className="input-field" type="date" value={statementForm.transactionDate} min={selectedReconciliation.statementFrom} max={selectedReconciliation.statementTo} onChange={event => setStatementForm(form => ({ ...form, transactionDate: event.target.value }))} />
                    <input className="input-field" type="number" step="0.0001" placeholder="Signed amount (+ deposit, - withdrawal)" value={statementForm.amount} onChange={event => setStatementForm(form => ({ ...form, amount: event.target.value }))} />
                    <input className="input-field" placeholder="Description" value={statementForm.description} onChange={event => setStatementForm(form => ({ ...form, description: event.target.value }))} />
                    <input className="input-field" placeholder="External reference" value={statementForm.externalReference} onChange={event => setStatementForm(form => ({ ...form, externalReference: event.target.value }))} />
                    <button className="btn-secondary sm:col-span-2" disabled={saving || !statementForm.transactionDate || !statementForm.amount || Number(statementForm.amount) === 0} onClick={importTransaction}>Import statement transaction</button>
                  </div>
                )}
                <div className="space-y-3">
                  {(selectedReconciliation.transactions ?? []).map(item => (
                    <div key={item.id} className="rounded-lg border border-gray-200 p-3">
                      <div className="flex flex-wrap justify-between gap-2 text-sm">
                        <span>{item.transactionDate} · {item.description || item.externalReference || 'Statement entry'}</span>
                        <strong>{item.amount.toFixed(4)}</strong>
                      </div>
                      {item.matchedJournalLineId ? <p className="mt-1 text-xs text-green-700">Matched journal line {item.matchedJournalLineId}</p> : selectedReconciliation.status === 'Draft' && (
                        <div className="mt-2 flex flex-wrap gap-2">
                          <button className="btn-ghost text-sm" disabled={saving} onClick={() => void loadMatchOptions(item.id)}>Find posted journal lines</button>
                          {(matchOptions[item.id]?.length ?? 0) > 0 ? (
                            <>
                              <select className="input-field min-w-64 flex-1" value={selectedMatches[item.id] ?? ''} onChange={event => setSelectedMatches(current => ({ ...current, [item.id]: event.target.value }))}>
                                <option value="">Select exact match</option>{(matchOptions[item.id] ?? []).map(option => <option key={option.id} value={option.id}>{option.journalDate} · {option.code} {option.name} · {option.transactionCurrencyCode ?? 'base'} {option.transactionAmount ?? (option.debit - option.credit)}</option>)}
                              </select>
                              <button className="btn-secondary" disabled={saving || !selectedMatches[item.id]} onClick={() => matchTransaction(item.id)}><Check size={14} className="mr-1 inline" />Match</button>
                            </>
                          ) : null}
                        </div>
                      )}
                    </div>
                  ))}
                </div>
              </div>
            )}
          </div>
        </div>
      )}
    </section>
  );
}

function InvoiceEditor({
  type, form, onChange, onSubmit, parties, accounts, currencies, venues, selectedVenueId, basis, saving,
  purchaseOrders = [], purchaseOrderId = '', onPurchaseOrderChange, submitLabel, title,
}: {
  type: 'ar' | 'ap';
  form: InvoiceForm;
  onChange: (form: InvoiceForm) => void;
  onSubmit: () => void;
  parties: { id: string; name: string }[];
  accounts: FinanceAccountDto[];
  currencies: Props['currencies'];
  venues: VenueDto[];
  selectedVenueId: string;
  basis: string;
  saving: boolean;
  purchaseOrders?: PurchaseOrderDto[];
  purchaseOrderId?: string;
  onPurchaseOrderChange?: (id: string) => void;
  submitLabel?: string;
  title?: string;
}) {
  const operationType = type === 'ar' ? 'Revenue' : purchaseOrderId ? 'Asset' : 'Expense';
  const subledgerType = type === 'ar' ? 'Asset' : 'Liability';
  const taxType = type === 'ar' ? 'Liability' : 'Asset';
  const accountOptions = (accountType: string) =>
    accounts.filter(account => account.accountType === accountType && account.isActive);
  const update = (key: keyof InvoiceForm, value: string) => onChange({ ...form, [key]: value });
  return (
    <div className="card space-y-4 p-5">
      <div>
        <h2 className="font-semibold">{title ?? `Create ${type.toUpperCase()} invoice`}</h2>
        <p className="text-xs text-gray-500">{basis} basis · FX uses the approved rate effective on the invoice date.</p>
      </div>
      <div className="grid gap-3 md:grid-cols-4">
        <select className="input-field" value={form.partyId} onChange={event => update('partyId', event.target.value)}>
          <option value="">{type === 'ar' ? 'Customer' : 'Supplier'}</option>
          {parties.map(party => <option key={party.id} value={party.id}>{party.name}</option>)}
        </select>
        <input className="input-field" placeholder="Invoice number" value={form.invoiceNumber} onChange={event => update('invoiceNumber', event.target.value)} />
        <input className="input-field" type="date" value={form.invoiceDate} onChange={event => update('invoiceDate', event.target.value)} />
        {type === 'ap' && (
          <select className="input-field" aria-label="Received purchase order" value={purchaseOrderId}
            onChange={event => onPurchaseOrderChange?.(event.target.value)}>
            <option value="">No purchase order link</option>
            {purchaseOrders.map(order => (
              <option key={order.id} value={order.id}>
                {order.supplierName} · {order.totalCost.toFixed(2)} · {order.id.slice(0, 8)}
              </option>
            ))}
          </select>
        )}
        <select required className="input-field" value={form.currencyCode} disabled={Boolean(purchaseOrderId)} onChange={event => update('currencyCode', event.target.value)}>
          <option value="">Select currency...</option>
          {currencies.map(currency => <option key={currency.code} value={currency.code}>{currency.code} — {currency.name}</option>)}
        </select>
        <input className="input-field" type="number" min="0.0001" step="0.0001" placeholder="Subtotal" value={form.subtotal} disabled={Boolean(purchaseOrderId)} onChange={event => update('subtotal', event.target.value)} />
        <input className="input-field" type="number" min="0" step="0.0001" placeholder="Tax" value={form.tax} onChange={event => update('tax', event.target.value)} />
        <input className="input-field" type="date" aria-label="Due date" value={form.dueDate} onChange={event => update('dueDate', event.target.value)} />
        <input className="input-field" placeholder="Memo (optional)" value={form.memo} onChange={event => update('memo', event.target.value)} />
        <select className="input-field" value={form.operationAccountId} onChange={event => update('operationAccountId', event.target.value)}>
          <option value="">{type === 'ap' && purchaseOrderId ? 'Inventory asset account' : `${operationType} account`}</option>{accountOptions(operationType).map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
        </select>
        {basis === 'Accrual' && (
          <select className="input-field" value={form.subledgerAccountId} onChange={event => update('subledgerAccountId', event.target.value)}>
            <option value="">{type === 'ar' ? 'Receivable account' : 'Payable account'}</option>{accountOptions(subledgerType).map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
          </select>
        )}
        {Number(form.tax) > 0 && (
          <select className="input-field" value={form.taxAccountId} onChange={event => update('taxAccountId', event.target.value)}>
            <option value="">{type === 'ar' ? 'Tax payable account' : 'Recoverable tax account'}</option>{accountOptions(taxType).map(account => <option key={account.id} value={account.id}>{account.code} — {account.name}</option>)}
          </select>
        )}
        <button className="btn-primary" disabled={saving || !form.partyId || !form.invoiceNumber.trim() || !form.currencyCode || !form.subtotal || !form.operationAccountId || (basis === 'Accrual' && !form.subledgerAccountId) || (Number(form.tax) > 0 && !form.taxAccountId)} onClick={onSubmit}>
          <Plus size={15} className="mr-1 inline" />{submitLabel ?? 'Create invoice'}
        </button>
      </div>
      {selectedVenueId && <p className="text-xs text-gray-500">Posting venue: {venues.find(venue => venue.id === selectedVenueId)?.name ?? selectedVenueId}</p>}
    </div>
  );
}

function InvoiceTable({
  type, invoices, parties, saving, onSettle, onEditDraft, onPostDraft,
}: {
  type: 'ar' | 'ap';
  invoices: FinanceInvoiceDto[];
  parties: { id: string; name: string }[];
  saving: boolean;
  onSettle: (invoice: FinanceInvoiceDto) => void;
  onEditDraft?: (invoice: FinanceInvoiceDto) => void;
  onPostDraft?: (invoice: FinanceInvoiceDto) => void;
}) {
  const open = invoices.filter(invoice => invoice.balance > 0 && invoice.status !== 'Voided');
  return (
    <div className="card overflow-x-auto">
      <div className="border-b border-gray-100 p-5"><h2 className="font-semibold">{type === 'ar' ? 'Customer invoices' : 'Supplier invoices'}</h2></div>
      <table className="w-full text-left text-sm">
        <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-4 py-3">Number</th>{type === 'ap' && <th className="px-4 py-3">Purchase order</th>}<th className="px-4 py-3">Party</th><th className="px-4 py-3">Date / due</th><th className="px-4 py-3">Total</th><th className="px-4 py-3">Balance</th><th className="px-4 py-3">Status</th><th className="px-4 py-3">Action</th></tr></thead>
        <tbody className="divide-y divide-gray-100">{invoices.map(invoice => <tr key={invoice.id}>
          <td className="px-4 py-3 font-medium">{invoice.invoiceNumber}</td>
          {type === 'ap' && <td className="px-4 py-3">{invoice.purchaseOrderId?.slice(0, 8) ?? '—'}</td>}
          <td className="px-4 py-3">{parties.find(party => party.id === (type === 'ar' ? invoice.customerId : invoice.supplierId))?.name ?? '—'}</td>
          <td className="px-4 py-3">{invoice.invoiceDate}{invoice.dueDate ? ` / ${invoice.dueDate}` : ''}</td>
          <td className="px-4 py-3">{invoice.total.toFixed(4)} {invoice.currencyCode}</td>
          <td className="px-4 py-3">{invoice.balance.toFixed(4)} {invoice.currencyCode}</td>
          <td className="px-4 py-3">{invoice.status}</td>
          <td className="px-4 py-3">
            <div className="flex gap-3">
              {invoice.balance > 0 && invoice.status !== 'Draft' && <button className="text-xs font-medium text-brand-700" disabled={saving} onClick={() => onSettle(invoice)}>{type === 'ar' ? 'Receive' : 'Pay'}</button>}
              {type === 'ap' && invoice.status === 'Draft' && onEditDraft && <button className="text-xs font-medium text-brand-700" disabled={saving} onClick={() => onEditDraft(invoice)}>Edit</button>}
              {type === 'ap' && invoice.status === 'Draft' && onPostDraft && <button className="text-xs font-medium text-green-700" disabled={saving} onClick={() => onPostDraft(invoice)}>Post</button>}
            </div>
          </td>
        </tr>)}</tbody>
      </table>
      {open.length === 0 && <EmptyState title={type === 'ar' ? 'No open customer invoices' : 'No open supplier invoices'} description="Create an invoice to record a receivable or payable." />}
    </div>
  );
}

function SettlementEditor({
  invoice, bankAccounts, form, onChange, onSubmit, saving,
}: {
  invoice: FinanceInvoiceDto;
  bankAccounts: FinanceBankAccountDto[];
  form: SettlementForm;
  onChange: (form: SettlementForm) => void;
  onSubmit: () => void;
  saving: boolean;
}) {
  const bank = bankAccounts.find(account => account.id === form.bankAccountId);
  return (
    <div className="card space-y-3 p-5">
      <h2 className="font-semibold">Settle invoice {invoice.invoiceNumber}</h2>
      <p className="text-sm text-gray-500">Outstanding {invoice.balance.toFixed(4)} {invoice.currencyCode}. Enter the amount received/paid in the selected bank account currency.</p>
      <div className="grid gap-3 md:grid-cols-5">
        <input className="input-field" type="number" min="0.0001" step="0.0001" placeholder={`Applied (${invoice.currencyCode})`} value={form.invoiceAmount} onChange={event => onChange({ ...form, invoiceAmount: event.target.value })} />
        <select className="input-field" value={form.bankAccountId} onChange={event => onChange({ ...form, bankAccountId: event.target.value })}>
          <option value="">Bank account</option>{bankAccounts.map(account => <option key={account.id} value={account.id}>{account.name} ({account.currencyCode})</option>)}
        </select>
        <input className="input-field" type="number" min="0.0001" step="0.0001" placeholder={bank ? `Amount (${bank.currencyCode})` : 'Amount'} value={form.amount} onChange={event => onChange({ ...form, amount: event.target.value })} />
        <input className="input-field" type="date" value={form.transactionDate} onChange={event => onChange({ ...form, transactionDate: event.target.value })} />
        <input className="input-field" placeholder="Method (optional)" value={form.paymentMethod} onChange={event => onChange({ ...form, paymentMethod: event.target.value })} />
        <input className="input-field" placeholder="Reference (optional)" value={form.reference} onChange={event => onChange({ ...form, reference: event.target.value })} />
      </div>
      <button className="btn-primary" disabled={saving || !form.bankAccountId || !form.invoiceAmount || Number(form.invoiceAmount) <= 0 || !form.amount || Number(form.amount) <= 0} onClick={onSubmit}>Post settlement</button>
    </div>
  );
}
