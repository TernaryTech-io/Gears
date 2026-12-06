import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// A Record item (Page-Data-Plan step 2.1): a page opened with ?email= loads that customer, found by
// Email; its title reads {{ customer.record.CustomerName }}. A table's own filter follows the record
// (step 2.3). An address without one, or a customer there isn't, loads none and runs the item's Not
// found. A small fake Gears server answers here; the read itself is the server's (PageRecordsServerTests).

const at = '2026-11-20T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const customers: Record<string, string> = { 'alan@example.com': 'Alan Turing', 'grace@example.com': 'Grace Hopper' }
const page = {
  name: 'Customer',
  params: [{ name: 'email', type: 'text' }],
  props: { title: '{{ customer.record.CustomerName ?? \'No customer\' }}' },
  data: [{
    id: 'd-customer', name: 'customer', kind: 'record', source: 'Customer List', model: 'Customer', query: null, recordId: '{{ page.params.email }}', recordField: 'Email',
    events: [{ id: 'h', event: 'notFound', action: 'showNotification', params: { title: 'There\'s no such customer.' } }]
  }, {
    id: 'd-orders', name: 'orders', kind: 'model', source: null, model: 'Order', query: null
  }],
  // The customer's orders, by the table's own filter on the record; none while there's no customer.
  components: [{
    id: 't', type: 'table', name: 'orderTable', layout: { x: 0, y: 0, w: 12, h: 30 },
    props: { data: { item: 'orders', pageSize: 25, filters: [{ field: 'CustomerEmail', operator: 'Equals', expression: '{{ customer.record.Email }}', whenEmpty: 'None' }] } }
  }]
}

type Condition = { kind: string; field?: string; operator?: string; value?: string; children?: Condition[] }
type Read = { item: string; filter?: Condition | null }
/** The email a read filters on: the page works the table's filter (and its expression) out into the read's filter. */
const expressionValue = (read: Read): string | undefined => {
  const find = (c: Condition | null | undefined): string | undefined =>
    c?.kind === 'condition' ? (c.field === 'CustomerEmail' && c.operator === 'Equals' ? c.value : undefined) : c?.children?.map(find).find(Boolean)
  return find(read.filter)
}

test('A page loads the record its address names, and says so when there is none', async ({ page: browser }) => {
  const asked: unknown[] = []
  await browser.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [page], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'shop' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Customer', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const body = request.postDataJSON()
      asked.push(body)
      if (body.item === 'orders') {
        const email = expressionValue(body)
        return json(route, { columns: [{ name: 'Number', type: 'Text' }], rows: email ? [[`${email}-1`]] : [], total: email ? 1 : 0 })
      }
      const name = customers[String(body.values?.$record ?? '')]
      return json(route, { columns: [{ name: 'CustomerName', type: 'Text' }, { name: 'Email', type: 'Text' }], rows: name ? [[name, body.values.$record]] : [], total: name ? 1 : 0 })
    }
    return json(route, [])
  })
  await browser.setViewportSize({ width: 1280, height: 800 })
  browser.setDefaultTimeout(15_000)

  await browser.goto('/projects/p1/app/development/Customer?email=alan@example.com')
  await expect(browser.locator('h2.page-title')).toHaveText('Alan Turing')
  // The page sent its Record id, worked out from the address, as $record, for the item by name.
  expect(asked.find(a => (a as { item: string }).item === 'customer')).toMatchObject({ page: 'Customer', item: 'customer', values: { $record: 'alan@example.com' }, take: 1 })
  // The orders follow the record: the table's filter's expression, worked out where the table is, matches
  // nothing until there's a record (When empty: None), then the customer's email.
  await expect(browser.getByText('alan@example.com-1')).toBeVisible()
  expect(asked.some(a => (a as { item: string }).item === 'orders' && expressionValue(a as Read) === 'alan@example.com')).toBe(true)

  // Another address, another record.
  await browser.goto('/projects/p1/app/development/Customer?email=grace@example.com')
  await expect(browser.locator('h2.page-title')).toHaveText('Grace Hopper')
  await expect(browser.getByText('grace@example.com-1')).toBeVisible()

  // None there: no record, and the item's Not found runs.
  await browser.goto('/projects/p1/app/development/Customer?email=nobody@example.com')
  await expect(browser.locator('h2.page-title')).toHaveText('No customer')
  await expect(browser.getByText('There\'s no such customer.')).toBeVisible()
})
