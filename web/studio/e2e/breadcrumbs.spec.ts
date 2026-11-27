import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// Breadcrumbs (Revisions Review 1): with the Navigation Builder's switch on, the app's page header
// is a trail of the page's place in the menu (a hidden sub-page by where it sits), ending in its
// title, worked out on the page ({{ page.params.id }}), in place of the environment. Off, the
// header is the environment and the title, as before. A small fake Gears server answers here.

const at = '2026-11-20T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const pages = [
  { name: 'Projects', props: { title: 'All projects' }, components: [] },
  { name: 'Project', props: { title: 'Project {{ page.params.id }}' }, params: [{ name: 'id', type: 'text' }], components: [] }
]

async function serve(page: import('@playwright/test').Page, breadcrumbs: boolean) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Tracker', slug: 'tracker', description: null, rootNamespace: 'Tracker', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages, modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'tracker' },
        builder: {
          commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null,
          navigation: { menu: [{ name: 'Projects', children: [{ name: 'Project', children: [] }] }], hidden: ['Project'], access: {}, files: null, ...(breadcrumbs ? { breadcrumbs: true } : {}) }
        }
      })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)
}

test('With breadcrumbs on, the header is the page\'s trail, ending in its title', async ({ page }) => {
  await serve(page, true)
  await page.goto('/projects/p1/app/development/Project?id=7')

  const trail = page.getByRole('navigation', { name: 'Breadcrumbs' })
  // The hidden page, by where it sits in the menu, with its title worked out on the page.
  await expect(trail.getByRole('link', { name: 'All projects' })).toBeVisible()
  await expect(trail.locator('[aria-current="page"]')).toHaveText('Project 7')
  await expect(page.locator('.page-pretitle')).toHaveCount(0)

  // Its steps go where they say.
  await trail.getByRole('link', { name: 'All projects' }).click()
  await expect(page).toHaveURL(/\/app\/development\/Projects$/)
  await expect(trail.locator('[aria-current="page"]')).toHaveText('All projects')
})

test('With breadcrumbs off, the header is the environment and the title', async ({ page }) => {
  await serve(page, false)
  await page.goto('/projects/p1/app/development/Project?id=7')

  await expect(page.locator('.page-pretitle')).toHaveText('Development')
  await expect(page.locator('h2.page-title')).toHaveText('Project 7')
  await expect(page.getByRole('navigation', { name: 'Breadcrumbs' })).toHaveCount(0)
  // The menu doesn't show a title's expression: a title that has one names the page by its name.
  await expect(page.getByRole('link', { name: 'All projects' }).first()).toBeVisible()
})
