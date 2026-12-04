import { useState, useEffect, useLayoutEffect, useRef, useSyncExternalStore } from 'react';
import { AlertCircle, Inbox, Loader2, RefreshCw, X } from 'lucide-react';
import { venuesApi, type VenueDto } from '../lib/services';
import { ModuleAccessNotice } from './entitlements/ModuleGate';

type DialogRequest = {
  id: number;
  kind: 'confirm' | 'prompt';
  title: string;
  message: string;
  confirmLabel: string;
  danger: boolean;
  placeholder?: string;
  initialValue?: string;
  required?: boolean;
  inputType?: 'text' | 'number';
};
type DialogEntry = { request: DialogRequest; resolve: (value: boolean | string | null) => void };
type ErrorNotice = { id: number; message: string };
let dialogId = 0;
let activeDialog: DialogEntry | null = null;
const dialogQueue: DialogEntry[] = [];
const dialogListeners = new Set<() => void>();
let errorId = 0;
let errorNotices: ErrorNotice[] = [];
const errorListeners = new Set<() => void>();
const subscribeDialogs = (listener: () => void) => { dialogListeners.add(listener); return () => dialogListeners.delete(listener); };
const getDialogSnapshot = () => activeDialog?.request ?? null;
const subscribeErrors = (listener: () => void) => { errorListeners.add(listener); return () => errorListeners.delete(listener); };
const getErrorSnapshot = () => errorNotices;
function publishDialog() { dialogListeners.forEach(listener => listener()); }
function publishErrors() { errorListeners.forEach(listener => listener()); }

export function showError(message: string) {
  const notice = { id: ++errorId, message: message.trim() || 'Something went wrong. Please try again.' };
  errorNotices = [...errorNotices, notice];
  publishErrors();
  window.setTimeout(() => {
    errorNotices = errorNotices.filter(item => item.id !== notice.id);
    publishErrors();
  }, 9000);
}

export function useDialogAccessibility<T extends HTMLElement>(ref: React.RefObject<T | null>, onClose: () => void, active = true) {
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  useLayoutEffect(() => {
    if (!active) return;
    const dialog = ref.current;
    const previouslyFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    const focusable = () => dialog?.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
    focusable()?.[0]?.focus();
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') { event.preventDefault(); closeRef.current(); return; }
      if (event.key !== 'Tab') return;
      const items = focusable();
      if (!items?.length) { event.preventDefault(); dialog?.focus(); return; }
      const first = items[0]!;
      const last = items[items.length - 1]!;
      if (event.shiftKey && (document.activeElement === first || !dialog?.contains(document.activeElement))) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && (document.activeElement === last || !dialog?.contains(document.activeElement))) { event.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      document.body.style.overflow = previousOverflow;
      previouslyFocused?.focus();
    };
  }, [active]);
}

function requestDialog(options: Omit<DialogRequest, 'id'>) {
  return new Promise<boolean | string | null>(resolve => {
    const entry: DialogEntry = { request: { ...options, id: ++dialogId }, resolve };
    if (activeDialog) dialogQueue.push(entry);
    else activeDialog = entry;
    publishDialog();
  });
}

function finishDialog(value: boolean | string | null) {
  if (!activeDialog) return;
  activeDialog.resolve(value);
  activeDialog = dialogQueue.shift() ?? null;
  publishDialog();
}

