import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// Builds into the server's wwwroot, so one deployable serves the API and the Studio.
// `npm run dev` proxies /api to the server started with `dotnet run` (launchSettings: port 5180).
export default defineConfig({
  plugins: [
    vue()
  ],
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
      '/apps': 'http://localhost:5180'
    }
  }
})
