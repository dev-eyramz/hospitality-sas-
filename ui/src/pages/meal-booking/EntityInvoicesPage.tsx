import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ArrowLeft, FileText, RefreshCw } from 'lucide-react';
import { confirmAction, showError } from '../../components/shared';
import { api } from '../../lib/api';
import type { ContractEntity, ContractInvoice } from '../../lib/mealBookingTypes';

function localDate(date: Date) {
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

export function EntityInvoicesPage() {
  const { entityId } = useParams<{ entityId: string }>();
  const [entity, setEntity] = useState<ContractEntity | null>(null);
  const [invoices, setInvoices] = useState<ContractInvoice[]>([]);
  const [loading, setLoading] = useState(true);
  const [generating, setGenerating] = useState(false);
  const [periodFrom, setPeriodFrom] = useState(() => localDate(new Date(new Date().getFullYear(), new Date().getMonth(), 1)));
  const [periodTo, setPeriodTo] = useState(() => localDate(new Date()));
  const [dueDate, setDueDate] = useState(() => localDate(new Date(Date.now() + 14 * 24 * 60 * 60 * 1000)));
  const [payingInvoiceId, setPayingInvoiceId] = useState<string | null>(null);
  const [paymentReference, setPaymentReference] = useState('');

  useEffect(() => {
    if (entityId) void load();
  }, [entityId]);

  async function load() {
    setLoading(true);
    try {
      const [entityData, invoiceData] = await Promise.all([
        api.get<ContractEntity>(`/meal-booking/entities/${entityId}`),
        api.get<ContractInvoice[]>(`/meal-booking/entities/${entityId}/invoices`),
      ]);
      setEntity(entityData);
      setInvoices(invoiceData);
    } catch (error) {
      showError(`Could not load contract invoices: ${error instanceof Error ? error.message : 'Please try again.'}`);
    } finally {
      setLoading(false);
    }
  }

  async function generateInvoice(event: React.FormEvent) {
    event.preventDefault();
    if (!entityId) return;
    setGenerating(true);
    try {
      await api.post(`/meal-booking/entities/${entityId}/invoices/generate`, {
        periodFrom,
        periodTo,
        dueDate,
      });
      await load();
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not generate invoice.');
    } finally {
      setGenerating(false);
    }
  }

  async function markPaid(invoiceId: string) {
    if (!entityId || !paymentReference.trim()) return;
    try {
      await api.post(`/meal-booking/entities/${entityId}/invoices/${invoiceId}/mark-paid`, {
        paymentReference: paymentReference.trim(),
      });
      setPayingInvoiceId(null);
      setPaymentReference('');
      await load();
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not record invoice payment.');
    }
  }

  async function cancelInvoice(invoice: ContractInvoice) {
    if (!entityId || !await confirmAction(`Cancel invoice ${invoice.invoiceNumber}? Its orders will become available for a new invoice.`)) return;
    try {
      await api.post(`/meal-booking/entities/${entityId}/invoices/${invoice.id}/cancel`);
      await load();
    } catch (error) {
      showError(error instanceof Error ? error.message : 'Could not cancel invoice.');
    }
  }

  if (loading) return <div className="flex justify-center p-10"><RefreshCw className="animate-spin text-blue-600" /></div>;

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <Link to="/meal-booking" className="text-gray-400 hover:text-gray-600"><ArrowLeft className="h-5 w-5" /></Link>
        <div>
          <h1 className="text-2xl font-bold">Postpaid Invoices</h1>
          <p className="text-sm text-gray-500">{entity?.name ?? 'Contract entity'}</p>
        </div>
      </div>

      <div className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
        Invoices are generated from uninvoiced Postpaid orders. Recording payment only updates the invoice record; no payment is automatically collected.
      </div>

      {entity?.billingMode.toUpperCase() !== 'POSTPAID' ? (
        <div className="rounded-xl border bg-white p-6 text-sm text-gray-600">Invoices are only available for Postpaid contracts. This entity is configured for {entity?.billingMode ?? 'an unknown billing mode'}.</div>
      ) : (
        <form onSubmit={generateInvoice} className="grid gap-4 rounded-xl border bg-white p-5 md:grid-cols-4 md:items-end">
          <label className="text-sm font-medium text-gray-700">Period from
            <input required type="date" value={periodFrom} max={periodTo} onChange={event => setPeriodFrom(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
          </label>
          <label className="text-sm font-medium text-gray-700">Period to
            <input required type="date" value={periodTo} min={periodFrom} onChange={event => setPeriodTo(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
          </label>
          <label className="text-sm font-medium text-gray-700">Due date
            <input required type="date" value={dueDate} min={localDate(new Date())} onChange={event => setDueDate(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
          </label>
          <button type="submit" disabled={generating} className="flex items-center justify-center gap-2 rounded-lg bg-blue-600 px-4 py-2 text-sm font-medium text-white hover:bg-blue-700 disabled:opacity-50">
            <FileText size={16} /> {generating ? 'Generating…' : 'Generate Invoice'}
          </button>
        </form>
      )}

      <div className="overflow-x-auto rounded-xl border bg-white">
        <table className="w-full text-sm">
          <thead className="bg-gray-50 text-left text-xs uppercase text-gray-500"><tr>
            <th className="px-4 py-3">Invoice</th><th className="px-4 py-3">Period</th><th className="px-4 py-3">Due</th><th className="px-4 py-3 text-right">Amount</th><th className="px-4 py-3">Status</th><th className="px-4 py-3">Payment reference</th><th className="px-4 py-3 text-right">Actions</th>
          </tr></thead>
          <tbody className="divide-y">
            {invoices.map(invoice => (
              <tr key={invoice.id} className="align-top">
                <td className="px-4 py-3">
                  <strong>{invoice.invoiceNumber}</strong>
                  {invoice.lineItems.length > 0 && <details className="mt-1 text-xs text-blue-700"><summary className="cursor-pointer">View {invoice.lineItems.length} line(s)</summary><ul className="mt-2 space-y-1 text-gray-600">{invoice.lineItems.map((line, index) => <li key={`${line.description}-${index}`}>{line.description} × {line.quantity}: {invoice.currency} {line.total.toFixed(2)}</li>)}</ul></details>}
                </td>
                <td className="px-4 py-3">{invoice.periodFrom ?? '—'} – {invoice.periodTo ?? '—'}</td>
                <td className="px-4 py-3">{invoice.dueDate ?? '—'}</td>
                <td className="px-4 py-3 text-right font-medium">{invoice.currency} {invoice.amount.toFixed(2)}</td>
                <td className="px-4 py-3"><span className={`rounded-full px-2 py-1 text-xs ${invoice.status === 'PAID' ? 'bg-green-100 text-green-700' : invoice.status === 'CANCELLED' ? 'bg-gray-100 text-gray-600' : 'bg-amber-100 text-amber-800'}`}>{invoice.status}</span></td>
                <td className="px-4 py-3">{invoice.paymentReference ?? '—'}{invoice.paidAt && <span className="block text-xs text-gray-500">{new Date(invoice.paidAt).toLocaleDateString()}</span>}</td>
                <td className="px-4 py-3 text-right">
                  {invoice.status === 'PENDING' || invoice.status === 'OVERDUE' ? (
                    payingInvoiceId === invoice.id ? (
                      <div className="flex min-w-56 flex-col gap-2 text-left">
                        <input autoFocus maxLength={200} required value={paymentReference} onChange={event => setPaymentReference(event.target.value)} placeholder="Payment reference" className="rounded-sm border px-2 py-1 text-xs" />
                        <div className="flex justify-end gap-2">
                          <button type="button" onClick={() => { setPayingInvoiceId(null); setPaymentReference(''); }} className="text-xs text-gray-600">Cancel</button>
                          <button type="button" onClick={() => markPaid(invoice.id)} disabled={!paymentReference.trim()} className="text-xs font-medium text-green-700 disabled:opacity-50">Record paid</button>
                        </div>
                      </div>
                    ) : (
                      <div className="flex justify-end gap-3">
                        <button type="button" onClick={() => setPayingInvoiceId(invoice.id)} className="text-xs font-medium text-green-700 hover:underline">Mark paid</button>
                        <button type="button" onClick={() => cancelInvoice(invoice)} className="text-xs text-red-600 hover:underline">Cancel invoice</button>
                      </div>
                    )
                  ) : '—'}
                </td>
              </tr>
            ))}
            {invoices.length === 0 && <tr><td colSpan={7} className="p-8 text-center text-gray-500">No invoices generated yet.</td></tr>}
          </tbody>
        </table>
      </div>
    </div>
  );
}