export function confirmAction(message: string, options?: { title?: string; confirmLabel?: string; danger?: boolean }) {
  const firstWord = message.trim().match(/^[a-z]+/i)?.[0]?.toLowerCase();
  const labels: Record<string, { title: string; button: string }> = {
    delete: { title: 'Delete this item?', button: 'Delete' },
    remove: { title: 'Remove this item?', button: 'Remove' },
    revoke: { title: 'Revoke access?', button: 'Revoke' },
    deactivate: { title: 'Deactivate this item?', button: 'Deactivate' },
    cancel: { title: 'Cancel this action?', button: 'Cancel action' },
    void: { title: 'Void this item?', button: 'Void' },
    transfer: { title: 'Confirm transfer', button: 'Transfer' },
    start: { title: 'Confirm subscription', button: 'Start subscription' },
    replace: { title: 'Replace existing plan?', button: 'Replace plan' },
    comp: { title: 'Confirm order comp', button: 'Comp order' },
  };
  const inferred = firstWord ? labels[firstWord] : undefined;
  const isDangerous = ['delete', 'remove', 'revoke', 'deactivate', 'cancel', 'void', 'replace', 'comp'].includes(firstWord ?? '');
  return requestDialog({ kind: 'confirm', title: options?.title ?? inferred?.title ?? 'Please confirm', message, confirmLabel: options?.confirmLabel ?? inferred?.button ?? 'Continue', danger: options?.danger ?? isDangerous }).then(value => value === true);
}

export async function promptAction(message: string, options?: { title?: string; confirmLabel?: string; placeholder?: string; initialValue?: string; required?: boolean; inputType?: 'text' | 'number' }) {
  const value = await requestDialog({ kind: 'prompt', title: options?.title ?? 'Enter a value', message, confirmLabel: options?.confirmLabel ?? 'Continue', danger: false, placeholder: options?.placeholder, initialValue: options?.initialValue, required: options?.required, inputType: options?.inputType });
  return typeof value === 'string' ? value : null;
}

export function DialogProvider({ children }: { children: React.ReactNode }) {
  const request = useSyncExternalStore(subscribeDialogs, getDialogSnapshot, () => null);
  const errors = useSyncExternalStore(subscribeErrors, getErrorSnapshot, () => []);
  const [value, setValue] = useState('');
  const [promptError, setPromptError] = useState('');
  const dialogRef = useRef<HTMLFormElement>(null);
  useEffect(() => { setValue(request?.initialValue ?? ''); setPromptError(''); }, [request?.id]);
  useLayoutEffect(() => {
    if (!request) return;
    const dialog = dialogRef.current;
    const previouslyFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    const focusable = () => dialog?.querySelectorAll<HTMLElement>('button:not([disabled]), input:not([disabled]), [tabindex]:not([tabindex="-1"])');
    const target = request.kind === 'prompt' ? dialog?.querySelector<HTMLInputElement>('input') : dialog?.querySelector<HTMLElement>('[data-dialog-cancel]');
    target?.focus();
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') { event.preventDefault(); finishDialog(request.kind === 'confirm' ? false : null); return; }
      if (event.key !== 'Tab') return;
      const items = focusable();
      if (!items?.length) { event.preventDefault(); dialog?.focus(); return; }
      const first = items[0]!;
      const last = items[items.length - 1]!;
      if (event.shiftKey && (document.activeElement === first || !dialog?.contains(document.activeElement))) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && (document.activeElement === last || !dialog?.contains(document.activeElement))) { event.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      document.body.style.overflow = previousOverflow;
      previouslyFocused?.focus();
    };
  }, [request?.id]);

  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    if (!request) return;
    if (request.kind === 'prompt') {
      const trimmed = value.trim();
      if (request.required && !trimmed) { setPromptError('Enter a value to continue.'); return; }
      finishDialog(trimmed);
    } else finishDialog(true);
  };

  return <>{children}
  {errors.length > 0 && <div className="fixed bottom-4 right-4 z-110 flex w-[min(26rem,calc(100vw-2rem))] flex-col gap-2" aria-live="assertive">
    {errors.map(notice => <div key={notice.id} role="alert" className="dialog-error-toast flex items-start gap-3 rounded-xl border border-red-200 bg-white p-4 text-red-900 shadow-xl">
      <AlertCircle className="mt-0.5 shrink-0 text-red-600" size={18} />
      <p className="min-w-0 flex-1 whitespace-pre-wrap wrap-break-word text-sm leading-5">{notice.message}</p>
      <button type="button" onClick={() => { errorNotices = errorNotices.filter(item => item.id !== notice.id); publishErrors(); }} className="rounded-md p-1 text-red-700 hover:bg-red-50" aria-label="Dismiss error"><X size={16} /></button>
    </div>)}
  </div>}
  {request && (
    <div className="fixed inset-0 z-100 flex items-end justify-center bg-slate-950/55 p-0 backdrop-blur-[2px] sm:items-center sm:p-4" onMouseDown={event => { if (event.target === event.currentTarget) finishDialog(request.kind === 'confirm' ? false : null); }}>
      <form ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby={`dialog-title-${request.id}`} onSubmit={submit} className="max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl border border-gray-200 bg-white p-5 pb-[calc(1.25rem+env(safe-area-inset-bottom))] shadow-2xl sm:max-w-md sm:rounded-2xl sm:p-6">
        <div className="flex items-start justify-between gap-4">
          <div><h2 id={`dialog-title-${request.id}`} className="text-lg font-semibold text-gray-900">{request.title}</h2><p className="mt-2 whitespace-pre-wrap wrap-break-word text-sm leading-6 text-gray-600">{request.message}</p></div>
          <button type="button" onClick={() => finishDialog(request.kind === 'confirm' ? false : null)} className="rounded-lg p-1.5 text-gray-400 hover:bg-gray-100 hover:text-gray-700" aria-label="Close dialog"><X size={18} /></button>
        </div>
        {request.kind === 'prompt' && <>
          <input autoFocus type={request.inputType ?? 'text'} value={value} onChange={event => { setValue(event.target.value); setPromptError(''); }} placeholder={request.placeholder} className="input-field mt-4" />
          {promptError && <p role="alert" className="mt-2 text-sm text-red-700">{promptError}</p>}
        </>}
        <div className="mt-6 flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
          <button data-dialog-cancel type="button" onClick={() => finishDialog(request.kind === 'confirm' ? false : null)} className="btn-secondary">Cancel</button>
          <button type="submit" className={request.danger ? 'btn-danger' : 'btn-primary'}>{request.confirmLabel}</button>
        </div>
      </form>
    </div>
  )}</>;
}

