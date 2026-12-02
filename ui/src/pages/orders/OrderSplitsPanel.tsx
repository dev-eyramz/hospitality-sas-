import { confirmAction } from '../../components/shared';
import { useState } from 'react';
import { ordersApi } from '../../lib/services';
import type { OrderDetail, OrderSplitDto } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { ErrorBanner, LoadingSpinner } from '../../components/shared';

type SplitMode = 'list' | 'even' | 'itemized';

function distributeLines(lines: OrderDetail['lines'], count: number) {
  const allocations: Record<string, number[]> = {};
  for (const line of lines.filter(item => !item.isVoided)) {
    const each = Math.floor(line.quantity / count);
    const remainder = line.quantity % count;
    allocations[line.id] = Array.from({ length: count }, (_, index) => each + (index < remainder ? 1 : 0));
  }
  return allocations;
}

export function OrderSplitsPanel({ order, currencyCode }: { order: OrderDetail; currencyCode: string }) {
  const { data: splits, loading, error, refresh } = useApi(() => ordersApi.listSplits(order.id), [order.id]);
  const [mode, setMode] = useState<SplitMode>('list');
  const [splitCount, setSplitCount] = useState(2);
  const [labels, setLabels] = useState(['Check 1', 'Check 2']);
  const [allocations, setAllocations] = useState(() => distributeLines(order.lines, 2));
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState('');
  const [message, setMessage] = useState('');
  const formatMoney = (amount: number) =>
    new Intl.NumberFormat(undefined, { style: 'currency', currency: currencyCode }).format(amount);

  const activeLines = order.lines.filter(line => !line.isVoided);
  const validItemizedSplit = activeLines.length > 0
    && activeLines.every(line => (allocations[line.id] ?? []).reduce((total, quantity) => total + quantity, 0) === line.quantity)
    && Array.from({ length: splitCount }, (_, index) =>
      activeLines.some(line => (allocations[line.id]?.[index] ?? 0) > 0)
    ).every(Boolean)
    && labels.length === splitCount
    && labels.every(label => label.trim().length > 0);

  const updateSplitCount = (value: number) => {
    const nextCount = Math.min(8, Math.max(2, value || 2));
    setSplitCount(nextCount);
    setLabels(current => Array.from({ length: nextCount }, (_, index) => current[index] || `Check ${index + 1}`));
    setAllocations(distributeLines(order.lines, nextCount));
  };

  const createSplits = async () => {
    if (splits?.length && splits.some(split => split.paymentStatus !== 'Unpaid')) {
      setActionError('A paid or refunded check exists. Its split plan cannot be replaced.');
      return;
    }
    if (splits?.length && !await confirmAction('Replace the existing unpaid split plan?')) return;

    setBusy(true);
    setActionError('');
    setMessage('');
    try {
      if (mode === 'even') {
        await ordersApi.createEvenSplits(order.id, splitCount);
      } else {
        await ordersApi.createItemizedSplits(order.id, labels.map((label, index) => ({
          label: label.trim(),
          lineAllocations: activeLines
            .map(line => ({ orderLineItemId: line.id, quantity: allocations[line.id]?.[index] ?? 0 }))
            .filter(allocation => allocation.quantity > 0),
        })));
      }
      setMode('list');
      setMessage('Bill splits created.');
      await refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Could not create bill splits.');
    } finally {
      setBusy(false);
    }
  };

  const updateAllocation = (lineId: string, splitIndex: number, value: number) => {
    setAllocations(current => ({
      ...current,
      [lineId]: (current[lineId] ?? Array.from({ length: splitCount }, () => 0))
        .map((quantity, index) => index === splitIndex ? Math.max(0, value || 0) : quantity),
    }));
  };

  if (loading) return <LoadingSpinner message="Loading bill splits..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  return (
    <section className="space-y-3 border-t border-gray-200 pt-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h4 className="font-semibold text-gray-900">Bill splitting</h4>
          <p className="text-xs text-gray-500">Create an even split or assign every active item quantity to a named check.</p>
        </div>
        {mode === 'list' && (
          <div className="flex gap-2">
            <button type="button" className="btn-secondary text-sm" onClick={() => setMode('even')}>Split evenly</button>
            <button type="button" className="btn-secondary text-sm" onClick={() => { setAllocations(distributeLines(order.lines, splitCount)); setMode('itemized'); }}>Split by items</button>
          </div>
        )}
      </div>

      {message && <p role="status" className="rounded-sm bg-green-50 p-2 text-sm text-green-800">{message}</p>}
      {actionError && <p role="alert" className="rounded-sm bg-red-50 p-2 text-sm text-red-700">{actionError}</p>}

      {mode === 'list' && (!splits?.length ? (
        <p className="rounded-lg bg-gray-50 p-3 text-sm text-gray-500">No split checks have been created for this order.</p>
      ) : (
        <div className="overflow-x-auto rounded-lg border border-gray-200">
          <table className="min-w-full text-left text-sm">
            <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-3 py-2">Check</th><th className="px-3 py-2">Subtotal</th><th className="px-3 py-2">Tax</th><th className="px-3 py-2">Tip</th><th className="px-3 py-2">Total</th><th className="px-3 py-2">Payment status</th></tr></thead>
            <tbody className="divide-y divide-gray-100">
              {splits.map((split: OrderSplitDto) => (
                <tr key={split.id}>
                  <td className="px-3 py-2 font-medium">{split.label}</td>
                  <td className="px-3 py-2">{formatMoney(split.subtotal)}</td>
                  <td className="px-3 py-2">{formatMoney(split.tax)}</td>
                  <td className="px-3 py-2">{formatMoney(split.tipAmount)}</td>
                  <td className="px-3 py-2 font-semibold">{formatMoney(split.total)}</td>
                  <td className="px-3 py-2">{split.paymentStatus}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ))}

      {mode !== 'list' && (
        <div className="rounded-lg border border-gray-200 bg-gray-50 p-4">
          <div className="flex flex-wrap items-end gap-3">
            <label className="text-sm font-medium text-gray-700">
              Number of checks
              <input type="number" min={2} max={8} value={splitCount} onChange={event => updateSplitCount(Number(event.target.value))} className="input-field mt-1 w-32" />
            </label>
            {mode === 'even' && <p className="pb-2 text-xs text-gray-500">Remainder cents are assigned to the first checks.</p>}
          </div>

          {mode === 'itemized' && (
            <div className="mt-4 space-y-3">
              {labels.map((label, index) => (
                <label key={index} className="block text-sm font-medium text-gray-700">
                  Check {index + 1} label
                  <input className="input-field mt-1" maxLength={80} value={label} onChange={event => setLabels(current => current.map((item, currentIndex) => currentIndex === index ? event.target.value : item))} />
                </label>
              ))}
              <div className="overflow-x-auto rounded-sm border border-gray-200 bg-white">
                <table className="min-w-full text-left text-sm">
                  <thead className="bg-gray-50 text-xs uppercase text-gray-500"><tr><th className="px-3 py-2">Item</th><th className="px-3 py-2">Order qty</th>{labels.map((label, index) => <th key={index} className="px-3 py-2">{label || `Check ${index + 1}`}</th>)}</tr></thead>
                  <tbody className="divide-y divide-gray-100">
                    {activeLines.map(line => {
                      const allocated = (allocations[line.id] ?? []).reduce((total, quantity) => total + quantity, 0);
                      return (
                        <tr key={line.id}>
                          <td className="px-3 py-2">{line.menuItemNameSnapshot}<span className="ml-1 text-xs text-gray-500">({allocated}/{line.quantity} assigned)</span></td>
                          <td className="px-3 py-2">{line.quantity}</td>
                          {labels.map((_, index) => (
                            <td key={index} className="px-3 py-2">
                              <input aria-label={`${line.menuItemNameSnapshot} quantity for ${labels[index] || `Check ${index + 1}`}`} type="number" min={0} max={line.quantity} value={allocations[line.id]?.[index] ?? 0} onChange={event => updateAllocation(line.id, index, Number(event.target.value))} className="input-field w-20" />
                            </td>
                          ))}
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
              {!validItemizedSplit && <p className="text-sm text-amber-700">Assign every active item unit exactly once and give each check a label and at least one item.</p>}
            </div>
          )}

          <div className="mt-4 flex justify-end gap-2">
            <button type="button" className="btn-secondary" disabled={busy} onClick={() => setMode('list')}>Cancel</button>
            <button type="button" className="btn-primary" disabled={busy || (mode === 'itemized' && !validItemizedSplit)} onClick={() => void createSplits()}>{busy ? 'Creating…' : 'Create split checks'}</button>
          </div>
          <p className="mt-3 text-xs text-gray-500">Split-check payment processing is not available in this workflow yet; use these checks to track bill allocation.</p>
        </div>
      )}
    </section>
  );
}
