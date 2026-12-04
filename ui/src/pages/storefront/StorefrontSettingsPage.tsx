import { useEffect, useState } from 'react';
import { api } from '../../lib/api';
import { LoadingSpinner } from '../../components/shared';
import {
  createDefaultPageBuilder,
  StorefrontPageBuilderEditor,
  type StorefrontPageBuilder,
} from './StorefrontPageBuilderEditor';

interface Settings {
  storefrontSlug: string | null; tagline: string | null; description: string | null;
  headerContent: string | null; footerContent: string | null; bannerImageUrl: string | null;
  logoUrl: string | null; primaryColor: string | null;
  wallpaperUrl: string | null; productHoverEffect: 'none' | 'lift' | 'reveal' | 'scale' | 'glow';
  productTransition: 'none' | 'fast' | 'smooth' | 'slow';
  contactPhone: string | null; contactEmail: string | null; address: string | null; openingHours: string | null;
  minOrderAmount: number; orderingPaused: boolean; pausedMessage: string | null;
  shopName: string | null; termsAndConditions: string | null; privacyPolicy: string | null;
  pageBuilder: StorefrontPageBuilder | null;
}

/** Tenant-admin editor for what customers see on the storefront (StorefrontSettingsController, Owner/Manager). */
export function StorefrontSettingsPage() {
  const [form, setForm] = useState<Settings | null>(null);
  const [saving, setSaving] = useState(false);
  const [uploadingLogo, setUploadingLogo] = useState(false);
  const [uploadingWallpaper, setUploadingWallpaper] = useState(false);
  const [uploadingBanner, setUploadingBanner] = useState(false);
  const [msg, setMsg] = useState<{ ok: boolean; text: string } | null>(null);

  useEffect(() => {
    api.get<Settings>('/storefront/settings')
      .then(settings => setForm({
        ...settings,
        pageBuilder: settings.pageBuilder ?? createDefaultPageBuilder(),
      }))
      .catch((e) => setMsg({ ok: false, text: e instanceof Error ? e.message : 'Could not load settings.' }));
  }, []);

  if (!form) return msg ? <p className="text-red-600 text-sm">{msg.text}</p> : <LoadingSpinner message="Loading…" />;

  const text = (k: keyof Settings) => (e: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) =>
    setForm({ ...form, [k]: e.target.value });

  async function save(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true); setMsg(null);
    try {
      await api.put('/storefront/settings', { ...form, minOrderAmount: Number(form!.minOrderAmount) || 0 });
      setMsg({ ok: true, text: 'Saved and published. Changes appear on your customer storefront immediately.' });
    } catch (err) {
      setMsg({ ok: false, text: err instanceof Error ? err.message : 'Could not save.' });
    } finally { setSaving(false); }
  }

  async function uploadLogo(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    setUploadingLogo(true);
    setMsg(null);
    try {
      const body = new FormData();
      body.append('file', file);
      const result = await api.postFormData<{ logoUrl: string }>('/storefront/settings/logo', body);
      setForm(current => current ? { ...current, logoUrl: result.logoUrl } : current);
      setMsg({ ok: true, text: 'Logo uploaded and saved.' });
    } catch (err) {
      setMsg({ ok: false, text: err instanceof Error ? err.message : 'Could not upload logo.' });
    } finally {
      setUploadingLogo(false);
      e.target.value = '';
    }
  }

  async function uploadWallpaper(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    setUploadingWallpaper(true);
    setMsg(null);
    try {
      const body = new FormData();
      body.append('file', file);
      const result = await api.postFormData<{ wallpaperUrl: string }>('/storefront/settings/wallpaper', body);
      setForm(current => current ? { ...current, wallpaperUrl: result.wallpaperUrl } : current);
      setMsg({ ok: true, text: 'Wallpaper uploaded and saved.' });
    } catch (err) {
      setMsg({ ok: false, text: err instanceof Error ? err.message : 'Could not upload wallpaper.' });
    } finally {
      setUploadingWallpaper(false);
      e.target.value = '';
    }
  }

  async function uploadBanner(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    setUploadingBanner(true);
    setMsg(null);
    try {
      const body = new FormData();
      body.append('file', file);
      const result = await api.postFormData<{ bannerImageUrl: string }>('/storefront/settings/banner', body);
      setForm(current => current ? { ...current, bannerImageUrl: result.bannerImageUrl } : current);
      setMsg({ ok: true, text: 'Banner image uploaded and saved.' });
    } catch (err) {
      setMsg({ ok: false, text: err instanceof Error ? err.message : 'Could not upload banner image.' });
    } finally {
      setUploadingBanner(false);
      e.target.value = '';
    }
  }

  const input = 'w-full border rounded-lg px-3 py-2 text-sm';
  const label = 'block text-sm font-medium text-gray-700 mb-1';
  const hostname = window.location.hostname;
  const subdomain = localStorage.getItem('tenant_subdomain');
  const storefrontHostname = (hostname === 'localhost' || hostname === '127.0.0.1') && subdomain
    ? `${subdomain}.localhost`
    : hostname;
  const storefrontPath = form.storefrontSlug ? `/shop/${form.storefrontSlug}` : '/shop/';
  const tenantQuery = hostname.endsWith('.up.railway.app') && subdomain
    ? `?tenant=${encodeURIComponent(subdomain)}`
    : '';
  const storefrontUrl = `${window.location.protocol}//${storefrontHostname}${window.location.port ? `:${window.location.port}` : ''}${storefrontPath}${tenantQuery}`;

  return (
    <form onSubmit={save} className="max-w-2xl space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Storefront setup</h1>
        <p className="text-sm text-gray-500 mt-1">How your customer storefront looks and whether it accepts orders.</p>
        <a href={storefrontUrl} target="_blank" rel="noreferrer" className="mt-2 inline-flex text-sm font-medium text-indigo-600 hover:text-indigo-700">
          Preview customer storefront
        </a>
        <p className="mt-1 text-xs text-gray-500">The storefront is public on this tenant URL; saving settings publishes changes immediately.</p>
        <p className="mt-1 text-xs text-gray-500">Update product names, prices, availability, and photos in <a className="font-medium text-indigo-600 underline" href="/menu">Menu items</a>.</p>
      </div>

      {form.pageBuilder && (
        <StorefrontPageBuilderEditor
          value={form.pageBuilder}
          onChange={(pageBuilder: StorefrontPageBuilder) => setForm(current => current ? { ...current, pageBuilder } : current)}
        />
      )}

      <section className="space-y-4">
        <div>
          <label className={label}>Storefront slug</label>
          <div className="flex items-center gap-2">
            <span className="shrink-0 text-sm text-gray-500">/shop/</span>
            <input className={input} maxLength={80} pattern="[a-z0-9]+(-[a-z0-9]+)*" title="Use lowercase letters, numbers, and single hyphens." value={form.storefrontSlug ?? ''} onChange={text('storefrontSlug')} placeholder="your-store" />
          </div>
          <p className="mt-1 text-xs text-gray-500">Use lowercase letters, numbers, and single hyphens. Leave blank to keep the existing /shop/ address.</p>
        </div>
        <div><label className={label}>Shop name</label><input className={input} maxLength={120} value={form.shopName ?? ''} onChange={text('shopName')} placeholder="Shown instead of your tenant name" /></div>
        <div><label className={label}>Tagline / motto / slogan</label><input className={input} maxLength={160} value={form.tagline ?? ''} onChange={text('tagline')} /></div>
        <div><label className={label}>Header content</label><textarea className={input} rows={2} maxLength={1000} value={form.headerContent ?? ''} onChange={text('headerContent')} placeholder="A short message shown beneath your shop name" /></div>
        <div><label className={label}>About</label><textarea className={input} rows={3} maxLength={2000} value={form.description ?? ''} onChange={text('description')} /></div>
        <div>
          <label className={label}>Logo image</label>
          <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" className={input} onChange={uploadLogo} disabled={uploadingLogo} />
          {uploadingLogo && <p className="mt-1 text-xs text-gray-500">Uploading logo…</p>}
          {form.logoUrl && <img src={form.logoUrl} alt="Current storefront logo" className="mt-2 h-16 w-16 rounded-lg border object-cover" />}
          <label className={`${label} mt-3`}>Or provide an HTTPS image link or same-site upload path</label>
          <input className={input} maxLength={500} value={form.logoUrl ?? ''} onChange={text('logoUrl')} />
        </div>
        <div>
          <label className={label}>Brand colour</label>
          <div className="flex items-center gap-3">
            <input type="color" value={form.primaryColor ?? '#2563eb'} onChange={text('primaryColor')} className="h-10 w-14 border rounded-sm" />
            <input className={input} placeholder="#2563eb" maxLength={7} value={form.primaryColor ?? ''} onChange={text('primaryColor')} />
          </div>
        </div>
        <div>
          <label className={label}>Banner image</label>
          <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" className={input} onChange={uploadBanner} disabled={uploadingBanner} />
          {uploadingBanner && <p className="mt-1 text-xs text-gray-500">Uploading banner…</p>}
          {form.bannerImageUrl && <img src={form.bannerImageUrl} alt="Current storefront banner" className="mt-2 h-36 w-full rounded-lg border object-cover" />}
          <label className={`${label} mt-3`}>Or provide an HTTPS image link or same-site upload path</label>
          <input type="text" className={input} maxLength={500} value={form.bannerImageUrl ?? ''} onChange={text('bannerImageUrl')} placeholder="https://…" />
        </div>
        <div>
          <label className={label}>Storefront wallpaper</label>
          <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" className={input} onChange={uploadWallpaper} disabled={uploadingWallpaper} />
          {uploadingWallpaper && <p className="mt-1 text-xs text-gray-500">Uploading wallpaper…</p>}
          {form.wallpaperUrl && <img src={form.wallpaperUrl} alt="Current storefront wallpaper" className="mt-2 h-28 w-full rounded-lg border object-cover" />}
          <label className={`${label} mt-3`}>Or provide an HTTPS image link or same-site upload path</label>
          <input type="text" className={input} maxLength={500} value={form.wallpaperUrl ?? ''} onChange={text('wallpaperUrl')} placeholder="https://…" />
        </div>
        <div>
          <label className={label}>Product hover effect</label>
          <select className={input} value={form.productHoverEffect ?? 'lift'} onChange={event => setForm({ ...form, productHoverEffect: event.target.value as Settings['productHoverEffect'] })}>
            <option value="none">No hover effect</option>
            <option value="lift">Lift and highlight</option>
            <option value="reveal">Reveal product description</option>
            <option value="scale">Scale product card</option>
            <option value="glow">Highlight product card</option>
          </select>
        </div>
        <div>
          <label className={label}>Product transition</label>
          <select className={input} value={form.productTransition ?? 'smooth'} onChange={event => setForm({ ...form, productTransition: event.target.value as Settings['productTransition'] })}>
            <option value="none">No transition</option>
            <option value="fast">Fast</option>
            <option value="smooth">Smooth</option>
            <option value="slow">Relaxed</option>
          </select>
        </div>
      </section>

      <section className="space-y-4">
        <h2 className="text-sm font-semibold uppercase tracking-wide text-gray-500">Customer policies</h2>
        <div><label className={label}>Footer content</label><textarea className={input} rows={3} maxLength={4000} value={form.footerContent ?? ''} onChange={text('footerContent')} placeholder="A closing message or additional customer information" /></div>
        <div>
          <label className={label}>Terms and conditions</label>
          <textarea className={input} rows={6} maxLength={12000} value={form.termsAndConditions ?? ''} onChange={text('termsAndConditions')} />
        </div>
        <div>
          <label className={label}>Privacy policy</label>
          <textarea className={input} rows={6} maxLength={12000} value={form.privacyPolicy ?? ''} onChange={text('privacyPolicy')} />
        </div>
        <p className="text-xs text-gray-500">Customers can view these as text pages from the storefront footer.</p>
      </section>

      <section className="space-y-4">
        <h2 className="text-sm font-semibold uppercase tracking-wide text-gray-500">Contact</h2>
        <div className="grid sm:grid-cols-2 gap-4">
          <div><label className={label}>Phone</label><input className={input} maxLength={32} value={form.contactPhone ?? ''} onChange={text('contactPhone')} /></div>
          <div><label className={label}>Email</label><input type="email" className={input} maxLength={254} value={form.contactEmail ?? ''} onChange={text('contactEmail')} /></div>
        </div>
        <div><label className={label}>Address</label><input className={input} maxLength={300} value={form.address ?? ''} onChange={text('address')} /></div>
        <div><label className={label}>Opening hours</label><input className={input} maxLength={500} placeholder="Mon–Fri 8am–9pm, Sat 10am–6pm" value={form.openingHours ?? ''} onChange={text('openingHours')} /></div>
      </section>

      <section className="space-y-4">
        <h2 className="text-sm font-semibold uppercase tracking-wide text-gray-500">Ordering</h2>
        <div><label className={label}>Minimum order amount</label>
          <input type="number" min={0} step="0.01" className={input} value={form.minOrderAmount} onChange={(e) => setForm({ ...form, minOrderAmount: Number(e.target.value) })} /></div>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={form.orderingPaused} onChange={(e) => setForm({ ...form, orderingPaused: e.target.checked })} />
          Pause online ordering (customers can still browse)
        </label>
        {form.orderingPaused && (
          <div><label className={label}>Message shown to customers</label><input className={input} maxLength={300} value={form.pausedMessage ?? ''} onChange={text('pausedMessage')} /></div>
        )}
      </section>

      {msg && <p role={msg.ok ? 'status' : 'alert'} className={`text-sm ${msg.ok ? 'text-green-700' : 'text-red-600'}`}>{msg.text}</p>}
      <button disabled={saving} className="px-5 py-2 rounded-lg bg-brand-600 text-white text-sm font-medium disabled:opacity-50">
        {saving ? 'Saving…' : 'Save settings'}
      </button>
    </form>
  );
}
