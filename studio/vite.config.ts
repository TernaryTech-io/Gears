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
        card: {
          slots: {
            root: 'rounded-xl bg-(--gears-card) ring ring-default shadow-xs',
            header: 'px-5 py-4 sm:px-6',
            body: 'p-5 sm:p-6',
            footer: 'px-5 py-4 sm:px-6'
          }
        },
        dashboardPanel: { slots: { body: 'bg-(--gears-page)' } }
      }
    })
  ],
  build: {
    outDir: '../src/Ternary.Gears.Server/wwwroot',
    emptyOutDir: true
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5180'
    }
  }
})
