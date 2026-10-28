import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// Builds into the server's wwwroot, so one deployable serves the API and the Studio.
// `npm run dev` proxies /api to the server started with `dotnet run` (launchSettings: port 5180).
export default defineConfig({
  plugins: [vue()],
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
