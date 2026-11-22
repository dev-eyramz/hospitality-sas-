/**
 * Per-tenant brand colour. A tenant picks ONE hex colour (validated
 * server-side as #rrggbb); the rest of the palette is derived here by
 * mixing it with white (lighter shades) or black (darker shades), and set
 * as the CSS variables Tailwind's `brand-*` colours read.
 */
const MIX: Record<number, [target: 'white' | 'black', amount: number]> = {
  50: ['white', 0.92], 100: ['white', 0.84], 200: ['white', 0.68], 300: ['white', 0.5], 400: ['white', 0.25],
  500: ['white', 0.1], 600: ['white', 0], 700: ['black', 0.18], 800: ['black', 0.34], 900: ['black', 0.5], 950: ['black', 0.68],
};

function parse(hex: string): [number, number, number] {
  return [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16)) as [number, number, number];
}

export function applyBrandColor(hex: string | null | undefined) {
  if (!hex || !/^#[0-9a-fA-F]{6}$/.test(hex)) return;
  const base = parse(hex);
  const root = document.documentElement;
  for (const [shade, [target, amount]] of Object.entries(MIX)) {
    const t = target === 'white' ? 255 : 0;
    const mixed = base.map((c) => Math.round(c + (t - c) * amount));
    root.style.setProperty(`--brand-${shade}`, mixed.join(' '));
  }
}
