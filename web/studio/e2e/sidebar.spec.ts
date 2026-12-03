import { expect, test, type Page, type Route } from '@playwright/test'

// The sidebar's two containers (Project-Dashboard-Plan step 1): without a project, Gears' own
// (Administration) is at the top; with one, the project's entry and its menu groups are at the top
// and Administration moves down to the footer, above Account. A small fake Gears server answers here.

const at = '2026-11-29T10:00:00Z'
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const project = { id: 'p1', name: 'Project Tracker', slug: 'project-tracker', description: null, rootNamespace: 'ProjectTracker', provider: 'SqlLite', role: 'Owner', created: at }

async function serve(page: Page) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects') return json(route, [project])
    if (path === '/api/projects/p1') return json(route, project)
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/app-builder') return json(route, { hasApplication: true })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)
}

// The sidebar's top-level entries, in order, with which container each is in.
async function entries(page: Page) {
  const sidebar = page.locator('aside.navbar-vertical')
  const top = await sidebar.locator('.navbar-collapse > .navbar-nav > .nav-item > .nav-link .nav-link-title').allInnerTexts()
  const footer = await sidebar.locator('.navbar-footer .navbar-nav > .nav-item > .nav-link .nav-link-title').allInnerTexts()
  return { top: top.map(t => t.trim()), footer: footer.map(t => t.trim()) }
}

test('Without a project, Administration is at the top of the sidebar', async ({ page }) => {
  await serve(page)
  await page.goto('/projects')
  await expect(page.locator('aside').getByText('Administration')).toBeVisible()
  expect(await entries(page)).toEqual({ top: ['Administration'], footer: ['Account'] })
  await page.locator('aside.navbar-vertical').screenshot({ path: test.info().outputPath('sidebar.png') })
})

test('With a project, its entry and menus are at the top and Administration moves to the bottom', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/settings')
  const sidebar = page.locator('aside.navbar-vertical')
  await expect(sidebar.getByRole('link', { name: 'Project Tracker' })).toHaveAttribute('href', '/projects/p1')
  // Set apart from the menu groups below it.
  await expect(sidebar.getByRole('link', { name: 'Project Tracker' }).locator('.nav-link-title')).toHaveCSS('font-weight', '600')
  const { top, footer } = await entries(page)
  expect(top.slice(0, 3)).toEqual(['Project Tracker', 'Schema Builder', 'File Storage'])
  expect(top).not.toContain('Administration')
  expect(footer).toEqual(['Administration', 'Account'])

  // The Gears container sits at the bottom of the sidebar, apart from the project's; Administration still opens there.
  await sidebar.getByRole('button', { name: 'Administration' }).click()
  await expect(sidebar.getByRole('link', { name: 'Users' })).toBeVisible()
  await expect(sidebar.getByRole('link', { name: 'License' })).toBeInViewport()
  await sidebar.screenshot({ path: test.info().outputPath('sidebar.png') })
})

test('On a short screen, the project\'s menus scroll on their own and the footer keeps its place', async ({ page }) => {
  await serve(page)
  await page.setViewportSize({ width: 1280, height: 560 })
  await page.goto('/projects/p1/settings')
  const sidebar = page.locator('aside.navbar-vertical')
  for (const group of ['Schema Builder', 'File Storage', 'Api Builder'])
    await sidebar.getByRole('button', { name: group }).click()

  const menus = sidebar.locator('.navbar-collapse > .navbar-nav')
  const scroll = () => menus.evaluate(e => ({ top: e.scrollTop, overflows: e.scrollHeight > e.clientHeight }))
  expect((await scroll()).overflows).toBe(true)
  await menus.hover()
  await page.mouse.wheel(0, 400)
  await expect.poll(async () => (await scroll()).top).toBeGreaterThan(0)
  // The whole menu area doesn't scroll, so Administration and Account stay where they are.
  expect(await sidebar.locator('.navbar-collapse').evaluate(e => e.scrollTop)).toBe(0)
  await expect(sidebar.getByRole('link', { name: 'Account' })).toBeInViewport()
  await expect(sidebar.getByRole('button', { name: 'Administration' })).toBeInViewport()
  await sidebar.screenshot({ path: test.info().outputPath('sidebar.png') })
})

test('Schema Builder has no Event Triggers: old links open Workflows, whose Record changed trigger covers it', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/settings')
  const sidebar = page.locator('aside.navbar-vertical')
  await sidebar.getByRole('button', { name: 'Schema Builder' }).click()
  await expect(sidebar.getByRole('link', { name: 'Models' })).toBeVisible()
  await expect(sidebar.getByRole('link', { name: 'Event Triggers' })).toHaveCount(0)

  await page.goto('/projects/p1/triggers')
  await expect(page).toHaveURL(/\/projects\/p1\/workflows$/)
})
