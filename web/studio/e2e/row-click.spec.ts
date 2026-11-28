import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// A table's Row click going to the row's page, with the table's selection left off (its default): the
// row clicked is its selectedRow, so {{ ordersTable.selectedRow.Id }} is the row's Id and the page
// opens with ?id=. Before, only a Single selection set it, so the address went without one.

const at = '2026-11-28T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const orders = {
  name: 'Orders',
  data: [{ id: 'd-orders', name: 'orders', source: null, model: 'Order', query: null, filters: [] }],
  components: [{
    id: 't', type: 'table', name: 'ordersTable', layout: { x: 0, y: 0, w: 12, h: 30 }, props: { data: { item: 'orders', pageSize: 25 } },
    events: [{ id: 'h', event: 'rowClick', action: 'goTo', params: { page: 'Order', values: { id: '{{ ordersTable.selectedRow.Id }}' } } }]
  }]
}
const order = { name: 'Order', params: [{ name: 'id', type: 'text' }], props: { title: 'Order {{ page.params.id }}' }, data: [], components: [] }

test('A row click goes to the row\'s page with its id, the table selecting nothing', async ({ page }) => {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [orders, order], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'shop' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Orders', children: [] }], hidden: ['Order'], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data')
      return json(route, { columns: [{ name: 'Id', type: 'Text' }, { name: 'Number', type: 'Text' }], rows: [['o1', 'A-100'], ['o2', 'A-101']], total: 2 })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)

  await page.goto('/projects/p1/app/development/Orders')
  await page.getByRole('cell', { name: 'A-101' }).click()
  await expect(page).toHaveURL(/\/Order\?id=o2$/)
  await expect(page.locator('h2.page-title')).toHaveText('Order o2')
})
