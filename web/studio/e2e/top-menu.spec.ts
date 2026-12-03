import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The app's menu across the top: the pages that fit in the bar's line show, and the rest are
// under More at its end (a group's pages there under its name), worked out again as the window's
// width changes. A small fake Gears server answers here.

const at = '2026-11-20T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const names = ['Overview', 'Parked sales', 'Drawer', 'Returns', 'Products', 'Receive inventory', 'Purchase orders', 'Inventory',
  'Stock counts', 'Customers', 'Gift cards', 'Sales history', 'Employees and roles', 'Settings', 'Sales analytics']
const pages = [...names, 'Tax rates'].map(name => ({ name: name.replace(/ /g, ''), props: { title: name }, components: [] }))
const menu = [...names.map(n => ({ name: n.replace(/ /g, ''), children: [] as { name: string; children: [] }[] }))]
// The last one is a group: under More, its pages are under its name.
menu[menu.length - 1]!.children.push({ name: 'Taxrates', children: [] })
pages[pages.length - 1]!.name = 'Taxrates'

async function serve(page: Page) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop POS', slug: 'shop-pos', description: null, rootNamespace: 'ShopPOS', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages, modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'shop-pos' },
        builder: { commit: 'abc', hasApplication: true, theme: { nav: 'top', container: 'fluid' }, logo: false, frameDomains: null, navigation: { menu, hidden: [], access: {}, files: null } }
      })
    return json(route, [])
  })
  page.setDefaultTimeout(15_000)
}

test('Across the top, the pages that don\'t fit are under More', async ({ page }) => {
  await serve(page)
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/projects/p1/app/development/Overview')
  const bar = page.locator('header.t-app-topbar')
  const more = bar.getByRole('button', { name: 'More' })
  await expect(more).toBeVisible()

  // One line: no link wraps or runs past the bar.
  const links = bar.locator('.navbar-collapse > .navbar-nav > .nav-item:visible')
  const box = (await bar.locator('.navbar-collapse').boundingBox())!
  for (const link of await links.all()) {
    const b = (await link.boundingBox())!
    expect(b.x + b.width).toBeLessThanOrEqual(box.x + box.width + 1)
    expect(b.height).toBeLessThan(60)
  }
  await expect(bar.getByRole('link', { name: 'Overview' })).toBeVisible()
  await bar.screenshot({ path: test.info().outputPath('top-menu.png') })

  // The rest, a group's pages under its name; choosing one goes there, and More shows it's there.
  await more.click()
  const menuItems = bar.locator('.t-nav-more-menu')
  await expect(menuItems.getByRole('link', { name: 'Settings' })).toBeVisible()
  await expect(menuItems.locator('.dropdown-header')).toHaveText('Sales analytics')
  await expect(menuItems.getByRole('link', { name: 'Tax rates' })).toBeVisible()
  await page.screenshot({ path: test.info().outputPath('top-menu-more.png'), clip: { x: 0, y: 0, width: 1280, height: 600 } })
  await menuItems.getByRole('link', { name: 'Settings' }).click()
  await expect(page).toHaveURL(/\/app\/development\/Settings$/)
  await expect(menuItems).toBeHidden()
  await expect(bar.locator('.t-nav-more')).toHaveClass(/active/)
  // A click outside closes it.
  await more.click()
  await expect(menuItems).toBeVisible()
  await page.locator('.page-body').click({ position: { x: 5, y: 5 } })
  await expect(menuItems).toBeHidden()

  // Wider (a fluid page, so the bar is the window's width), more fit; wide enough, there's no More.
  const before = await links.count()
  await page.setViewportSize({ width: 3000, height: 800 })
  await expect(more).toHaveCount(0)
  expect(await links.count()).toBeGreaterThan(before - 1)
  await expect(bar.getByRole('link', { name: 'Settings' })).toBeVisible()

  // Below the bar's breakpoint, the menu button's list has every page.
  await page.setViewportSize({ width: 600, height: 800 })
  await bar.getByRole('button', { name: 'Menu' }).click()
  await expect(bar.getByRole('link', { name: 'Employees and roles' })).toBeVisible()
  await expect(more).toHaveCount(0)
})
