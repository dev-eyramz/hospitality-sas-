import Papa from 'papaparse';

export type CatalogImportRow = Record<string, string | null>;

const MAX_ROWS = 500;
const MAX_FILE_BYTES = 10 * 1024 * 1024;

export async function parseCatalogImportFile(file: File): Promise<CatalogImportRow[]> {
  if (file.size === 0 || file.size > MAX_FILE_BYTES) {
    throw new Error('Choose a non-empty file no larger than 10 MB.');
  }

  const extension = file.name.split('.').pop()?.toLowerCase();
  let rows: CatalogImportRow[];
  if (extension === 'csv') rows = await parseCsv(file);
  else if (extension === 'xlsx') rows = await parseWorkbook(file);
  else if (extension === 'pdf') rows = await parsePdf(file);
  else throw new Error('Use a CSV, XLSX, or text-based table PDF file.');

  const nonEmptyRows = rows.filter(row => Object.values(row).some(value => value?.trim()));
  if (nonEmptyRows.length === 0) throw new Error('No data rows were found in this file.');
  if (nonEmptyRows.length > MAX_ROWS) throw new Error(`The file has more than ${MAX_ROWS} data rows.`);
  return nonEmptyRows;
}

async function parseCsv(file: File): Promise<CatalogImportRow[]> {
  const text = await file.text();
  const parsed = Papa.parse<Record<string, unknown>>(text, {
    header: true,
    skipEmptyLines: 'greedy',
    transformHeader: header => header.trim(),
  });
  if (parsed.errors.length) {
    throw new Error(`Could not parse CSV: ${parsed.errors[0]?.message ?? 'Invalid CSV content.'}`);
  }
  return parsed.data.map(row => Object.fromEntries(
    Object.entries(row).map(([key, value]) => [key, value == null ? null : String(value).trim()]),
  ));
}

async function parseWorkbook(file: File): Promise<CatalogImportRow[]> {
  const { readSheet } = await import('read-excel-file/browser');
  const sheet = await readSheet(file);
  if (sheet.length > MAX_ROWS + 1) throw new Error(`The workbook has more than ${MAX_ROWS} data rows.`);
  const headers = (sheet[0] ?? []).map(value => cellText(value)?.trim() ?? '');
  if (headers.every(header => !header)) throw new Error('The first worksheet row must contain column headers.');
  return sheet.slice(1).map(row => Object.fromEntries(headers.map((header, index) => [
      header,
      header ? cellText(row[index] ?? null) : null,
    ])));
}

async function parsePdf(file: File): Promise<CatalogImportRow[]> {
  const { getDocument, GlobalWorkerOptions } = await import('pdfjs-dist/legacy/build/pdf.mjs');
  GlobalWorkerOptions.workerSrc = new URL(
    'pdfjs-dist/legacy/build/pdf.worker.mjs',
    import.meta.url,
  ).toString();
  const pdf = await getDocument({
    data: new Uint8Array(await file.arrayBuffer()),
  }).promise;
  const lines: Array<{ page: number; y: number; cells: Array<{ x: number; text: string }> }> = [];
  for (let pageNumber = 1; pageNumber <= pdf.numPages; pageNumber++) {
    const page = await pdf.getPage(pageNumber);
    const content = await page.getTextContent();
    for (const item of content.items) {
      if (!('str' in item) || !item.str.trim()) continue;
      const x = item.transform[4];
      const y = item.transform[5];
      let line = lines.find(candidate => candidate.page === pageNumber && Math.abs(candidate.y - y) < 3);
      if (!line) {
        line = { page: pageNumber, y, cells: [] };
        lines.push(line);
      }
      line.cells.push({ x, text: item.str.trim() });
    }
  }

  const textRows = lines
    .sort((a, b) => a.page - b.page || b.y - a.y)
    .map(line => {
      const pieces = line.cells.sort((a, b) => a.x - b.x);
      const cells: string[] = [];
      let previousX = Number.NEGATIVE_INFINITY;
      for (const piece of pieces) {
        const separator = piece.x - previousX > 24 ? '\t' : ' ';
        if (cells.length === 0 || separator === '\t') cells.push(piece.text);
        else {
          const lastIndex = cells.length - 1;
          cells[lastIndex] = `${cells[lastIndex] ?? ''} ${piece.text}`;
        }
        previousX = piece.x + piece.text.length * 4;
      }
      return cells;
    })
    .filter(cells => cells.length > 1);

  if (textRows.length < 2) {
    throw new Error('This PDF has no extractable text table. Scanned PDFs and OCR are not supported.');
  }
  const headers = (textRows[0] ?? []).map(header => header.trim());
  return textRows.slice(1)
    .filter(values => values.some((value, index) => value.trim() !== headers[index]))
    .map(values => Object.fromEntries(
    headers.map((header, index) => [header, values[index]?.trim() ?? null]),
    ));
}

function cellText(value: unknown): string | null {
  if (value == null) return null;
  if (value instanceof Date) return value.toISOString().slice(0, 10);
  if (typeof value === 'object' && 'text' in value) return String(value.text);
  if (typeof value === 'object' && 'result' in value) return String(value.result ?? '');
  return String(value).trim();
}
