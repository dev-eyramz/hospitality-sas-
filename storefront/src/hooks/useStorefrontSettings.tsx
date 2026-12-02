import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { api } from '../lib/api';
import { applyBrandColor } from '../lib/theme';

export interface StorefrontSettings {
  shopName: string | null;
  tagline: string | null;
  description: string | null;
  logoUrl: string | null;
  primaryColor: string | null;
  wallpaperUrl: string | null;
  productHoverEffect: 'none' | 'lift' | 'reveal';
  contactPhone: string | null;
  contactEmail: string | null;
  address: string | null;
  openingHours: string | null;
  minOrderAmount: number;
  orderingPaused: boolean;
  pausedMessage: string | null;
  termsAndConditions: string | null;
  privacyPolicy: string | null;
}

interface StorefrontSettingsState {
  settings: StorefrontSettings | null;
  error: string | null;
}

const SettingsCtx = createContext<StorefrontSettingsState>({ settings: null, error: null });

/** Loads the tenant's public branding once and applies its colour. */
export function StorefrontSettingsProvider({ children }: { children: ReactNode }) {
  const [settings, setSettings] = useState<StorefrontSettings | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    api.get<StorefrontSettings>('/settings')
      .then((s) => { if (!cancelled) { setSettings(s); applyBrandColor(s.primaryColor); } })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load storefront settings.');
      });
    return () => { cancelled = true; };
  }, []);

  return <SettingsCtx.Provider value={{ settings, error }}>{children}</SettingsCtx.Provider>;
}

export const useStorefrontSettings = () => useContext(SettingsCtx);
