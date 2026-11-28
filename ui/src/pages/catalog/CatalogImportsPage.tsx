import { useEffect, useMemo, useState } from 'react';
import { catalogImportsApi, venuesApi, type CatalogImportPreviewDto, type VenueDto } from '../../lib/services';
import type { CatalogImportRow } from '../../lib/catalogImportParser';

type ImportType =
  | 'inventory_items'
  | 'inventory_categories'
  | 'menu_categories'
  | 'menu_items'
  | 'contract_meal_plans'
  | 'meal_plan_schedules';

const importOptions: Array<{ value: ImportType; label: string; venueRequired: boolean; headers: string[] }> = [
  { value: 'inventory_items', label: 'Inventory items', venueRequired: true, headers: ['sku', 'name', 'unit', 'current_quantity', 'reorder_threshold', 'unit_cost', 'category'] },
  { value: 'inventory_categories', label: 'Inventory categories', venueRequired: true, headers: ['name'] },
  { value: 'menu_categories', label: 'Meal / menu categories', venueRequired: true, headers: ['name', 'display_order'] },
  { value: 'menu_items', label: 'Storefront products / menu items', venueRequired: true, headers: ['sku', 'name', 'description', 'category', 'price', 'image_url'] },
  { value: 'contract_meal_plans', label: 'Corporate meal plans', venueRequired: false, headers: ['name', 'description', 'entity_type', 'billing_mode', 'credit_limit', 'currency', 'allowance_amount', 'allowance_period', 'allow_excess_copay', 'cutoff_hours_before', 'meal_times_per_week', 'meal_times_per_month', 'active_days', 'is_active'] },
  { value: 'meal_plan_schedules', label: 'Meal plan schedules', venueRequired: false, headers: ['name', 'valid_from', 'valid_to', 'active_days', 'meal_type', 'shift_pattern', 'menu_item_name', 'menu_item_price', 'menu_item_description'] },
];

