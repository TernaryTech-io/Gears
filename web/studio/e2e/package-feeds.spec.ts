import { expect, test, type Route } from '@playwright/test'

// Administration › Package feeds (Project-Export-Plan step 6): nuget.org until others are set;
// a private feed's password goes once and never comes back (empty keeps it). A small fake Gears
// server answers here; the feeds themselves are the server's (PackageFeedsTests).

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('Feeds are kept in order, a private one with a password that never comes back', async ({ page }) => {
  let saved: { feeds: { name: string; source: string; userName: string | null; password: string | null; clearPassword: boolean }[] } | null = null
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Admin', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/package-feeds' && request.method() === 'PUT') {
      saved = request.postDataJSON()
      return json(route, saved!.feeds.map(f => ({ name: f.name, source: f.source, userName: f.userName, hasPassword: !!f.password })))
    }
    if (path === '/api/package-feeds') return json(route, [{ name: 'nuget.org', source: 'https://api.nuget.org/v3/index.json', userName: null, hasPassword: false }])
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1280, height: 900 })
  page.setDefaultTimeout(15_000)
  await page.goto('/package-feeds')

  await expect(page.getByLabel('Name of feed 1')).toHaveValue('nuget.org')
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled()
  await page.getByRole('button', { name: 'Add a feed' }).click()
  await page.getByLabel('Name of feed 2').fill('Ours')
  await page.getByLabel('Source of feed 2').fill('https://feed.example/v3/index.json')
  await page.getByLabel('User name for feed 2').fill('ci')
  await page.getByLabel('Password for feed 2').fill('token-1')
  // Ours first: the first feed that has a package gives it.
  await page.getByRole('button', { name: 'Move feed 2 up' }).click()
  await page.getByRole('button', { name: 'Save' }).click()

  expect(saved).toEqual({ feeds: [
    { name: 'Ours', source: 'https://feed.example/v3/index.json', userName: 'ci', password: 'token-1', clearPassword: false },
    { name: 'nuget.org', source: 'https://api.nuget.org/v3/index.json', userName: null, password: null, clearPassword: false }
  ] })
  // The password is saved, not shown: empty keeps it.
  await expect(page.getByLabel('Password for feed 1')).toHaveValue('')
  await expect(page.getByText('Saved: empty keeps it.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled()
})
