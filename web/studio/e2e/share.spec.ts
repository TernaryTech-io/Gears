import { expect, test, type Page, type Route } from '@playwright/test'

// A share link's page (File-Viewer-Plan step 5): /share/{token}, outside the Studio's frame. A
// small fake Gears server answers here; which links open, for whom, is the server's
// (FileShareServerTests).

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const problem = (route: Route, status: number, error: string, detail: string) => json(route, { title: detail, detail, error, status }, status)
const pat = { id: 'u1', email: 'pat@example.com', name: 'Pat', isAdmin: false, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] }

/** Serves the links: t-public (anyone), t-signed (signed in), t-other (someone without access), anything else gone. */
async function serve(page: Page) {
  let signedIn = false
  const asked: string[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const url = new URL(request.url())
    const path = url.pathname
    asked.push(`${request.method()} ${path}${url.search}`)
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return signedIn ? json(route, pat) : problem(route, 401, 'unauthorized', 'Sign in first.')
    if (path === '/api/auth/login') { signedIn = true; return json(route, pat) }
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 0, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    const link = /^\/api\/shares\/([^/]+)(\/content)?$/.exec(path)
    if (link) {
      const [, token, content] = link
      if (token === 't-signed' && !signedIn) return problem(route, 401, 'unauthorized', 'Sign in to open this file.')
      if (token === 't-other') return problem(route, 403, 'forbidden', 'You don\'t have access to this file.')
      if (token !== 't-public' && token !== 't-signed') return problem(route, 404, 'not_found', 'This link no longer works.')
      if (content) return route.fulfill({ status: 200, contentType: 'text/plain', body: 'Remember the milk.' })
      return json(route, { name: 'notes.txt', size: 18, type: 'text/plain', public: token === 't-public', expires: token === 't-public' ? '2026-12-05T10:00:00Z' : null })
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1280, height: 860 })
  page.setDefaultTimeout(15_000)
  return asked
}

test('A public link shows its file to anyone, with its download', async ({ page }) => {
  const asked = await serve(page)
  await page.goto('/share/t-public')
  await expect(page.getByText('Anyone with this link can open it')).toBeVisible()
  const viewer = page.getByRole('region', { name: 'notes.txt' })
  await expect(viewer.getByText('Remember the milk.')).toBeVisible()
  await expect(viewer.getByRole('link', { name: 'Download' })).toHaveAttribute('href', '/api/shares/t-public/content?download=true')
  // Its own page: no close, no Studio around it, and no sign-in asked for.
  await expect(viewer.getByRole('button', { name: 'Close' })).toHaveCount(0)
  await expect(page.locator('.navbar-vertical')).toHaveCount(0)
  expect(page.url()).toContain('/share/t-public')
  // It fills the page.
  expect((await viewer.boundingBox())!.width).toBeGreaterThan(1200)
  expect(asked.filter(a => a.includes('/api/projects'))).toEqual([])
})

test('A signed-in link asks to sign in, then shows the file', async ({ page }) => {
  await serve(page)
  await page.goto('/share/t-signed')
  await expect(page.getByText('Sign in to open this file.')).toBeVisible()
  await page.getByRole('link', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/login\?next=(%2F|\/)share(%2F|\/)t-signed/)
  await page.getByLabel('Email').fill('pat@example.com')
  await page.getByLabel('Password').fill('a passphrase')
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page).toHaveURL(/\/share\/t-signed$/)
  await expect(page.getByText('Shared with people signed in')).toBeVisible()
  await expect(page.getByRole('region', { name: 'notes.txt' }).getByText('Remember the milk.')).toBeVisible()
})

test('A link someone can\'t open says why, and a dead one says only that', async ({ page }) => {
  await serve(page)
  await page.goto('/share/t-other')
  await expect(page.getByText('You don\'t have access to this file.')).toBeVisible()
  await page.goto('/share/t-revoked')
  await expect(page.getByText('This link no longer works.')).toBeVisible()
  await expect(page.getByText('notes.txt')).toHaveCount(0)
})
