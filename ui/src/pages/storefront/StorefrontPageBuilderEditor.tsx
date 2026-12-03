import { useMemo, useRef, useState, type DragEvent } from 'react';
import { ArrowDown, ArrowUp, GripVertical, Plus, Trash2 } from 'lucide-react';

export type StorefrontBlockType = 'hero' | 'text' | 'image' | 'menu' | 'cta';

export interface StorefrontPageBlock {
  id: string;
  type: StorefrontBlockType;
  column: number;
  row: number;
  columnSpan: number;
  rowSpan: number;
  title: string | null;
  text: string | null;
  imageUrl: string | null;
  buttonLabel: string | null;
  buttonUrl: string | null;
  productCategory: string | null;
}

export interface StorefrontPageSection {
  id: string;
  name: string;
  visible: boolean;
  blocks: StorefrontPageBlock[];
}

export interface StorefrontPageBuilder {
  version: number;
  sections: StorefrontPageSection[];
}

function createId() {
  return crypto.randomUUID();
}

function createBlock(type: StorefrontBlockType): StorefrontPageBlock {
  const defaults: Record<StorefrontBlockType, Pick<StorefrontPageBlock, 'title' | 'text' | 'columnSpan' | 'rowSpan'>> = {
    hero: { title: 'Your headline', text: 'Introduce your store to customers.', columnSpan: 12, rowSpan: 5 },
    text: { title: 'About this section', text: 'Add a short, useful message for visitors.', columnSpan: 6, rowSpan: 4 },
    image: { title: 'Image', text: null, columnSpan: 6, rowSpan: 5 },
    menu: { title: 'Our menu', text: null, columnSpan: 12, rowSpan: 8 },
    cta: { title: 'Ready to order?', text: 'Explore what is available today.', columnSpan: 6, rowSpan: 4 },
  };
  const preset = defaults[type];
  return {
    id: createId(),
    type,
    column: 0,
    row: 0,
    columnSpan: preset.columnSpan,
    rowSpan: preset.rowSpan,
    title: preset.title,
    text: preset.text,
    imageUrl: null,
    buttonLabel: type === 'cta' || type === 'hero' ? 'Browse the menu' : null,
    buttonUrl: type === 'cta' || type === 'hero' ? '#menu' : null,
    productCategory: null,
  };
}

export function createDefaultPageBuilder(): StorefrontPageBuilder {
  return {
    version: 1,
    sections: [
      {
        id: createId(),
        name: 'Welcome',
        visible: true,
        blocks: [createBlock('hero')],
      },
      {
        id: createId(),
        name: 'Menu',
        visible: true,
        blocks: [{ ...createBlock('menu'), id: createId(), columnSpan: 12 }],
      },
    ],
  };
}

