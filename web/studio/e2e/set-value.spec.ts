import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// Set value on a select by an option's name (AI-Build-Quality-Plan step 1's lookup, for handlers): a
// status select keyed by records (k1, k2), set to "approved" by a button, chooses Approved's key; a
// value that's an option's own stays. A form's relation field works the same, its choices read first.

const at = '2026-11-28T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const review = {
  name: 'Review',
  data: [],
  components: [
    { id: 's', type: 'select', name: 'statusSelect', layout: { x: 0, y: 0, w: 6, h: 9 },
      props: { label: 'Status', options: [{ value: 'k1', label: 'Pending' }, { value: 'k2', label: 'Approved' }] } },
    { id: 'b', type: 'button', name: 'approveButton', layout: { x: 0, y: 9, w: 3, h: 5 }, props: { label: 'Approve' },
      events: [{ id: 'h', event: 'click', action: 'controlComponent', target: 'statusSelect', method: 'setValue', params: { value: 'approved' } }] },
    { id: 'k', type: 'button', name: 'keyButton', layout: { x: 3, y: 9, w: 3, h: 5 }, props: { label: 'Pending by key' },
      events: [{ id: 'h2', event: 'click', action: 'controlComponent', target: 'statusSelect', method: 'setValue', params: { value: 'k1' } }] },
    { id: 't', type: 'text', name: 'chosen', layout: { x: 0, y: 14, w: 12, h: 5 }, props: { value: 'Chosen: {{ statusSelect.value }}' } }
  ]
}

test('Set value names a select\'s option by its label, and it chooses the option\'s key', async ({ page }) => {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Expenses', slug: 'expenses', description: null, rootNamespace: 'Expenses', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [review], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'expenses' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Review', children: [] }], hidden: [], access: {}, files: null } }
      })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/app/development/Review')

  await page.getByRole('button', { name: 'Approve' }).click()
  await expect(page.getByText('Chosen: k2')).toBeVisible()
  await page.getByRole('button', { name: 'Pending by key' }).click()
  await expect(page.getByText('Chosen: k1')).toBeVisible()
})
