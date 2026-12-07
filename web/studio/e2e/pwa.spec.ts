import { expect, test, type Page, type Route } from '@playwright/test'

// The Studio as an installable app: its manifest and icons, its service worker showing the offline
// page when a page is opened without a connection, and the notice while one is open.
test.use({ serviceWorkers: 'allow' })

const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
async function serve(page: Page) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 0, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    return json(route, route.request().method() === 'GET' ? [] : {})
  })
  page.setDefaultTimeout(15_000)
}

test('The Studio has a manifest with its icons, for installing it', async ({ page }) => {
  await serve(page)
  await page.goto('/projects')
  const href = await page.locator('link[rel="manifest"]').getAttribute('href')
  const manifest = await (await page.request.get(href!)).json()
  expect(manifest).toMatchObject({ name: 'Gears Studio', display: 'standalone', start_url: '/projects', scope: '/' })
  const sizes = manifest.icons.map((i: { sizes: string }) => i.sizes)
  expect(sizes).toEqual(expect.arrayContaining(['192x192', '512x512']))
  expect(manifest.icons.some((i: { purpose: string }) => i.purpose === 'maskable')).toBe(true)
  for (const icon of manifest.icons) {
    const response = await page.request.get(icon.src)
    expect(response.ok(), icon.src).toBe(true)
    expect(response.headers()['content-type']).toContain('image/png')
  }
  expect((await page.request.get((await page.locator('link[rel="apple-touch-icon"]').getAttribute('href'))!)).ok()).toBe(true)
})

test('Without a connection, an open Studio says so until it\'s back, and a page opened shows the offline page', async ({ page, context }) => {
  await serve(page)
  await page.goto('/projects')
  // The service worker is in charge once it's active.
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => undefined))
  await page.reload()
  await expect.poll(() => page.evaluate(() => !!navigator.serviceWorker.controller)).toBe(true)

  await context.setOffline(true)
  await expect(page.getByText('You\'re offline.')).toBeVisible()
  await context.setOffline(false)
  await expect(page.getByText('Back online.')).toBeVisible()
  await expect(page.getByText('You\'re offline.')).toHaveCount(0)

  await context.setOffline(true)
  await page.goto('/projects/p1').catch(() => { /* Chromium may report the navigation offline; the page is what matters. */ })
  await expect(page.getByRole('heading', { name: 'You\'re offline' })).toBeVisible()
  await context.setOffline(false)
})
