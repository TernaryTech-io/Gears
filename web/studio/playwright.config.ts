import { defineConfig, devices } from '@playwright/test'

// The density tests: the kitchen sink (/kitchen-sink, every component with fixed data) at each
// density, width and light or dark mode. `npm run test:density` runs them against a dev server of
// its own on port 5174 (not 5173, which may be yours); `-- --update-snapshots` takes the pictures
// again after an intended change.
export default defineConfig({
  testDir: 'e2e',
  outputDir: 'e2e/.results',
  // Fonts draw differently on each OS, so each keeps its own pictures (these are Windows').
  snapshotPathTemplate: '{testDir}/__screenshots__/{arg}-{platform}{ext}',
  fullyParallel: true,
  reporter: [['list'], ['html', { outputFolder: 'e2e/.report', open: 'never' }]],
  timeout: 60_000,
  expect: { toHaveScreenshot: { maxDiffPixels: 50, animations: 'disabled', caret: 'hide' } },
  use: { baseURL: 'http://localhost:5174', ...devices['Desktop Chrome'], deviceScaleFactor: 1 },
  webServer: {
    command: 'npx vite --port 5174 --strictPort',
    url: 'http://localhost:5174/kitchen-sink',
    reuseExistingServer: false,
    timeout: 120_000
  }
})
