import { defineConfig, devices } from '@playwright/test'

// The density tests: the kitchen sink (/kitchen-sink, every component with fixed data) at each
// density, width and light or dark mode. `npm run test:density` runs them against a dev server of
// its own on port 5174 (not 5173, which may be yours); `-- --update-snapshots` takes the pictures
// again after an intended change. The same run has the API documentation page (docs.spec.ts),
// the File Explorer (explorer.spec.ts) and Start from a template (templates.spec.ts), each over a
// fake server of its own.
export default defineConfig({
  testDir: 'e2e',
  globalSetup: './e2e/warm-up.ts',
  outputDir: 'e2e/.results',
  // Fonts draw differently on each OS, so each keeps its own pictures (these are Windows').
  snapshotPathTemplate: '{testDir}/__screenshots__/{arg}-{platform}{ext}',
  fullyParallel: true,
  // Four at a time: one dev server drawing eight kitchen sinks at once is slow enough for charts to be caught mid-draw.
  workers: 4,
  reporter: [['list'], ['html', { outputFolder: 'e2e/.report', open: 'never' }]],
  timeout: 120_000,
  expect: { timeout: 15_000, toHaveScreenshot: { maxDiffPixels: 50, animations: 'disabled', caret: 'hide' } },
  // Service workers are off but in the spec for them (pwa.spec.ts): page.route doesn't see what one fetches.
  use: { baseURL: 'http://localhost:5174', ...devices['Desktop Chrome'], deviceScaleFactor: 1, serviceWorkers: 'block' },
  webServer: {
    command: 'npx vite --port 5174 --strictPort',
    url: 'http://localhost:5174/kitchen-sink',
    reuseExistingServer: false,
    timeout: 120_000
  }
})
