import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// Included relations (Related-Records-Plan step 3): a page's record includes its client (a has-one)
// and its tasks (a has-many), so its title reads {{ page.record.Client.Name }} and counts the tasks;
// a table reading the projects doesn't show the included columns unless they're chosen; and a page
// action passes the whole record, client and tasks too, to a workflow. A small fake Gears server
// answers here; the reads themselves are the server's (PageDataTests, IncludeManyTests).

const at = '2026-12-01T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const page = {
  name: 'Project',
  params: [{ name: 'id', type: 'text' }],
  props: { title: '{{ page.record.Title }} for {{ page.record.Client.Name }}: {{ count(page.record.Tasks) }} tasks{{ page.record.TasksMore ? \' and more\' : \'\' }}' },
  data: [{
    id: 'd-project', name: 'project', source: null, model: 'Project', query: null, one: true, recordId: '{{ page.params.id }}', pageRecord: true,
    filters: [], include: ['Client', 'Tasks']
  }, {
    id: 'd-projects', name: 'projects', source: null, model: 'Project', query: null, filters: [], include: ['Client']
  }],
  components: [
    { id: 't', type: 'table', name: 'projectTable', layout: { x: 0, y: 0, w: 12, h: 30 }, props: { data: { item: 'projects', pageSize: 25 } } },
    {
      id: 'b', type: 'button', name: 'notify', layout: { x: 0, y: 30, w: 3, h: 5 }, props: { label: 'Notify the client' },
      events: [{ id: 'h', event: 'click', action: 'runAutomation', params: { kind: 'workflow', name: 'Notify client', rows: '{{ page.record }}' } }]
    }
  ]
}
const client = { Id: 'c1', Name: 'Acme Ltd', Email: 'hello@acme.test' }
const project = (id: string, title: string) => [id, title, 'c1']
const included = (many: boolean) => ({
  Client: { key: 'ClientId', many: false, values: { c1: client } },
  ...(many ? { Tasks: { key: 'Id', many: true, values: { p1: { records: [{ Id: 't1', Summary: 'Launch' }, { Id: 't2', Summary: 'Land' }], more: true } } } } : {})
})

test('Rows carry the records their item includes, and a page action passes them on', async ({ page: browser }) => {
  const ran: unknown[] = []
  await browser.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Agency', slug: 'agency', description: null, rootNamespace: 'Agency', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [page], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Project', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const body = request.postDataJSON()
      const columns = [{ name: 'Id', type: 'Key' }, { name: 'Title', type: 'Text' }, { name: 'ClientId', type: 'Key' }]
      if (body.item === 'project')
        return json(route, body.values?.$record === 'p1' ? { columns, rows: [project('p1', 'Apollo')], total: 1, included: included(true) } : { columns, rows: [], total: 0 })
      return json(route, { columns, rows: [project('p1', 'Apollo'), project('p2', 'Gemini')], total: 2, included: included(false) })
    }
    if (path === '/api/projects/p1/environments/development/page-actions/run') {
      ran.push(request.postDataJSON())
      return json(route, { kind: 'workflow', runId: 'r1', status: 'Completed', result: null, error: null, items: 1 })
    }
    return json(route, [])
  })
  await browser.setViewportSize({ width: 1280, height: 800 })
  browser.setDefaultTimeout(15_000)

  await browser.goto('/projects/p1/app/development/Project?id=p1')
  // The page's record, with its client and its tasks (two of more).
  await expect(browser.locator('h2.page-title')).toHaveText('Apollo for Acme Ltd: 2 tasks and more')

  // The table shows the projects' own fields; the included client only when it's chosen.
  await expect(browser.getByText('Gemini')).toBeVisible()
  await expect(browser.getByRole('columnheader', { name: 'Title' })).toBeVisible()
  await expect(browser.getByRole('columnheader', { name: 'Client' })).toHaveCount(0)

  // A page action gets the whole record: its key, its client and its tasks.
  await browser.getByRole('button', { name: 'Notify the client' }).click()
  await expect.poll(() => ran.length).toBe(1)
  expect(ran[0]).toMatchObject({
    kind: 'workflow', name: 'Notify client',
    rows: [{ Id: 'p1', Title: 'Apollo', ClientId: 'c1', Client: client, Tasks: [{ Summary: 'Launch' }, { Summary: 'Land' }], TasksMore: true }]
  })
})