export function CatalogImportsPage() {
  const [venues, setVenues] = useState<VenueDto[]>([]);
  const [importType, setImportType] = useState<ImportType>('menu_items');
  const [venueId, setVenueId] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [sourceRows, setSourceRows] = useState<CatalogImportRow[] | null>(null);
  const [preview, setPreview] = useState<CatalogImportPreviewDto | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);

  useEffect(() => {
    venuesApi.list()
      .then(items => {
        setVenues(items);
        setVenueId(items[0]?.id ?? '');
      })
      .catch(error => setMessage({
        ok: false,
        text: error instanceof Error ? error.message : 'Could not load venues.',
      }));
  }, []);

  const selectedOption = importOptions.find(option => option.value === importType)!;
  const columns = useMemo(() => {
    const keys = new Set<string>();
    preview?.rows.forEach(row => Object.keys(row.values).forEach(key => keys.add(key)));
    return [...keys];
  }, [preview]);

  function resetPreview() {
    setPreview(null);
    setSourceRows(null);
    setMessage(null);
  }

  async function createPreview(rows: CatalogImportRow[]) {
    if (selectedOption.venueRequired && !venueId) {
      setMessage({ ok: false, text: 'Choose a venue before importing.' });
      return;
    }
    setBusy(true);
    setMessage(null);
    try {
      const result = await catalogImportsApi.preview({
        importType,
        fileName: file?.name ?? 'corrected-import.csv',
        venueId: selectedOption.venueRequired ? venueId : null,
        rows,
      });
      setPreview(result);
      setSourceRows(rows);
      setMessage(result.errorRows
        ? { ok: false, text: `${result.errorRows} row(s) need attention before they can be applied.` }
        : { ok: true, text: 'Preview validated. Review the rows, then confirm to apply.' });
    } catch (error) {
      setMessage({ ok: false, text: error instanceof Error ? error.message : 'Could not validate this import.' });
    } finally {
      setBusy(false);
    }
  }

  async function parseAndPreview() {
    if (!file) return;
    setBusy(true);
    setMessage(null);
    setPreview(null);
    try {
      const { parseCatalogImportFile } = await import('../../lib/catalogImportParser');
      const rows = await parseCatalogImportFile(file);
      setSourceRows(rows);
      await createPreview(rows);
    } catch (error) {
      setMessage({ ok: false, text: error instanceof Error ? error.message : 'Could not read this file.' });
      setBusy(false);
    }
  }

  function updateCell(rowIndex: number, key: string, value: string) {
    setPreview(current => current ? {
      ...current,
      rows: current.rows.map((row, index) => index === rowIndex
        ? { ...row, values: { ...row.values, [key]: value || null } }
        : row),
    } : current);
    setMessage({ ok: false, text: 'You edited the preview. Revalidate it before applying.' });
  }

  async function applyImport() {
    if (!preview || preview.errorRows > 0) return;
    if (!window.confirm(`Apply ${preview.totalRows} ${selectedOption.label.toLowerCase()} row(s)?`)) return;
    setBusy(true);
    setMessage(null);
    try {
      await catalogImportsApi.apply(preview.batchId);
      setMessage({ ok: true, text: `${preview.totalRows} row(s) applied successfully.` });
      setPreview(null);
      setSourceRows(null);
      setFile(null);
    } catch (error) {
      setMessage({ ok: false, text: error instanceof Error ? error.message : 'Could not apply this import.' });
    } finally {
      setBusy(false);
    }
  }

  function downloadTemplate() {
    const csv = `${selectedOption.headers.join(',')}\r\n`;
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${importType}-template.csv`;
    anchor.click();
    URL.revokeObjectURL(url);
  }

  return (
    <div className="mx-auto max-w-6xl space-y-6 p-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Catalog imports</h1>
        <p className="mt-1 text-sm text-gray-600">
          Import CSV, Excel (.xlsx), or text-table PDF files. Files are parsed in your browser; no OCR is used.
          Review and correct every row before applying changes.
        </p>
      </div>

      <section className="grid gap-4 rounded-xl border bg-white p-5 md:grid-cols-2">
        <label className="text-sm font-medium text-gray-700">
          Import type
          <select
            className="mt-1 block w-full rounded-lg border px-3 py-2"
            value={importType}
            onChange={event => {
              setImportType(event.target.value as ImportType);
              resetPreview();
            }}
          >
            {importOptions.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
          </select>
        </label>

        {selectedOption.venueRequired && (
          <label className="text-sm font-medium text-gray-700">
            Venue
            <select className="mt-1 block w-full rounded-lg border px-3 py-2" value={venueId} onChange={event => {
              setVenueId(event.target.value);
              resetPreview();
            }}>
              <option value="">Select a venue</option>
              {venues.map(venue => <option key={venue.id} value={venue.id}>{venue.name}</option>)}
            </select>
          </label>
        )}

        <label className="text-sm font-medium text-gray-700 md:col-span-2">
          File (CSV, XLSX, or PDF; up to 10 MB and 500 rows)
          <input
            type="file"
            accept=".csv,.xlsx,.pdf"
            className="mt-1 block w-full rounded-lg border px-3 py-2"
            onChange={event => {
              setFile(event.target.files?.[0] ?? null);
              resetPreview();
            }}
          />
        </label>

        <div className="flex flex-wrap gap-3 md:col-span-2">
          <button type="button" onClick={downloadTemplate} className="rounded-lg border px-4 py-2 text-sm">
            Download CSV template
          </button>
          <button type="button" disabled={!file || busy} onClick={parseAndPreview}
            className="rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50">
            {busy ? 'Working…' : 'Parse and preview'}
          </button>
        </div>
      </section>

      {preview && (
        <section className="space-y-3 rounded-xl border bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h2 className="font-semibold">{preview.fileName}</h2>
              <p className="text-sm text-gray-600">
                {preview.validRows} valid · {preview.errorRows} need review · {preview.totalRows} total
              </p>
            </div>
            <div className="flex gap-2">
              <button type="button" disabled={busy} onClick={() => createPreview(preview.rows.map(row => row.values))}
                className="rounded-lg border px-3 py-2 text-sm disabled:opacity-50">
                Revalidate edits
              </button>
              <button type="button" disabled={busy || preview.errorRows > 0} onClick={applyImport}
                className="rounded-lg bg-green-700 px-3 py-2 text-sm font-medium text-white disabled:opacity-50">
                Confirm and apply
              </button>
            </div>
          </div>

          <div className="overflow-auto rounded-lg border">
            <table className="min-w-full text-left text-sm">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500">
                <tr>
                  <th className="px-3 py-2">Row</th>
                  <th className="px-3 py-2">Action</th>
                  {columns.map(column => <th key={column} className="px-3 py-2">{column}</th>)}
                  <th className="px-3 py-2">Validation</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {preview.rows.map((row, rowIndex) => (
                  <tr key={row.rowNumber} className={row.errors.length ? 'bg-red-50/60' : ''}>
                    <td className="px-3 py-2">{row.rowNumber}</td>
                    <td className="px-3 py-2 capitalize">{row.action}</td>
                    {columns.map(column => (
                      <td key={column} className="min-w-36 px-3 py-2">
                        <input
                          aria-label={`Row ${row.rowNumber} ${column}`}
                          className="w-full min-w-32 rounded border px-2 py-1"
                          value={row.values[column] ?? ''}
                          onChange={event => updateCell(rowIndex, column, event.target.value)}
                        />
                      </td>
                    ))}
                    <td className="min-w-56 px-3 py-2 text-red-700">{row.errors.join(' ') || 'Valid'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {sourceRows && <p className="text-xs text-gray-500">Corrected values are checked again before import.</p>}
        </section>
      )}

      {message && <p role={message.ok ? 'status' : 'alert'} className={`text-sm ${message.ok ? 'text-green-700' : 'text-red-700'}`}>{message.text}</p>}
    </div>
  );
}
