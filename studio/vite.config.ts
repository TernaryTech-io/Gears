import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import ui from '@nuxt/ui/vite'

// Builds into the server's wwwroot, so one deployable serves the API and the Studio.
// `npm run dev` proxies /api to the server started with `dotnet run` (launchSettings: port 5180).
export default defineConfig({
  plugins: [
    vue(),
    ui({
      // Icons are bundled from @iconify-json/lucide: a self-hosted server may have no internet.
      icon: { clientBundle: { scan: true } },
      ui: {
        // `brand` and `ink` are defined in src/assets/main.css: primary #3673d1, darkest black #1c1d1d.
        colors: { primary: 'brand', neutral: 'ink' },
        // Cards sit on the page in their own color (see --gears-card); the model designer's
        // panels use the same look.
        card: {
          slots: {
            root: 'rounded-xl shadow-xs',
            header: 'px-5 py-4 sm:px-6',
            body: 'p-5 sm:p-6',
            footer: 'px-5 py-4 sm:px-6'
          },
          variants: {
            variant: {
              outline: { root: 'bg-(--gears-card) ring ring-default divide-y divide-default' }
            }
          }
        },
        dashboardPanel: { slots: { body: 'bg-(--gears-page)' } }
      }
    })
  ],
  // Gears UI ships its sources (.vue and .ts); Vite compiles them with the app instead of
  // pre-bundling them.
  optimizeDeps: { exclude: ['@ternarytech-io/gears-ui'] },
  build: {
    outDir: '../src/Ternary.Gears.Server/wwwroot',
    emptyOutDir: true,
    // Monaco is one ~4 MB chunk, loaded only when a code editor is first shown.
    chunkSizeWarningLimit: 4500
  },
  server: {
    port: 5173,
    // The Gears server answers both: its API, and the environments' apps it forwards to.
    proxy: {
      '/api': 'http://localhost:5180',
      '/apps': 'http://localhost:5180'
    }
  }
})