// record('Model', key) (Related-Records-Plan step 5): the title reads a client the page doesn't
// load as a data item, by the key the page's record holds; a page action whose values read a
// record waits for it, so the workflow gets the client, not null. The page asks for the records
// by its own name, a request per model, and the server says which it may read.
test('record() reads a record by key, and a page action waits for it', async ({ page: browser }) => {
  const ran: unknown[] = []
  const asked: { page?: string; model: string; keys: string[] }[] = []
  const recordPage = {
    name: 'Invoice',
    params: [{ name: 'id', type: 'text' }],
    props: { title: '{{ page.record.Number }} for {{ record(\'Client\', page.record.ClientId).Name ?? \'…\' }}' },
    data: [{ id: 'd-invoice', name: 'invoice', source: null, model: 'Invoice', query: null, one: true, recordId: '{{ page.params.id }}', pageRecord: true, filters: [] }],
    components: [{
      id: 'b', type: 'button', name: 'send', layout: { x: 0, y: 0, w: 3, h: 5 }, props: { label: 'Send to the client' },
      // The owner's record isn't read until the button's values are worked out: the action waits for it.
      events: [{ id: 'h', event: 'click', action: 'runAutomation', params: {
        kind: 'workflow', name: 'Send invoice', values: { client: '{{ record(\'Client\', page.record.ClientId) }}', owner: '{{ record(\'Person\', page.record.OwnerId).Email }}' }
      } }]
    }]
  }
  await browser.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Agency', slug: 'agency', description: null, rootNamespace: 'Agency', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [recordPage], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Invoice', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data')
      return json(route, { columns: [{ name: 'Id', type: 'Key' }, { name: 'Number', type: 'Text' }, { name: 'ClientId', type: 'Key' }, { name: 'OwnerId', type: 'Key' }],
        rows: [['i1', 'INV-7', 'c1', 'u9']], total: 1 })
    if (path === '/api/projects/p1/environments/development/page-data/record') {
      const body = request.postDataJSON()
      asked.push(body)
      // The owner comes a moment later, so the action has to wait for it.
      if (body.model === 'Person') await new Promise(resolve => setTimeout(resolve, 400))
      const records: Record<string, Record<string, unknown>> = body.model === 'Client' ? { c1: client } : { u9: { Id: 'u9', Email: 'olive@agency.test' } }
      return json(route, { records: Object.fromEntries(body.keys.filter((k: string) => k in records).map((k: string) => [k, records[k]])) })
    }
    if (path === '/api/projects/p1/environments/development/page-actions/run') {
      ran.push(request.postDataJSON())
      return json(route, { kind: 'workflow', runId: 'r1', status: 'Completed', result: null, error: null, items: 1 })
    }
    return json(route, [])
  })
  await browser.setViewportSize({ width: 1280, height: 800 })
  browser.setDefaultTimeout(15_000)

  await browser.goto('/projects/p1/app/development/Invoice?id=i1')
  await expect(browser.locator('h2.page-title')).toHaveText('INV-7 for Acme Ltd')
  expect(asked[0]).toMatchObject({ page: 'Invoice', model: 'Client', source: null, keys: ['c1'] })

  await browser.getByRole('button', { name: 'Send to the client' }).click()
  await expect.poll(() => ran.length).toBe(1)
  expect(ran[0]).toMatchObject({ kind: 'workflow', name: 'Send invoice', values: { client, owner: 'olive@agency.test' } })
  // The client was read once: kept for the page.
  expect(asked.filter(a => a.model === 'Client')).toHaveLength(1)
})
