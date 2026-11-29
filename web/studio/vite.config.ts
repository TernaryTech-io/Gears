import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { readFileSync } from 'node:fs'

// The Gears UI version the Studio is built with, for the project dashboard's Versions card.
const gearsUi = JSON.parse(readFileSync(new URL('./node_modules/@ternarytech-io/gears-ui/package.json', import.meta.url), 'utf8')).version as string

// Builds into the server's wwwroot, so one deployable serves the API and the Studio.
// `npm run dev` proxies /api to the server started with `dotnet run` (launchSettings: port 5180).
export default defineConfig({
  plugins: [
    vue()
  ],
  define: { __GEARS_UI_VERSION__: JSON.stringify(gearsUi) },
  // Gears UI ships its sources (.vue and .ts); Vite compiles them with the app instead of
  // pre-bundling them.
  optimizeDeps: { exclude: ['@ternarytech-io/gears-ui'] },
  build: {
    outDir: '../../src/Ternary.Gears.Server/wwwroot',
    emptyOutDir: true,
    // Monaco is one ~4 MB chunk, loaded only when a code editor is first shown.
    chunkSizeWarningLimit: 4500
  },
  server: {
    port: 5173,
    // The Gears server answers both: its API, and the environments' apps it forwards to.
    proxy: {
      '/api': 'http://localhost:5180',
      '/apps': 'http://localhost:5180',
      // An environment's API for Api Keys: /{environment}/api/{interface}/{model}.
      '^/[a-z][a-z0-9-]*/api/': 'http://localhost:5180',
      // Published API documentation's downloads; the page itself, /docs/{environment}/{stub}, is the Studio's.
      '^/docs/[^/]+/[^/]+/openapi\\.(json|yaml)$': 'http://localhost:5180'
    }
  }
})
