import { useState, useEffect, useCallback } from 'react';

interface UseApiState<T> {
  data: T | null;
  loading: boolean;
  error: string | null;
}

/**
 * Generic data-fetching hook. Pass an async function that returns data;
 * it handles loading, error, and refresh. The fetcher is called on mount
 * and whenever `refresh()` is invoked.
 *
 * Usage:
 *   const { data, loading, error, refresh } = useApi(() => venuesApi.list());
 */
export function useApi<T>(fetcher: () => Promise<T>, deps: unknown[] = [], enabled = true) {
  const [state, setState] = useState<UseApiState<T>>({
    data: null,
    loading: true,
    error: null,
  });

  const execute = useCallback(async (options?: { background?: boolean }) => {
    const background = options?.background === true;
    setState(prev => ({
      ...prev,
      loading: background && prev.data !== null ? prev.loading : true,
      error: null,
    }));
    try {
      const data = await fetcher();
      setState({ data, loading: false, error: null });
    } catch (err) {
      setState(prev => ({
        data: background ? prev.data : null,
        loading: false,
        error: err instanceof Error ? err.message : 'Unknown error',
      }));
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);

  useEffect(() => {
    if (enabled) {
      execute();
    } else {
      setState({ data: null, loading: false, error: null });
    }
  }, [execute, enabled]);

  const refresh = useCallback(() => execute(), [execute]);
  const refreshInBackground = useCallback(() => execute({ background: true }), [execute]);

  return { ...state, refresh, refreshInBackground };
}

/**
 * Mutation helper — returns a function that executes an async action
 * and tracks loading/error state. Does NOT auto-execute on mount.
 *
 * Usage:
 *   const { execute: createVenue, loading, error } = useMutation(
 *     (data: CreateVenueRequest) => venuesApi.create(data)
 *   );
 *   await createVenue({ name: 'New', venueType: 'Restaurant' });
 */
export function useMutation<TArgs extends unknown[], TResult>(
  action: (...args: TArgs) => Promise<TResult>
) {
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const execute = useCallback(async (...args: TArgs): Promise<TResult | null> => {
    setLoading(true);
    setError(null);
    try {
      const result = await action(...args);
      return result;
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Unknown error';
      setError(msg);
      return null;
    } finally {
      setLoading(false);
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [action]);

  return { execute, loading, error };
}
