import { useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { ArrowDown, ArrowUp, CornerDownLeft, Search, X } from 'lucide-react';
import { api } from '../../lib/api';

interface SearchResult {
  category: string;
  title: string;
  detail: string;
  url: string;
}

interface GlobalSearchProps {
  scope: 'tenant' | 'platformAdmin';
}

export function GlobalSearch({ scope }: GlobalSearchProps) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [results, setResults] = useState<SearchResult[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [activeIndex, setActiveIndex] = useState(0);
  const [retryKey, setRetryKey] = useState(0);
  const dialogRef = useRef<HTMLDialogElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const navigate = useNavigate();

  const groupedResults = useMemo(() => {
    const groups = new Map<string, SearchResult[]>();
    for (const result of results) {
      const group = groups.get(result.category) ?? [];
      group.push(result);
      groups.set(result.category, group);
    }
    return [...groups.entries()];
  }, [results]);

  useEffect(() => {
    const handleShortcut = (event: globalThis.KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        setOpen(true);
      }
    };
    window.addEventListener('keydown', handleShortcut);
    return () => window.removeEventListener('keydown', handleShortcut);
  }, []);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
    if (open) requestAnimationFrame(() => inputRef.current?.focus());
  }, [open]);

  useEffect(() => {
    if (!open) return;
    document.getElementById(`global-search-option-${activeIndex}`)?.scrollIntoView({ block: 'nearest' });
  }, [activeIndex, open]);

  useEffect(() => {
    const term = query.trim();
    if (!open || term.length < 2) {
      setResults([]);
      setError(null);
      setLoading(false);
      return;
    }

    let active = true;
    setLoading(true);
    setError(null);
    const timeout = window.setTimeout(() => {
      const endpoint = scope === 'platformAdmin' ? '/platform-admin/search' : '/search';
      api.get<SearchResult[]>(endpoint, { q: term })
        .then(data => {
          if (active) {
            setResults(data);
            setActiveIndex(0);
          }
        })
        .catch((reason: unknown) => {
          if (active) {
            setResults([]);
            setError(reason instanceof Error ? reason.message : 'Search could not be completed.');
          }
        })
        .finally(() => {
          if (active) setLoading(false);
        });
    }, 220);

    return () => {
      active = false;
      window.clearTimeout(timeout);
    };
  }, [open, query, retryKey, scope]);

  const close = () => {
    setOpen(false);
    setQuery('');
    setResults([]);
    setError(null);
  };

  const openResult = (result: SearchResult) => {
    navigate(result.url);
    close();
  };

  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown' && results.length > 0) {
      event.preventDefault();
      setActiveIndex(index => (index + 1) % results.length);
    } else if (event.key === 'ArrowUp' && results.length > 0) {
      event.preventDefault();
      setActiveIndex(index => (index - 1 + results.length) % results.length);
    } else if (event.key === 'Enter' && results[activeIndex]) {
      event.preventDefault();
      openResult(results[activeIndex]);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      close();
    }
  };

  let flatIndex = -1;

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        className="inline-flex h-9 items-center gap-2 rounded-lg border border-gray-200 bg-white px-2.5 text-sm text-gray-600 transition-colors hover:border-gray-300 hover:bg-gray-50 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 sm:px-3"
        aria-label="Open search"
      >
        <Search size={16} aria-hidden="true" />
        <span className="hidden sm:inline">Search</span>
        <kbd className="hidden rounded border border-gray-200 bg-gray-50 px-1.5 py-0.5 text-[10px] font-medium text-gray-500 sm:inline">⌘K</kbd>
      </button>

      <dialog
        ref={dialogRef}
        aria-label={scope === 'platformAdmin' ? 'Search platform records' : 'Search workspace'}
        onClose={() => setOpen(false)}
        onCancel={event => {
          event.preventDefault();
          close();
        }}
        onClick={event => {
          if (event.target === dialogRef.current) close();
        }}
        className="m-auto w-[calc(100vw-2rem)] max-w-2xl overflow-hidden rounded-xl border border-gray-200 bg-white p-0 text-gray-900 shadow-xl backdrop:bg-gray-950/45"
      >
        <div className="flex items-center gap-3 border-b border-gray-200 px-4 py-3.5">
          <Search size={20} className="shrink-0 text-gray-500" aria-hidden="true" />
          <input
            ref={inputRef}
            type="search"
            role="combobox"
            aria-autocomplete="list"
            aria-expanded={open && !loading && results.length > 0}
            aria-controls={results.length > 0 ? `global-search-results-${scope}` : undefined}
            aria-activedescendant={results[activeIndex] && !loading ? `global-search-option-${activeIndex}` : undefined}
            aria-label={scope === 'platformAdmin' ? 'Search platform records' : 'Search workspace records'}
            placeholder={scope === 'platformAdmin' ? 'Search tenants, admins, subscriptions…' : 'Search customers, orders, staff, and more…'}
            value={query}
            maxLength={100}
            onChange={event => setQuery(event.target.value)}
            onKeyDown={handleKeyDown}
            className="min-w-0 flex-1 border-0 bg-transparent p-0 text-base text-gray-900 outline-none placeholder:text-gray-500 focus:ring-0"
          />
          <button
            type="button"
            onClick={close}
            className="rounded-md p-1.5 text-gray-500 transition-colors hover:bg-gray-100 hover:text-gray-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500"
            aria-label="Close search"
          >
            <X size={18} />
          </button>
        </div>

        <div aria-busy={loading} className="max-h-[min(60vh,28rem)] overflow-y-auto p-2">
          {query.trim().length < 2 && (
            <p className="px-3 py-8 text-center text-sm text-gray-600">Type at least 2 characters to search records you can access.</p>
          )}

          {loading && (
            <div className="space-y-2 p-2" aria-label="Searching" role="status">
              <span className="sr-only">Searching records</span>
              <div className="h-10 animate-pulse rounded-md bg-gray-100" />
              <div className="h-10 animate-pulse rounded-md bg-gray-100" />
              <div className="h-10 animate-pulse rounded-md bg-gray-100" />
            </div>
          )}

          {error && !loading && (
            <div role="alert" className="flex flex-wrap items-center justify-center gap-3 px-3 py-8 text-sm text-red-700">
              <span>{error}</span>
              <button
                type="button"
                onClick={() => setRetryKey(value => value + 1)}
                className="font-semibold underline underline-offset-2 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-red-500"
              >
                Try again
              </button>
            </div>
          )}

          {!loading && !error && query.trim().length >= 2 && results.length === 0 && (
            <p className="px-3 py-8 text-center text-sm text-gray-600">No matching records were found in the areas available to you.</p>
          )}

          {!loading && !error && results.length > 0 && (
            <div id={`global-search-results-${scope}`} role="listbox" aria-label="Search results">
              {groupedResults.map(([category, items]) => (
                <div key={category} role="group" aria-label={category} className="mb-2 last:mb-0">
                  <h2 aria-hidden="true" className="px-3 pb-1 pt-2 text-xs font-semibold uppercase tracking-wide text-gray-500">{category}</h2>
                  {items.map(item => {
                    flatIndex += 1;
                    const index = flatIndex;
                    return (
                      <button
                        key={`${item.category}-${item.title}-${item.url}-${index}`}
                        id={`global-search-option-${index}`}
                        type="button"
                        role="option"
                        aria-selected={activeIndex === index}
                        onMouseEnter={() => setActiveIndex(index)}
                        onClick={() => openResult(item)}
                        className={`flex w-full items-center justify-between gap-4 rounded-lg px-3 py-2.5 text-left focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 ${
                          activeIndex === index ? 'bg-brand-50 text-brand-950' : 'text-gray-900 hover:bg-gray-50'
                        }`}
                      >
                        <span className="min-w-0">
                          <span className="block truncate text-sm font-medium">{item.title}</span>
                          <span className="mt-0.5 block truncate text-xs text-gray-600">{item.detail}</span>
                        </span>
                        <span className="shrink-0 text-xs text-gray-500">{item.category}</span>
                      </button>
                    );
                  })}
                </div>
              ))}
            </div>
          )}
        </div>

        <div className="flex items-center justify-between gap-3 border-t border-gray-200 bg-gray-50 px-4 py-2.5 text-xs text-gray-600">
          <span>{scope === 'platformAdmin' ? 'Platform metadata only' : 'Results respect your workspace access'}</span>
          <span className="hidden items-center gap-3 sm:flex">
            <span className="inline-flex items-center gap-1"><ArrowUp size={12} /> <ArrowDown size={12} /> Navigate</span>
            <span className="inline-flex items-center gap-1"><CornerDownLeft size={12} /> Open</span>
            <span>Esc Close</span>
          </span>
        </div>
      </dialog>
    </>
  );
}
