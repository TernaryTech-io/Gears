import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// Related records in format 4 (Page-Data-Plan steps 2.1 and 2.2): a Project page's Record item
// brings its client (a Record child, through Client) and its tasks (a Model child, through
// Task.Project); each child reads with its parent's record, sent as $parent, so the title reads
// {{ projectClient.record.Name }} and the tasks' total, and a table shows the tasks. A Model item
// includes its has-one Client; a table reading it doesn't show the included columns unless they're
// chosen. A page action passes the record on to a workflow. A small fake Gears server answers here;
// the reads themselves are the server's (PageDataTests, ChildItemsTests).

const at = '2026-12-01T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const page = {
  name: 'Project',
  params: [{ name: 'id', type: 'text' }],
  props: { title: '{{ project.record.Title }} for {{ projectClient.record.Name }}: {{ projectTasks.total }} tasks' },
  data: [
    { id: 'd-project', name: 'project', kind: 'record', source: null, model: 'Project', query: null, recordId: '{{ page.params.id }}' },
    { id: 'd-client', name: 'projectClient', kind: 'record', source: null, model: 'Client', query: null, parent: 'd-project', relation: 'Client' },
    { id: 'd-tasks', name: 'projectTasks', kind: 'model', source: null, model: 'Task', query: null, parent: 'd-project', relation: 'Task.Project' },
    { id: 'd-projects', name: 'projects', kind: 'model', source: null, model: 'Project', query: null, include: ['Client'] }
  ],
  components: [
    { id: 't', type: 'table', name: 'projectTable', layout: { x: 0, y: 0, w: 12, h: 20 }, props: { data: { item: 'projects', pageSize: 25 } } },
    { id: 'k', type: 'table', name: 'taskTable', layout: { x: 0, y: 20, w: 12, h: 20 }, props: { data: { item: 'projectTasks', pageSize: 25 } } },
    {
      id: 'b', type: 'button', name: 'notify', layout: { x: 0, y: 40, w: 3, h: 5 }, props: { label: 'Notify the client' },
      events: [{ id: 'h', event: 'click', action: 'runAutomation', params: { kind: 'workflow', name: 'Notify client', rows: '{{ project.record }}' } }]
    }
  ]
}
const client = { Id: 'c1', Name: 'Acme Ltd', Email: 'hello@acme.test' }
const project = (id: string, title: string) => [id, title, 'c1']

test('Child items read through their parent\'s record, and a page action passes the record on', async ({ page: browser }) => {
  const ran: unknown[] = []
  const asked: { item: string; values?: Record<string, unknown> }[] = []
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
      asked.push(body)
      const parent = body.values?.$parent as Record<string, unknown> | undefined
      const columns = [{ name: 'Id', type: 'Key' }, { name: 'Title', type: 'Text' }, { name: 'ClientId', type: 'Key' }]
      if (body.item === 'project')
        return json(route, body.values?.$record === 'p1' ? { columns, rows: [project('p1', 'Apollo')], total: 1 } : { columns, rows: [], total: 0 })
      // A child: by its parent's record; what keeps a new row under it comes back.
      if (body.item === 'projectClient')
        return json(route, { columns: [{ name: 'Id', type: 'Key' }, { name: 'Name', type: 'Text' }, { name: 'Email', type: 'Text' }],
          rows: parent?.ClientId === 'c1' ? [[client.Id, client.Name, client.Email]] : [], total: parent?.ClientId === 'c1' ? 1 : 0,
          child: { relation: 'Client', many: false, key: 'ClientId', targetKey: 'Id', value: parent?.ClientId ?? null } })
      if (body.item === 'projectTasks') {
        const tasks = parent?.Id === 'p1' ? [['t1', 'Launch', 'p1'], ['t2', 'Land', 'p1'], ['t3', 'Lift off', 'p1']] : []
        const child = { relation: 'Task.Project', many: true, key: 'Id', targetKey: 'ProjectId', value: parent?.Id ?? null }
        // Its total: a count, asked for when the title reads it.
        if (body.aggregates?.length) return json(route, { columns: [{ name: 'v', type: 'Number' }], rows: [[tasks.length]], total: 1, child })
        return json(route, { columns: [{ name: 'Id', type: 'Key' }, { name: 'Summary', type: 'Text' }, { name: 'ProjectId', type: 'Key' }],
          rows: tasks, total: tasks.length, child })
      }
      return json(route, { columns, rows: [project('p1', 'Apollo'), project('p2', 'Gemini')], total: 2, included: { Client: { key: 'ClientId', values: { c1: client } } } })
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
  // The record, its client and how many tasks it has: the children read once the record is there.
  await expect(browser.locator('h2.page-title')).toHaveText('Apollo for Acme Ltd: 3 tasks')
  expect(asked.find(a => a.item === 'projectClient' && a.values?.$parent)?.values?.$parent).toMatchObject({ Id: 'p1', ClientId: 'c1' })
  // The task table shows the project's tasks.
  await expect(browser.getByText('Lift off')).toBeVisible()

  // The table shows the projects' own fields; the included client only when it's chosen.
  await expect(browser.getByText('Gemini')).toBeVisible()
  await expect(browser.getByRole('columnheader', { name: 'Title' })).toBeVisible()
  await expect(browser.getByRole('columnheader', { name: 'Client' })).toHaveCount(0)

  // A page action gets the whole record.
  await browser.getByRole('button', { name: 'Notify the client' }).click()
  await expect.poll(() => ran.length).toBe(1)
  expect(ran[0]).toMatchObject({
    kind: 'workflow', name: 'Notify client',
    rows: [{ Id: 'p1', Title: 'Apollo', ClientId: 'c1' }]
  })
})

// record('Model', key) (Related-Records-Plan step 5): the title reads a client the page doesn't
// load as a data item, by the key the invoice's record holds; a page action whose values read a
// record waits for it, so the workflow gets the client, not null. The page asks for the records
// by its own name, a request per model, and the server says which it may read.
test('record() reads a record by key, and a page action waits for it', async ({ page: browser }) => {
  const ran: unknown[] = []
  const asked: { page?: string; model: string; keys: string[] }[] = []
  const recordPage = {
    name: 'Invoice',
    params: [{ name: 'id', type: 'text' }],
    props: { title: '{{ invoice.record.Number }} for {{ record(\'Client\', invoice.record.ClientId).Name ?? \'…\' }}' },
    data: [{ id: 'd-invoice', name: 'invoice', kind: 'record', source: null, model: 'Invoice', query: null, recordId: '{{ page.params.id }}' }],
    components: [{
      id: 'b', type: 'button', name: 'send', layout: { x: 0, y: 0, w: 3, h: 5 }, props: { label: 'Send to the client' },
      // The owner's record isn't read until the button's values are worked out: the action waits for it.
      events: [{ id: 'h', event: 'click', action: 'runAutomation', params: {
        kind: 'workflow', name: 'Send invoice', values: { client: '{{ record(\'Client\', invoice.record.ClientId) }}', owner: '{{ record(\'Person\', invoice.record.OwnerId).Email }}' }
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