export function Modal({ children, onClose, title, wide = false }: { children: React.ReactNode; onClose: () => void; title: string; wide?: boolean }) {
  const dialogRef = useRef<HTMLElement>(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;

  useLayoutEffect(() => {
    const dialog = dialogRef.current;
    const previouslyFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    const focusable = () => dialog?.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
    focusable()?.[0]?.focus();
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') { event.preventDefault(); closeRef.current(); return; }
      if (event.key !== 'Tab') return;
      const items = focusable();
      if (!items?.length) { event.preventDefault(); dialog?.focus(); return; }
      const first = items[0]!;
      const last = items[items.length - 1]!;
      if (event.shiftKey && (document.activeElement === first || !dialog?.contains(document.activeElement))) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && (document.activeElement === last || !dialog?.contains(document.activeElement))) { event.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      document.body.style.overflow = previousOverflow;
      previouslyFocused?.focus();
    };
  }, []);

  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center sm:items-center sm:p-4">
      <button type="button" className="absolute inset-0 bg-slate-950/55 backdrop-blur-[2px]" onClick={onClose} aria-label="Close dialog" />
      <section ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby="app-modal-title" tabIndex={-1} className={`relative max-h-[92dvh] w-full overflow-y-auto rounded-t-2xl border border-gray-200 bg-white shadow-2xl sm:rounded-2xl ${wide ? 'sm:max-w-4xl' : 'sm:max-w-lg'}`}>
        <header className="sticky top-0 z-10 flex items-center justify-between gap-4 border-b border-gray-100 bg-white px-5 py-4 sm:px-6">
          <h2 id="app-modal-title" className="text-lg font-semibold text-gray-900">{title}</h2>
          <button type="button" onClick={onClose} className="rounded-lg p-2 text-gray-500 transition-colors hover:bg-gray-100 hover:text-gray-800" aria-label="Close dialog"><X size={18} /></button>
        </header>
        <div className="p-5 pb-[calc(1.25rem+env(safe-area-inset-bottom))] sm:p-6">{children}</div>
      </section>
    </div>
  );
}

