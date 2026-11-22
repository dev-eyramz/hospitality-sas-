import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { api } from '../lib/api';
import { applyBrandColor } from '../lib/theme';

export interface StorefrontSettings {
  tagline: string | null;
  description: string | null;
  logoUrl: string | null;
  primaryColor: string | null;
  contactPhone: string | null;
  contactEmail: string | null;
  address: string | null;
  openingHours: string | null;
  minOrderAmount: number;
  orderingPaused: boolean;
  pausedMessage: string | null;
}

const Ctx = createContext<StorefrontSettings | null>(null);

/** Loads the tenant's public branding once and applies its colour. Failure is non-fatal: defaults apply. */
export function StorefrontSettingsProvider({ children }: { children: ReactNode }) {
  const [settings, setSettings] = useState<StorefrontSettings | null>(null);

  useEffect(() => {
    let cancelled = false;
    api.get<StorefrontSettings>('/settings')
      .then((s) => { if (!cancelled) { setSettings(s); applyBrandColor(s.primaryColor); } })
      .catch(() => { /* default look */ });
    return () => { cancelled = true; };
  }, []);

  return <Ctx.Provider value={settings}>{children}</Ctx.Provider>;
}

export const useStorefrontSettings = () => useContext(Ctx);
