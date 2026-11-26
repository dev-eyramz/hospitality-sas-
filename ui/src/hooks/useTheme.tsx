import { createContext, useContext, useEffect, useLayoutEffect, useMemo, useState, type ReactNode } from 'react';
import { useLocation } from 'react-router-dom';

export type ThemePreference = 'light' | 'dark' | 'system';

interface ThemeContextValue {
  preference: ThemePreference;
  setPreference: (preference: ThemePreference) => void;
  resolvedTheme: 'light' | 'dark';
}

const STORAGE_KEYS = {
  tenant: 'hospitalityos-theme-preference',
  platformAdmin: 'hospitalityos-platform-admin-theme-preference',
} as const;
const ThemeContext = createContext<ThemeContextValue | null>(null);

function readPreference(storageKey: string): ThemePreference {
  try {
    const value = localStorage.getItem(storageKey);
    return value === 'light' || value === 'dark' || value === 'system' ? value : 'system';
  } catch {
    return 'system';
  }
}

export function ThemeProvider({ children }: { children: ReactNode }) {
  const { pathname } = useLocation();
  const scope = pathname === '/admin' || pathname.startsWith('/admin/') ? 'platformAdmin' : 'tenant';
  const storageKey = STORAGE_KEYS[scope];
  const [preferences, setPreferences] = useState<Record<keyof typeof STORAGE_KEYS, ThemePreference>>(() => ({
    tenant: readPreference(STORAGE_KEYS.tenant),
    platformAdmin: readPreference(STORAGE_KEYS.platformAdmin),
  }));
  const preference = preferences[scope];
  const [systemTheme, setSystemTheme] = useState<'light' | 'dark'>(() =>
    window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'
  );
  const resolvedTheme = preference === 'system' ? systemTheme : preference;

  const setPreference = (next: ThemePreference) => setPreferences(current => ({ ...current, [scope]: next }));

  useEffect(() => {
    try { localStorage.setItem(storageKey, preference); } catch { /* storage can be unavailable */ }
  }, [preference, storageKey]);

  useEffect(() => {
    const media = window.matchMedia?.('(prefers-color-scheme: dark)');
    if (!media) return;
    const update = () => setSystemTheme(media.matches ? 'dark' : 'light');
    update();
    media.addEventListener?.('change', update);
    return () => media.removeEventListener?.('change', update);
  }, []);

  useLayoutEffect(() => {
    const root = document.documentElement;
    root.dataset.theme = resolvedTheme;
    root.style.colorScheme = resolvedTheme;
  }, [resolvedTheme]);

  const value = useMemo(() => ({ preference, setPreference, resolvedTheme }), [preference, resolvedTheme, scope]);
  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export function useTheme() {
  const context = useContext(ThemeContext);
  if (!context) throw new Error('useTheme must be used inside ThemeProvider');
  return context;
}
