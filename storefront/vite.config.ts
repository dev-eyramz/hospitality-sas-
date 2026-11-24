import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Dev-only note: a real tenant is resolved in production by the
// Host header's subdomain (mama-cordelia.hospitality-sas.com), which
// TenantResolutionMiddleware reads server-side. Locally there's no
// subdomain, so src/lib/tenant.ts falls back to a VITE_DEV_SUBDOMAIN
// env var / ?tenant= query param and the dev proxy forwards it as a
// header the API's local dev config can special-case. See
// PHASE3_STOREFRONT_NOTES.md.
export default defineConfig({
  base: '/shop/',
  plugins: [react()],
  server: {
    port: 5174,
    proxy: {
      '/api': {
        target: 'http://localhost:5001',
        changeOrigin: false,
      },
    },
  },
})
