import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// The Navigation Builder's Breadcrumbs switch: it shows what's saved, and stays as saved. Before, the
// menu it loaded left breadcrumbs out, so the switch showed off (and the next save turned them off).

const at = '2026-11-28T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('Breadcrumbs show as saved, and stay on once switched on and saved', async ({ page }) => {
  let navigation: Record<string, unknown> = { menu: [{ name: 'Reports', children: [] }], hidden: [], access: {}, files: null, breadcrumbs: true }
  const saves: Record<string, unknown>[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Expense Desk', slug: 'expense-desk', description: null, rootNamespace: 'ExpenseDesk', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/pages') return json(route, { commit: 'abc', pages: [{ name: 'Reports', data: [], components: [], props: { title: 'Reports' } }], issues: [] })
    if (path === '/api/projects/p1/app-builder/navigation' && request.method() === 'PUT') {
      navigation = request.postDataJSON()
      saves.push(navigation)
      return json(route, { commit: 'def', hasApplication: true, theme: {}, navigation, logo: false, frameDomains: null })
    }
    if (path === '/api/projects/p1/app-builder') return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation, logo: false, frameDomains: null })
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/navigation')

  const crumbs = page.getByRole('switch', { name: 'Breadcrumbs' })
  await expect(crumbs).toBeChecked()
  // Off, saved: off. On again, saved: still on.
  await crumbs.click()
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saves.length).toBe(1)
  expect(saves[0]).toMatchObject({ breadcrumbs: false })
  await expect(crumbs).not.toBeChecked()
  await crumbs.click()
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saves.length).toBe(2)
  expect(saves[1]).toMatchObject({ breadcrumbs: true })
  await expect(crumbs).toBeChecked()
  // Read again, it's still on.
  await page.reload()
  await expect(page.getByRole('switch', { name: 'Breadcrumbs' })).toBeChecked()
})