/** Centered loading spinner with optional message */
export function LoadingSpinner({ message }: { message?: string }) {
  return (
    <div className="flex flex-col items-center justify-center py-16">
      <Loader2 className="animate-spin text-brand-600" size={32} />
      {message && <p className="mt-3 text-sm text-gray-500">{message}</p>}
    </div>
  );
}

/** Error banner with optional retry. Surfaces API/server messages clearly. */
export function ErrorBanner({ error, onRetry, className }: { error: string; onRetry?: () => void; className?: string }) {
  const moduleAccessMatch = error.match(/^Module not included in your subscription(?: \[([^\]]+)\])?$/);
  if (moduleAccessMatch) return <ModuleAccessNotice moduleKey={moduleAccessMatch[1]} />;

  return (
    <div role="alert" aria-live="polite" className={`bg-red-50 border border-red-200 rounded-lg p-4 flex items-start gap-3 ${className || ''}`}>
      <AlertCircle size={18} className="text-red-500 mt-0.5 shrink-0" aria-hidden="true" />
      <div className="min-w-0 flex-1">
        <p className="text-sm font-medium text-red-800">Something went wrong</p>
        <p className="mt-1 text-sm text-red-700 whitespace-pre-wrap wrap-break-word">{error}</p>
      </div>
      {onRetry && (
        <button type="button" onClick={onRetry} className="shrink-0 inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2.5 py-1.5 text-sm font-medium text-red-700 hover:bg-red-100">
          <RefreshCw size={14} /> Retry
        </button>
      )}
    </div>
  );
}

/** Empty state placeholder with icon and message */
export function EmptyState({ icon, title, description }: { icon?: React.ReactNode; title: string; description?: string }) {
  return (
    <div className="flex flex-col items-center justify-center py-16 text-center">
      {icon || <Inbox size={40} className="text-gray-300" />}
      <p className="mt-3 text-sm font-medium text-gray-900">{title}</p>
      {description && <p className="mt-1 text-sm text-gray-500">{description}</p>}
    </div>
  );
}

/**
 * Venue selector dropdown — fetches venues from the API and calls
 * `onChange` with the selected venueId. Loads the first venue by default.
 */
export function VenueSelector({ value, onChange, className }: { value?: string; onChange: (venueId: string) => void; className?: string }) {
  const [venues, setVenues] = useState<VenueDto[]>([]);
  const [selected, setSelected] = useState<string>(value || '');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (value !== undefined) setSelected(value);
  }, [value]);

  const load = () => {
    setLoading(true);
    setError(null);
    venuesApi.list()
      .then(v => {
        setVenues(v);
        if (v.length === 0) return;
        const preferred = value || selected;
        const next = v.some(venue => venue.id === preferred) ? preferred : v[0]!.id;
        setSelected(next);
        if (next !== preferred || !preferred) onChange(next);
      })
      .catch(err => setError(err instanceof Error ? err.message : 'Could not load venues.'))
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (loading) {
    return (
      <div className="inline-flex items-center gap-2 text-sm text-gray-500" role="status" aria-live="polite">
        <Loader2 size={16} className="animate-spin text-brand-600" aria-hidden="true" />
        <span>Loading venues...</span>
      </div>
    );
  }

  if (error) {
    return (
      <div role="alert" className="inline-flex flex-wrap items-center gap-2 rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700">
        <AlertCircle size={14} className="shrink-0 text-red-500" aria-hidden="true" />
        <span className="wrap-break-word">{error}</span>
        <button type="button" onClick={load} className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2 py-1 text-xs font-medium text-red-700 hover:bg-red-100">
          <RefreshCw size={12} /> Retry
        </button>
      </div>
    );
  }

  if (venues.length === 0) {
    return <span role="status" className="text-sm text-gray-500">No venues found. Create a venue first.</span>;
  }

  return (
    <select
      value={selected}
      onChange={e => { setSelected(e.target.value); onChange(e.target.value); }}
      className={`input-field w-full min-w-[220px] max-w-full sm:w-auto ${className || ''}`}
    >
      {venues.map(v => (
        <option key={v.id} value={v.id}>{v.name}</option>
      ))}
    </select>
  );
}
