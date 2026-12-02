import { confirmAction } from '../../components/shared';
import { useMemo, useState } from 'react';
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer } from 'recharts';
import { Download, Save, Trash2 } from 'lucide-react';
import { reportsApi, venuesApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';

function getDefaultDates() {
  const to = new Date();
  const from = new Date();
  from.setDate(from.getDate() - 30);
  return { from: from.toISOString().split('T')[0]!, to: to.toISOString().split('T')[0]! };
}

const REPORT_OPTIONS = [
  { key: 'sales', savedType: 'SalesSummary', label: 'Sales Summary', requiresVenue: true, requiresDates: true, exportable: 'sales-summary' },
  { key: 'items', savedType: 'SalesByItem', label: 'Sales by Item', requiresVenue: true, requiresDates: true, exportable: 'sales-by-item' },
  { key: 'labor', savedType: 'LaborCost', label: 'Labor Cost', requiresVenue: true, requiresDates: true, exportable: 'labor-cost' },
  { key: 'pnl', savedType: 'Pnl', label: 'P&L (Operating)', requiresVenue: true, requiresDates: true, exportable: 'pnl' },
  { key: 'hourly', savedType: 'SalesHourly', label: 'Hourly Sales', requiresVenue: true, requiresDates: true, exportable: 'sales-hourly' },
  { key: 'staff', savedType: 'StaffPerformance', label: 'Staff Performance', requiresVenue: true, requiresDates: true, exportable: 'staff-performance' },
  { key: 'kitchen', savedType: 'Kitchen', label: 'Kitchen Performance', requiresVenue: true, requiresDates: true, exportable: 'kitchen' },
  { key: 'comparison', savedType: 'Comparison', label: 'Period Comparison', requiresVenue: true, requiresDates: true, exportable: 'comparison' },
  { key: 'customers', savedType: 'Customers', label: 'Customers', requiresVenue: false, requiresDates: false, exportable: 'customers' },
  { key: 'ltv', savedType: 'CustomerLtv', label: 'Customer LTV', requiresVenue: false, requiresDates: false, exportable: 'customer-ltv' },
  { key: 'stock', savedType: 'LowStock', label: 'Low Stock', requiresVenue: true, requiresDates: false, exportable: 'low-stock' },
  { key: 'valuation', savedType: 'InventoryValuation', label: 'Inventory Valuation', requiresVenue: true, requiresDates: false, exportable: 'inventory-valuation' },
] as const;

type ReportKey = typeof REPORT_OPTIONS[number]['key'];

export function ReportsPage() {
  const [venueId, setVenueId] = useState('');
  const [reportType, setReportType] = useState<ReportKey>('sales');
  const [dates, setDates] = useState(getDefaultDates);
  const [slaMinutes, setSlaMinutes] = useState('15');
  const [ltvTop, setLtvTop] = useState('20');
  const [actionError, setActionError] = useState<string | null>(null);
  const [actionMessage, setActionMessage] = useState<string | null>(null);
  const [saveName, setSaveName] = useState('');
  const [exporting, setExporting] = useState(false);
  const [exportFormat, setExportFormat] = useState<'csv' | 'xlsx' | 'pdf'>('csv');
  const [saving, setSaving] = useState(false);

  const needsVenue = useMemo(() => REPORT_OPTIONS.find(r => r.key === reportType)?.requiresVenue ?? false, [reportType]);
  const ready = !needsVenue || !!venueId;
  const venueDetails = useApi(
    () => venueId ? venuesApi.get(venueId) : Promise.resolve(null),
    [venueId],
    needsVenue && !!venueId
  );
  const formatMoney = (amount: number) => venueDetails.data?.currencyCode
    ? new Intl.NumberFormat(undefined, { style: 'currency', currency: venueDetails.data.currencyCode }).format(amount)
    : `${amount.toFixed(2)} (currency not set)`;

  const sales = useApi(() => reportsApi.salesSummary(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'sales');
  const items = useApi(() => reportsApi.salesByItem(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && (reportType === 'sales' || reportType === 'items'));
  const labor = useApi(() => reportsApi.laborCost(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'labor');
  const pnl = useApi(() => reportsApi.pnl(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'pnl');
  const hourly = useApi(() => reportsApi.salesHourly(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'hourly');
  const staffPerf = useApi(() => reportsApi.staffPerformance(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'staff');
  const kitchen = useApi(() => reportsApi.kitchen(venueId, dates.from, dates.to, Number(slaMinutes) || 15), [venueId, dates.from, dates.to, slaMinutes], ready && reportType === 'kitchen');
  const comparison = useApi(() => reportsApi.comparison(venueId, dates.from, dates.to), [venueId, dates.from, dates.to], ready && reportType === 'comparison');
  const customers = useApi(() => reportsApi.customers(), [], reportType === 'customers');
  const ltv = useApi(() => reportsApi.customerLtv(Number(ltvTop) || 20), [ltvTop], reportType === 'ltv');
  const lowStock = useApi(() => reportsApi.lowStock(venueId), [venueId], ready && reportType === 'stock');
  const valuation = useApi(() => reportsApi.inventoryValuation(venueId), [venueId], ready && reportType === 'valuation');
  const saved = useApi(() => reportsApi.listSavedReports(), [], true);

  const active = { sales, items, labor, pnl, hourly, staff: staffPerf, kitchen, comparison, customers, ltv, stock: lowStock, valuation }[reportType];
  const exportable = REPORT_OPTIONS.find(r => r.key === reportType)?.exportable;

  const downloadBlob = (blob: Blob, fileName: string) => {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = fileName; a.click();
    URL.revokeObjectURL(url);
  };

  const handleExport = async () => {
    if (!exportable) return;
    const opt = REPORT_OPTIONS.find(r => r.key === reportType);
    if (!opt) return;
    if (opt.requiresVenue && !venueId) return;
    setExporting(true);
    setActionError(null); setActionMessage(null);
    try {
      const params: Record<string, string | number | undefined> = {};
      if (opt.requiresVenue) params.venueId = venueId;
      if (opt.requiresDates) { params.from = dates.from; params.to = dates.to; }
      if (reportType === 'kitchen') params.slaMinutes = Number(slaMinutes) || 15;
      if (reportType === 'ltv') params.top = Number(ltvTop) || 20;
      const blob = await reportsApi.export(exportable, exportFormat, params);
      const suffix = opt.requiresDates ? `-${dates.from}-to-${dates.to}` : (venueId ? `-${venueId}` : '');
      downloadBlob(blob, `${exportable}${suffix}.${exportFormat}`);
      setActionMessage(`Report exported as ${exportFormat.toUpperCase()}.`);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Export failed.');
    } finally {
      setExporting(false);
      setTimeout(() => setActionMessage(null), 4000);
    }
  };

  const handleSaveReport = async () => {
    if (!saveName.trim()) { setActionError('Enter a name to save this report.'); return; }
    setSaving(true); setActionError(null); setActionMessage(null);
    try {
      await reportsApi.createSavedReport({
        name: saveName.trim(),
        reportType: REPORT_OPTIONS.find(r => r.key === reportType)!.savedType,
        venueId: needsVenue ? venueId || undefined : undefined,
        configuration: JSON.stringify({ from: dates.from, to: dates.to, slaMinutes: Number(slaMinutes) || 15, ltvTop: Number(ltvTop) || 20 }),
      });
      setSaveName('');
      setActionMessage('Saved report created.');
      saved.refresh();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Failed to save report.');
    } finally {
      setSaving(false);
      setTimeout(() => setActionMessage(null), 4000);
    }
  };

  const handleDeleteSaved = async (id: string) => {
    if (!await confirmAction('Delete this saved report?')) return;
    try { await reportsApi.deleteSavedReport(id); saved.refresh(); } catch (err) { setActionError(err instanceof Error ? err.message : 'Failed to delete saved report.'); }
  };

  const handleLoadSaved = (r: { reportType: string; venueId: string | null; configuration: string | null }) => {
    const savedOption = REPORT_OPTIONS.find(o => o.savedType === r.reportType);
    if (savedOption) setReportType(savedOption.key);
    if (r.venueId) setVenueId(r.venueId);
    if (r.configuration) {
      try {
        const cfg = JSON.parse(r.configuration) as { from?: string; to?: string; slaMinutes?: number; ltvTop?: number };
        if (cfg.from || cfg.to) setDates(d => ({ from: cfg.from ?? d.from, to: cfg.to ?? d.to }));
        if (cfg.slaMinutes) setSlaMinutes(String(cfg.slaMinutes));
        if (cfg.ltvTop) setLtvTop(String(cfg.ltvTop));
      } catch { /* ignore */ }
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-end gap-4">
        <div className="flex items-center gap-4"><label className="text-sm font-medium text-gray-700">Venue:</label><VenueSelector value={venueId} onChange={setVenueId} /></div>
        <div className="flex items-center gap-2">
          <input type="date" value={dates.from} onChange={e => setDates(d => ({ ...d, from: e.target.value }))} className="input-field w-auto text-sm" />
          <span className="text-sm text-gray-500">to</span>
          <input type="date" value={dates.to} onChange={e => setDates(d => ({ ...d, to: e.target.value }))} className="input-field w-auto text-sm" />
        </div>
        {reportType === 'kitchen' && <label className="text-sm font-medium text-gray-700">SLA (min)<input type="number" min="1" value={slaMinutes} onChange={e => setSlaMinutes(e.target.value)} className="input-field w-24 mt-1" /></label>}
        {reportType === 'ltv' && <label className="text-sm font-medium text-gray-700">Top customers<input type="number" min="1" max="100" value={ltvTop} onChange={e => setLtvTop(e.target.value)} className="input-field w-24 mt-1" /></label>}
      </div>

      {actionError && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-800">{actionError}</div>}
      {actionMessage && <div className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-800">{actionMessage}</div>}

      <div className="flex flex-wrap gap-2">
        {REPORT_OPTIONS.map(r => (
          <button key={r.key} onClick={() => { setReportType(r.key); setActionError(null); }} className={`px-4 py-2.5 rounded-lg text-sm font-medium transition-colors ${reportType === r.key ? 'bg-brand-600 text-white' : 'bg-white text-gray-700 border border-gray-300 hover:bg-gray-50'}`}>{r.label}</button>
        ))}
      </div>

      <div className="card p-4 flex flex-wrap items-end gap-3">
        <label className="text-sm font-medium text-gray-700 flex-1 min-w-[220px]">Save current report view<input value={saveName} onChange={e => setSaveName(e.target.value)} className="input-field mt-1" placeholder="Report name" /></label>
        <button onClick={handleSaveReport} disabled={saving || !saveName.trim()} className="btn-secondary flex items-center gap-2"><Save size={14} /> {saving ? 'Saving...' : 'Save Report'}</button>
        {exportable && (
          <>
            <select className="input-field w-28" value={exportFormat} onChange={e => setExportFormat(e.target.value as 'csv' | 'xlsx' | 'pdf')} aria-label="Export format">
              <option value="csv">CSV</option>
              <option value="xlsx">XLSX</option>
              <option value="pdf">PDF</option>
            </select>
            <button onClick={handleExport} disabled={exporting || (needsVenue && !venueId)} className="btn-secondary flex items-center gap-2"><Download size={14} /> {exporting ? 'Exporting...' : `Export ${exportFormat.toUpperCase()}`}</button>
          </>
        )}
      </div>

      {needsVenue && !venueId ? <div className="card p-6 text-sm text-gray-600">Select a venue to load this report.</div>
        : needsVenue && venueDetails.loading ? <LoadingSpinner message="Loading venue currency..." />
        : needsVenue && venueDetails.error ? <ErrorBanner error={venueDetails.error} onRetry={venueDetails.refresh} />
        : needsVenue && !venueDetails.data?.currencyCode ? <ErrorBanner error="Configure a supported currency for the selected venue before viewing financial totals." />
        : active.loading ? <LoadingSpinner message="Loading report..." />
        : active.error ? <ErrorBanner error={active.error} onRetry={active.refresh} />
        : (
          <div className="space-y-6">
            {reportType === 'sales' && sales.data && (
              <>
                <div className="grid grid-cols-1 sm:grid-cols-4 gap-4">
                  <div className="stat-card"><p className="text-sm text-gray-500">Revenue</p><p className="text-2xl font-bold mt-1">{formatMoney(sales.data.revenue)}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Orders</p><p className="text-2xl font-bold mt-1">{sales.data.orderCount.toLocaleString()}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Avg Order</p><p className="text-2xl font-bold mt-1">{formatMoney(sales.data.averageOrderValue)}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Tips</p><p className="text-2xl font-bold mt-1">{formatMoney(sales.data.tipsCollected)}</p></div>
                </div>
                {items.data && items.data.length > 0 && (
                  <div className="card p-6"><h3 className="text-lg font-semibold mb-4">Revenue by Item (top 10)</h3>
                    <ResponsiveContainer width="100%" height={300}><BarChart data={items.data.slice(0, 10)}><CartesianGrid strokeDasharray="3 3" stroke="var(--chart-grid)" /><XAxis dataKey="menuItemName" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} fontSize={11} angle={-20} textAnchor="end" height={60} /><YAxis stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} fontSize={12} tickFormatter={v => formatMoney(Number(v))} /><Tooltip contentStyle={{ backgroundColor: 'var(--surface)', borderColor: 'var(--border)', color: 'var(--text-primary)', borderRadius: '0.75rem' }} labelStyle={{ color: 'var(--text-primary)' }} itemStyle={{ color: 'var(--text-secondary)' }} formatter={value => [typeof value === 'number' ? formatMoney(value) : String(value ?? ''), 'Revenue']} /><Bar dataKey="revenue" fill="var(--chart-blue)" radius={[6, 6, 0, 0]} /></BarChart></ResponsiveContainer>
                  </div>
                )}
              </>
            )}

            {reportType === 'items' && items.data && (
              <div className="card overflow-hidden"><div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Sales by Item</h3></div>
                {items.data.length === 0 ? <div className="p-8 text-center text-sm text-gray-500">No sales data for this period.</div> : <table className="w-full"><thead><tr className="border-b border-gray-200 bg-gray-50"><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Item</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Units</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Revenue</th></tr></thead><tbody className="divide-y divide-gray-100">{items.data.map((item, i) => <tr key={i} className="hover:bg-gray-50"><td className="px-6 py-4 font-medium">{item.menuItemName}</td><td className="px-6 py-4 text-right text-sm">{item.quantitySold}</td><td className="px-6 py-4 text-right font-medium">{formatMoney(item.revenue)}</td></tr>)}</tbody></table>}
              </div>
            )}

            {reportType === 'labor' && labor.data && (
              <div className="card p-6"><h3 className="text-lg font-semibold mb-4">Labor Cost Analysis</h3>
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-3 sm:gap-6">
                  <div><p className="text-sm text-gray-500">Labor Cost</p><p className="text-2xl font-bold">{formatMoney(labor.data.laborCost)}</p></div>
                  <div><p className="text-sm text-gray-500">Revenue</p><p className="text-2xl font-bold">{formatMoney(labor.data.revenue)}</p></div>
                  <div><p className="text-sm text-gray-500">Labor Cost %</p><p className={`text-2xl font-bold ${labor.data.laborCostPercentage !== null && labor.data.laborCostPercentage > 30 ? 'text-red-600' : 'text-brand-600'}`}>{labor.data.laborCostPercentage === null ? '—' : `${labor.data.laborCostPercentage.toFixed(1)}%`}</p>{labor.data.laborCostPercentage === null && <p className="text-xs text-gray-500">Unavailable when revenue is zero.</p>}</div>
                </div>
              </div>
            )}

            {reportType === 'pnl' && pnl.data && (
              <div className="space-y-4">
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
                  <div className="stat-card"><p className="text-sm text-gray-500">Revenue</p><p className="mt-1 text-xl font-bold">{formatMoney(pnl.data.revenue)}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Labor Cost</p><p className="mt-1 text-xl font-bold">{formatMoney(pnl.data.laborCost)}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Net Before COGS &amp; Overhead</p><p className="mt-1 text-xl font-bold">{formatMoney(pnl.data.netBeforeCogsAndOverhead)}</p></div>
                </div>
                <p className="text-xs text-gray-500">Period: {pnl.data.periodStart} to {pnl.data.periodEnd}. This report excludes cost of goods and overhead.</p>
              </div>
            )}

            {reportType === 'hourly' && hourly.data && (
              <div className="card p-6"><h3 className="text-lg font-semibold mb-4">Hourly Sales</h3>
                {hourly.data.length === 0 ? <p className="text-sm text-gray-500">No hourly sales data for this period.</p> : <ResponsiveContainer width="100%" height={320}><BarChart data={hourly.data}><CartesianGrid strokeDasharray="3 3" stroke="var(--chart-grid)" /><XAxis dataKey="hour" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} tickFormatter={h => `${h}:00`} /><YAxis yAxisId="left" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} tickFormatter={v => formatMoney(Number(v))} /><YAxis yAxisId="right" orientation="right" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)' }} /><Tooltip contentStyle={{ backgroundColor: 'var(--surface)', borderColor: 'var(--border)', color: 'var(--text-primary)', borderRadius: '0.75rem' }} labelStyle={{ color: 'var(--text-primary)' }} itemStyle={{ color: 'var(--text-secondary)' }} formatter={(value, name) => [name === 'revenue' && typeof value === 'number' ? formatMoney(value) : value ?? '', name === 'revenue' ? 'Revenue' : 'Orders']} /><Bar yAxisId="left" dataKey="revenue" fill="var(--chart-blue)" radius={[6,6,0,0]} /><Bar yAxisId="right" dataKey="orderCount" fill="var(--chart-green)" radius={[6,6,0,0]} /></BarChart></ResponsiveContainer>}
              </div>
            )}

            {reportType === 'staff' && staffPerf.data && (
              <div className="card overflow-hidden"><div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Staff Performance</h3></div>
                {staffPerf.data.length === 0 ? <div className="p-8 text-center text-sm text-gray-500">No staff performance data for this period.</div> : <table className="w-full"><thead><tr className="border-b border-gray-200 bg-gray-50"><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Orders</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Revenue</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Tips</th></tr></thead><tbody className="divide-y divide-gray-100">{staffPerf.data.map(s => <tr key={s.staffMemberId}><td className="px-6 py-4 font-medium">{s.staffName}</td><td className="px-6 py-4 text-right">{s.ordersServed}</td><td className="px-6 py-4 text-right">{formatMoney(s.revenueServed)}</td><td className="px-6 py-4 text-right">{formatMoney(s.tipsEarned)}</td></tr>)}</tbody></table>}
              </div>
            )}

            {reportType === 'kitchen' && kitchen.data && (
              <div className="grid grid-cols-1 sm:grid-cols-4 gap-4">
                <div className="stat-card"><p className="text-sm text-gray-500">Average Ticket Time</p><p className="text-2xl font-bold mt-1">{kitchen.data.averageTicketMinutes.toFixed(1)} min</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">Tickets</p><p className="text-2xl font-bold mt-1">{kitchen.data.ticketCount}</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">Late Tickets</p><p className={`text-2xl font-bold mt-1 ${kitchen.data.latePercent > 0 ? 'text-red-600' : 'text-green-700'}`}>{kitchen.data.latePercent.toFixed(1)}%</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">SLA Target</p><p className="text-2xl font-bold mt-1">{kitchen.data.slaMinutes} min</p></div>
              </div>
            )}

            {reportType === 'comparison' && comparison.data && (
              <div className="space-y-4">
                <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
                  <div className="stat-card"><p className="text-sm text-gray-500">Revenue Change</p><p className={`text-2xl font-bold mt-1 ${comparison.data.revenueChangePercent >= 0 ? 'text-green-700' : 'text-red-600'}`}>{comparison.data.revenueChangePercent.toFixed(1)}%</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Current Period Orders</p><p className="mt-1 text-2xl font-bold">{comparison.data.current.orderCount}</p></div>
                  <div className="stat-card"><p className="text-sm text-gray-500">Previous Period Orders</p><p className="mt-1 text-2xl font-bold">{comparison.data.previous.orderCount}</p></div>
                </div>
                <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
                  {[{ label: 'Current Period', s: comparison.data.current }, { label: 'Previous Period', s: comparison.data.previous }].map(block => (
                    <div key={block.label} className="card p-6"><h4 className="font-semibold mb-3">{block.label}</h4><div className="grid grid-cols-2 gap-3 text-sm"><div><p className="text-gray-500">Revenue</p><p className="font-semibold">{formatMoney(block.s.revenue)}</p></div><div><p className="text-gray-500">Orders</p><p className="font-semibold">{block.s.orderCount}</p></div><div><p className="text-gray-500">Avg Order</p><p className="font-semibold">{formatMoney(block.s.averageOrderValue)}</p></div><div><p className="text-gray-500">Tips</p><p className="font-semibold">{formatMoney(block.s.tipsCollected)}</p></div></div></div>
                  ))}
                </div>
              </div>
            )}

            {reportType === 'customers' && customers.data && (
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
                <div className="stat-card"><p className="text-sm text-gray-500">Total Customers</p><p className="text-2xl font-bold mt-1">{customers.data.totalCustomers}</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">Repeat Customers</p><p className="text-2xl font-bold mt-1">{customers.data.repeatCustomers}</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">Avg Lifetime Value (currency not provided)</p><p className="text-2xl font-bold mt-1">{customers.data.averageLifetimeValue.toFixed(2)}</p></div>
              </div>
            )}

            {reportType === 'ltv' && ltv.data && (
              <div className="card overflow-hidden"><div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Top Customers by LTV</h3></div>
                {ltv.data.length === 0 ? <div className="p-8 text-center text-sm text-gray-500">No customer LTV data available.</div> : <table className="w-full"><thead><tr className="border-b border-gray-200 bg-gray-50"><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Customer</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Visits</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Lifetime Value (currency not provided)</th></tr></thead><tbody className="divide-y divide-gray-100">{ltv.data.map(c => <tr key={c.customerId}><td className="px-6 py-4 font-medium">{c.customerName}</td><td className="px-6 py-4 text-right">{c.visitCount}</td><td className="px-6 py-4 text-right">{c.lifetimeValue.toFixed(2)}</td></tr>)}</tbody></table>}
              </div>
            )}

            {reportType === 'stock' && lowStock.data && (
              <div className="card overflow-hidden"><div className="p-6 border-b border-gray-100"><h3 className="text-lg font-semibold">Low Stock Items ({lowStock.data.count})</h3></div>
                {lowStock.data.items.length === 0 ? <div className="p-8 text-center text-sm text-gray-500">All items are above reorder threshold.</div> : <table className="w-full"><thead><tr className="border-b border-gray-200 bg-gray-50"><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Item</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Current</th><th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Threshold</th><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Unit</th></tr></thead><tbody className="divide-y divide-gray-100">{lowStock.data.items.map((item, i) => <tr key={i}><td className="px-6 py-4 font-medium">{item.name}</td><td className="px-6 py-4 text-right text-red-600 font-medium">{item.currentQuantity}</td><td className="px-6 py-4 text-right">{item.reorderThreshold}</td><td className="px-6 py-4 text-sm">{item.unit}</td></tr>)}</tbody></table>}
              </div>
            )}

            {reportType === 'valuation' && valuation.data && (
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
                <div className="stat-card"><p className="text-sm text-gray-500">Total Inventory Value</p><p className="text-2xl font-bold mt-1">{formatMoney(valuation.data.totalValue)}</p></div>
                <div className="stat-card"><p className="text-sm text-gray-500">Items Missing Cost</p><p className={`text-2xl font-bold mt-1 ${valuation.data.itemsMissingCost ? 'text-amber-700' : ''}`}>{valuation.data.itemsMissingCost}</p><p className="mt-1 text-xs text-gray-500">{valuation.data.lines.length} active inventory items</p></div>
              </div>
            )}
          </div>
        )}

      <div className="card overflow-hidden">
        <div className="p-6 border-b border-gray-100 flex items-center justify-between"><h3 className="text-lg font-semibold">Saved Reports</h3><button onClick={() => saved.refresh()} className="btn-ghost text-xs py-1.5">Refresh</button></div>
        {saved.loading ? <div className="p-6"><LoadingSpinner message="Loading saved reports..." /></div> : saved.error ? <div className="p-6"><ErrorBanner error={saved.error} onRetry={saved.refresh} /></div> : !saved.data?.length ? <div className="p-8 text-center text-sm text-gray-500">No saved reports yet.</div> : (
          <table className="w-full"><thead><tr className="border-b border-gray-200 bg-gray-50"><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Name</th><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Type</th><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Venue</th><th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Created</th><th className="px-6 py-3"></th></tr></thead><tbody className="divide-y divide-gray-100">{saved.data.map(r => <tr key={r.id} className="hover:bg-gray-50"><td className="px-6 py-4 font-medium">{r.name}</td><td className="px-6 py-4 text-sm">{r.reportType}</td><td className="px-6 py-4 text-sm text-gray-600">{r.venueId ? r.venueId.slice(0, 8) : '—'}</td><td className="px-6 py-4 text-sm text-gray-600">{new Date(r.createdAt).toLocaleString()}</td><td className="px-6 py-4 text-right"><div className="flex justify-end gap-2"><button onClick={() => handleLoadSaved(r)} className="btn-secondary text-xs py-1.5">Load</button><button onClick={() => handleDeleteSaved(r.id)} className="btn-ghost text-xs py-1.5 text-red-700 flex items-center gap-1"><Trash2 size={12} /> Delete</button></div></td></tr>)}</tbody></table>
        )}
      </div>
    </div>
  );
}
