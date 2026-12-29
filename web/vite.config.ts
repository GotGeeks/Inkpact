import tailwindcss from '@tailwindcss/vite'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vitest/config'
import { offlineShell } from './pwa/build'
import { compressAssets } from './pwa/compressAssets'

export default defineConfig({
  plugins: [vue(), tailwindcss(), offlineShell(), compressAssets()],
  define: {
    // Keep the build free of code paths the app does not use, and of devtools hooks.
    __VUE_I18N_LEGACY_API__: false,
    __VUE_I18N_FULL_INSTALL__: false,
    __INTLIFY_PROD_DEVTOOLS__: false,
    __VUE_PROD_DEVTOOLS__: false,
  },
  server: {
    // `pnpm dev` talks to `dotnet run --project server/src/Inkpact.Api`. The dev server has no CSP
    // (Vite injects styles for hot reload), so the Playwright suite tests the built bundle instead.
    // `ws`: the sync socket is `/api/sync`, and the short form does not pass WebSocket upgrades on. The Host header
    // is passed on unchanged (no `changeOrigin`), as Traefik does: the server refuses a socket whose Origin is not its Host.
    proxy: { '/api': { target: 'http://localhost:5036', ws: true } },
  },
  test: {
    environment: 'jsdom',
    // Each spec file still gets its own context, but shares the worker's jsdom setup instead of building one per file:
    // building them was 56% of the run. A spec never replaces `window` or `location`, which a vm context refuses; code
    // that navigates the whole page takes the navigation as a parameter (openLinkIn) so a test can pass its own.
    pool: 'vmThreads',
    // The first test to import a page pays for transforming it, and several files do that at once.
    testTimeout: 20_000,
    exclude: ['e2e/**', 'node_modules/**'],
    // The page view opens the sync socket; jsdom's real one would try to connect.
    setupFiles: ['./src/testing/setup.ts'],
  },
})
