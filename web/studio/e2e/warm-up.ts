import { chromium, type FullConfig } from '@playwright/test'

// Before the tests: the kitchen sink opened once in the app and on the canvas (and the API
// documentation page), so the dev server
// has compiled everything and optimized its dependencies (which reloads the page) before the tests
// open it eight at a time.
export default async function warmUp(config: FullConfig) {
  const base = config.projects[0]!.use.baseURL!
  const browser = await chromium.launch()
  const page = await browser.newPage()
  // The documentation page too; its document isn't asked of a Gears server.
  await page.route('**/docs/*/*/openapi.json', route => route.fulfill({ status: 404, body: '' }))
  for (const path of ['/kitchen-sink', '/kitchen-sink?builder=1', '/docs/development/online-shop']) {
    await page.goto(base + path)
    await page.waitForLoadState('networkidle')
    await page.waitForTimeout(3000)
    await page.waitForLoadState('networkidle')
  }
  await browser.close()
}