export function StorefrontPageBuilderEditor({
  value,
  onChange,
}: {
  value: StorefrontPageBuilder;
  onChange: (page: StorefrontPageBuilder) => void;
}) {
  const [selectedSectionId, setSelectedSectionId] = useState(value.sections[0]?.id ?? '');
  const [draggedBlockId, setDraggedBlockId] = useState<string | null>(null);
  const canvasRef = useRef<HTMLDivElement>(null);
  const selectedSection = useMemo(
    () => value.sections.find(section => section.id === selectedSectionId) ?? value.sections[0] ?? null,
    [selectedSectionId, value.sections],
  );
  const inputClass = 'w-full rounded-md border border-gray-300 bg-white px-2.5 py-2 text-sm text-gray-900 focus:border-indigo-600 focus:outline-none focus:ring-2 focus:ring-indigo-600/20';
  const labelClass = 'block text-xs font-medium text-gray-700';

  function updateSection(sectionId: string, patch: Partial<StorefrontPageSection>) {
    onChange({
      ...value,
      sections: value.sections.map(section => section.id === sectionId ? { ...section, ...patch } : section),
    });
  }

  function updateBlock(blockId: string, patch: Partial<StorefrontPageBlock>) {
    if (!selectedSection) return;
    updateSection(selectedSection.id, {
      blocks: selectedSection.blocks.map(block => block.id === blockId ? { ...block, ...patch } : block),
    });
  }

  function updateBlockNumber(
    blockId: string,
    field: 'column' | 'row' | 'columnSpan' | 'rowSpan',
    value: number,
  ) {
    if (field === 'column') updateBlock(blockId, { column: value });
    else if (field === 'row') updateBlock(blockId, { row: value });
    else if (field === 'columnSpan') updateBlock(blockId, { columnSpan: value });
    else updateBlock(blockId, { rowSpan: value });
  }

  function moveSection(index: number, direction: -1 | 1) {
    const target = index + direction;
    if (target < 0 || target >= value.sections.length) return;
    const sections = [...value.sections];
    const sourceSection = sections[index];
    const targetSection = sections[target];
    if (!sourceSection || !targetSection) return;
    sections[index] = targetSection;
    sections[target] = sourceSection;
    onChange({ ...value, sections });
  }

  function addSection() {
    const section: StorefrontPageSection = {
      id: createId(),
      name: 'New section',
      visible: true,
      blocks: [createBlock('text')],
    };
    onChange({ ...value, sections: [...value.sections, section] });
    setSelectedSectionId(section.id);
  }

  function removeSection(sectionId: string) {
    const sections = value.sections.filter(section => section.id !== sectionId);
    onChange({ ...value, sections });
    if (selectedSectionId === sectionId) setSelectedSectionId(sections[0]?.id ?? '');
  }

  function addBlock(type: StorefrontBlockType) {
    if (!selectedSection) return;
    const block = createBlock(type);
    const nextRow = selectedSection.blocks.reduce(
      (row, existing) => Math.max(row, existing.row + existing.rowSpan),
      0,
    );
    block.row = Math.min(nextRow, 20 - block.rowSpan);
    updateSection(selectedSection.id, { blocks: [...selectedSection.blocks, block] });
  }

  function placeDraggedBlock(event: DragEvent<HTMLDivElement>) {
    event.preventDefault();
    const block = selectedSection?.blocks.find(candidate => candidate.id === draggedBlockId);
    const canvas = canvasRef.current;
    if (!block || !canvas) return;
    const bounds = canvas.getBoundingClientRect();
    const relativeX = Math.max(0, Math.min(1, (event.clientX - bounds.left) / bounds.width));
    const relativeY = Math.max(0, event.clientY - bounds.top);
    updateBlock(block.id, {
      column: Math.min(12 - block.columnSpan, Math.floor(relativeX * 12)),
      row: Math.min(20 - block.rowSpan, Math.floor(relativeY / 40)),
    });
    setDraggedBlockId(null);
  }

  return (
    <section aria-labelledby="builder-title" className="space-y-5 border-y border-gray-200 py-6">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 id="builder-title" className="text-lg font-semibold text-gray-900">Build your storefront page</h2>
          <p className="mt-1 max-w-2xl text-sm text-gray-600">
            Arrange sections, then drag blocks on the 12-column canvas or edit their position and size.
            Blocks render as safe, responsive content; storefront products stay connected to your menu.
          </p>
        </div>
        <button type="button" onClick={addSection} className="inline-flex items-center gap-2 rounded-md border border-gray-300 bg-white px-3 py-2 text-sm font-medium text-gray-800 hover:bg-gray-50">
          <Plus size={16} aria-hidden="true" /> Add section
        </button>
      </div>

      <div className="grid gap-5 lg:grid-cols-[240px_minmax(0,1fr)]">
        <nav aria-label="Storefront sections" className="space-y-2">
          {value.sections.map((section, index) => (
            <div key={section.id} className={`flex items-center gap-1 rounded-md border p-2 ${selectedSection?.id === section.id ? 'border-indigo-600 bg-indigo-50' : 'border-gray-200 bg-white'}`}>
              <button
                type="button"
                onClick={() => setSelectedSectionId(section.id)}
                className="min-w-0 flex-1 truncate px-1 py-1 text-left text-sm font-medium text-gray-900"
                aria-current={selectedSection?.id === section.id ? 'page' : undefined}
              >
                {section.name || 'Untitled section'}
              </button>
              <button type="button" onClick={() => moveSection(index, -1)} disabled={index === 0} aria-label={`Move ${section.name} up`} className="rounded p-1 text-gray-600 hover:bg-white disabled:opacity-30">
                <ArrowUp size={15} aria-hidden="true" />
              </button>
              <button type="button" onClick={() => moveSection(index, 1)} disabled={index === value.sections.length - 1} aria-label={`Move ${section.name} down`} className="rounded p-1 text-gray-600 hover:bg-white disabled:opacity-30">
                <ArrowDown size={15} aria-hidden="true" />
              </button>
            </div>
          ))}
          {value.sections.length === 0 && <p className="text-sm text-gray-600">Add a section to begin.</p>}
        </nav>

        {selectedSection && (
          <div className="min-w-0 space-y-4">
            <div className="flex flex-wrap items-end gap-3">
              <label className={`${labelClass} min-w-48 flex-1`}>
                Section name
                <input className={`mt-1 ${inputClass}`} maxLength={100} value={selectedSection.name} onChange={event => updateSection(selectedSection.id, { name: event.target.value })} />
              </label>
              <label className="flex items-center gap-2 pb-2 text-sm text-gray-700">
                <input type="checkbox" checked={selectedSection.visible} onChange={event => updateSection(selectedSection.id, { visible: event.target.checked })} />
                Published
              </label>
              <button type="button" onClick={() => removeSection(selectedSection.id)} className="inline-flex items-center gap-2 rounded-md border border-gray-300 px-3 py-2 text-sm text-gray-700 hover:bg-gray-50">
                <Trash2 size={15} aria-hidden="true" /> Remove section
              </button>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <span className="mr-1 text-xs font-semibold uppercase tracking-wide text-gray-500">Add block</span>
              {(['hero', 'text', 'image', 'menu', 'cta'] as const).map(type => (
                <button key={type} type="button" onClick={() => addBlock(type)} className="rounded-md border border-gray-300 bg-white px-2.5 py-1.5 text-xs font-medium capitalize text-gray-800 hover:bg-gray-50">
                  {type === 'cta' ? 'Call to action' : type}
                </button>
              ))}
            </div>

            <div
              ref={canvasRef}
              onDragOver={event => event.preventDefault()}
              onDrop={placeDraggedBlock}
              className="grid min-h-[440px] grid-cols-12 auto-rows-[32px] gap-2 overflow-hidden rounded-lg border border-dashed border-gray-400 bg-gray-50 p-3"
              aria-label="Drag blocks to arrange their placement"
            >
              {selectedSection.blocks.map(block => (
                <div
                  key={block.id}
                  draggable
                  onDragStart={() => setDraggedBlockId(block.id)}
                  onDragEnd={() => setDraggedBlockId(null)}
                  style={{
                    gridColumn: `${block.column + 1} / span ${block.columnSpan}`,
                    gridRow: `${block.row + 1} / span ${block.rowSpan}`,
                  }}
                  className={`group relative min-h-0 overflow-hidden rounded-md border border-indigo-200 bg-white p-2 text-gray-800 shadow-sm ${draggedBlockId === block.id ? 'opacity-50' : ''}`}
                >
                  <GripVertical className="absolute right-2 top-2 text-gray-400" size={15} aria-hidden="true" />
                  {block.imageUrl && <img src={block.imageUrl} alt="" className="mb-1 h-10 w-full rounded object-cover" />}
                  <p className="truncate text-xs font-semibold">{block.title || (block.type === 'menu' ? 'Live menu' : block.type)}</p>
                  {block.text && <p className="mt-1 line-clamp-2 text-[11px] text-gray-600">{block.text}</p>}
                  {block.type === 'menu' && <p className="mt-1 text-[11px] text-indigo-700">Live products from your menu</p>}
                </div>
              ))}
              {selectedSection.blocks.length === 0 && (
                <p className="col-span-12 row-span-3 self-center text-center text-sm text-gray-500">Add a block, then place it on the canvas.</p>
              )}
            </div>

            <div className="space-y-4">
              {selectedSection.blocks.map((block, index) => (
                <fieldset key={block.id} className="space-y-3 rounded-md border border-gray-200 p-3">
                  <legend className="px-1 text-sm font-semibold capitalize text-gray-800">{block.type === 'cta' ? 'Call to action' : block.type} block {index + 1}</legend>
                  <div className="grid gap-3 sm:grid-cols-4">
                    {([
                      ['column', 'Column', 0, 11],
                      ['row', 'Row', 0, 20],
                      ['columnSpan', 'Width', 1, 12],
                      ['rowSpan', 'Height', 1, 20],
                    ] as const).map(([field, caption, min, max]) => (
                      <label key={field} className={labelClass}>
                        {caption}
                        <input
                          className={`mt-1 ${inputClass}`}
                          type="number"
                          min={min}
                          max={field === 'column' ? 12 - block.columnSpan
                            : field === 'columnSpan' ? 12 - block.column
                              : field === 'row' ? 20 - block.rowSpan
                                : field === 'rowSpan' ? 20 - block.row
                              : max}
                          value={block[field]}
                          onChange={event => updateBlockNumber(block.id, field, Number(event.target.value))}
                        />
                      </label>
                    ))}
                  </div>
                  {block.type !== 'menu' && (
                    <>
                      <label className={labelClass}>
                        Heading
                        <input className={`mt-1 ${inputClass}`} maxLength={200} value={block.title ?? ''} onChange={event => updateBlock(block.id, { title: event.target.value || null })} />
                      </label>
                      <label className={labelClass}>
                        Text
                        <textarea className={`mt-1 ${inputClass}`} rows={3} maxLength={2000} value={block.text ?? ''} onChange={event => updateBlock(block.id, { text: event.target.value || null })} />
                      </label>
                    </>
                  )}
                  {(block.type === 'image' || block.type === 'hero') && (
                    <label className={labelClass}>
                      Image URL
                      <input className={`mt-1 ${inputClass}`} maxLength={500} type="url" value={block.imageUrl ?? ''} onChange={event => updateBlock(block.id, { imageUrl: event.target.value || null })} placeholder="https://… or uploaded image path" />
                    </label>
                  )}
                  {(block.type === 'hero' || block.type === 'cta') && (
                    <div className="grid gap-3 sm:grid-cols-2">
                      <label className={labelClass}>
                        Button label
                        <input className={`mt-1 ${inputClass}`} maxLength={80} value={block.buttonLabel ?? ''} onChange={event => updateBlock(block.id, { buttonLabel: event.target.value || null })} />
                      </label>
                      <label className={labelClass}>
                        Button link
                        <input className={`mt-1 ${inputClass}`} maxLength={500} value={block.buttonUrl ?? ''} onChange={event => updateBlock(block.id, { buttonUrl: event.target.value || null })} placeholder="#menu or https://…" />
                      </label>
                    </div>
                  )}
                  {block.type === 'menu' && (
                    <label className={labelClass}>
                      Menu category (optional)
                      <input className={`mt-1 ${inputClass}`} maxLength={100} value={block.productCategory ?? ''} onChange={event => updateBlock(block.id, { productCategory: event.target.value || null })} />
                    </label>
                  )}
                  <button type="button" onClick={() => updateSection(selectedSection.id, { blocks: selectedSection.blocks.filter(item => item.id !== block.id) })} className="text-sm font-medium text-red-700 underline underline-offset-2">
                    Remove block
                  </button>
                </fieldset>
              ))}
            </div>
          </div>
        )}
      </div>
    </section>
  );
}
