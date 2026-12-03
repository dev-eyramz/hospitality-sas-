import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { api } from '../lib/api';
import { applyBrandColor } from '../lib/theme';

export interface StorefrontPageBlock {
  id: string;
  type: 'hero' | 'text' | 'image' | 'menu' | 'cta';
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

export interface StorefrontSettings {
  storefrontSlug: string | null;
  shopName: string | null;
  tagline: string | null;
  description: string | null;
  headerContent: string | null;
  footerContent: string | null;
  logoUrl: string | null;
  bannerImageUrl: string | null;
  primaryColor: string | null;
  wallpaperUrl: string | null;
  productHoverEffect: 'none' | 'lift' | 'reveal' | 'scale' | 'glow';
  productTransition: 'none' | 'fast' | 'smooth' | 'slow';
  contactPhone: string | null;
  contactEmail: string | null;
  address: string | null;
  openingHours: string | null;
  minOrderAmount: number;
  orderingPaused: boolean;
  pausedMessage: string | null;
  termsAndConditions: string | null;
  privacyPolicy: string | null;
  pageBuilder: StorefrontPageBuilder | null;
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
