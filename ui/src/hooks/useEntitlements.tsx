import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { tenantSubscriptionApi, type TenantEntitlementsResponse } from '../lib/services';

type EntitlementsContextValue = {
  loading: boolean;
  error: string | null;
  legacyAllowAll: boolean;
  entitlementUiMode: 'hide' | 'lock';
  entitlements: TenantEntitlementsResponse | null;
  hasModule: (moduleKey?: string | null) => boolean;
  refresh: () => Promise<void>;
};

const EntitlementsContext = createContext<EntitlementsContextValue>({
  loading: true, error: null, legacyAllowAll: true, entitlementUiMode: 'hide', entitlements: null, hasModule: () => true, refresh: async () => {},
});

export function EntitlementsProvider({ children }: { children: ReactNode }) {
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [entitlements, setEntitlements] = useState<TenantEntitlementsResponse | null>(null);

  const refresh = async () => {
    try {
      setLoading(true);
      setError(null);
      const data = await tenantSubscriptionApi.entitlements();
      setEntitlements(data);
    } catch (e: any) {
      // Fail open in UI; API remains authoritative.
      setError(e?.message || 'Failed to load entitlements');
      setEntitlements({ tenantId: '', planKey: null, subscriptionStatus: null, legacyAllowAll: true, entitlementUiMode: 'hide', entitlements: [] });
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { void refresh(); }, []);

  const value = useMemo<EntitlementsContextValue>(() => {
    const legacyAllowAll = entitlements?.legacyAllowAll ?? true;
    const entitlementUiMode = entitlements?.entitlementUiMode === 'lock' ? 'lock' : 'hide';
    const keys = new Set((entitlements?.entitlements ?? []).map(e => e.moduleKey));
    return {
      loading,
      error,
      legacyAllowAll,
      entitlementUiMode,
      entitlements,
      hasModule: (moduleKey?: string | null) => {
        if (!moduleKey) return true;
        if (legacyAllowAll) return true;
        return keys.has(moduleKey);
      },
      refresh,
    };
  }, [loading, error, entitlements]);

  return <EntitlementsContext.Provider value={value}>{children}</EntitlementsContext.Provider>;
}

export function useEntitlements() {
  return useContext(EntitlementsContext);
}
