import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The components on page data format 4 (Page-Data-Plan Phase 4), in the app:
// - a Table on a Model item, with its own filter and sort, and an Advanced table on a Query item (4.1)
// - a Form on a Record item: it shows the record, saves it and refreshes the item; made in Edit mode
//   without one, the page's address takes the new record (4.2)
// - Editable tables on the Record item's child Model item, in the form and outside it: a row added
//   there takes the parent's key; without a record there's nothing to add to (4.3)
// A small fake Gears server, and the app's API behind it, answer here, keeping what's saved.

const at = '2026-12-05T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const property = (name: string, type = 'String', required = false) => ({ name, originalName: null, type, array: false, textFormat: null, nullable: !required, required })
const models = [
  {
    name: 'Project', route: 'api/agency/project', display: 'Title', properties: [property('Id'), property('Title', 'String', true), property('ClientId')],
    relations: [{ name: 'Client', kind: 'HasOne', target: 'Client', inverseProperty: null, foreignKey: 'ClientId', inverseKey: null }]
  },
  { name: 'Client', route: 'api/agency/client', display: 'Name', properties: [property('Id'), property('Name', 'String', true)], relations: [] },
  {
    name: 'Task', route: 'api/agency/task', display: 'Summary', properties: [property('Id'), property('Summary', 'String', true), property('ProjectId')],
    relations: [{ name: 'Project', kind: 'HasOne', target: 'Project', inverseProperty: null, foreignKey: 'ProjectId', inverseKey: null }]
  }
]
const layout = (y: number, h = 12) => ({ x: 0, y, w: 12, h })
const projectsPage = {
  name: 'Projects',
  data: [
    { id: 'd-projects', name: 'projects', kind: 'model', source: null, model: 'Project', query: null },
    { id: 'd-recent', name: 'recent', kind: 'query', source: null, model: null, query: 'q-recent' }
  ],
  components: [
    { id: 't1', type: 'table', name: 'projectTable', layout: layout(0), props: { data: { item: 'projects', pageSize: 25,
      filters: [{ field: 'Title', operator: 'NotEquals', value: 'Archived' }], sort: { field: 'Title', descending: true } } } },
    { id: 't2', type: 'advancedTable', name: 'recentTable', layout: layout(12), props: { data: { item: 'recent', pageSize: 10 } } }
  ]
}
const tasksTable = (id: string, name: string, y: number) => ({ id, type: 'editableTable', name, layout: layout(y, 14), props: { data: { item: 'projectTasks', pageSize: 25 } } })
const projectPage = {
  name: 'Project',
  params: [{ name: 'id', type: 'text' }],
  props: { title: '{{ project.record.Title ?? \'New project\' }}' },
  data: [
    { id: 'd-project', name: 'project', kind: 'record', source: null, model: 'Project', query: null, recordId: '{{ page.params.id }}' },
    { id: 'd-client', name: 'projectClient', kind: 'record', source: null, model: 'Client', query: null, parent: 'd-project', relation: 'Client' },
    { id: 'd-tasks', name: 'projectTasks', kind: 'model', source: null, model: 'Task', query: null, parent: 'd-project', relation: 'Task.Project' }
  ],
  components: [
    { id: 'c', type: 'text', name: 'clientText', layout: layout(0, 3), props: { value: 'Client: {{ projectClient.record.Name ?? \'none\' }}' } },
    {
      id: 'f', type: 'form', name: 'projectForm', layout: layout(3, 30), props: { mode: 'edit', data: { item: 'project', pageSize: 0 } },
      slots: { body: [
        { id: 'i', type: 'textInput', name: 'titleInput', layout: { x: 0, y: 0, w: 12, h: 4 }, props: { field: 'Title', label: 'Title' } },
        tasksTable('ft', 'formTasks', 4)
      ] }
    },
    tasksTable('ot', 'taskTable', 33)
  ]
}

type Row = Record<string, string | null>
interface Store { projects: Row[]; clients: Row[]; tasks: Row[]; reads: { item: string; component: string | null; values?: Record<string, unknown>; filter?: unknown; sort?: unknown }[]; saved: { method: string; path: string; body: unknown }[] }

async function serve(page: Page): Promise<Store> {
  const store: Store = {
    projects: [{ Id: 'p1', Title: 'Apollo', ClientId: 'c1' }, { Id: 'p2', Title: 'Gemini', ClientId: null }],
    clients: [{ Id: 'c1', Name: 'Acme Ltd' }],
    tasks: [{ Id: 't1', Summary: 'Launch', ProjectId: 'p1' }, { Id: 't2', Summary: 'Wiring', ProjectId: 'p2' }],
    reads: [], saved: []
  }
  const table = (rows: Row[], fields: string[]) => ({ columns: fields.map(f => ({ name: f, type: f.endsWith('Id') || f === 'Id' ? 'Key' : 'Text' })), rows: rows.map(r => fields.map(f => r[f] ?? null)), total: rows.length })
  const lower = (r: Row) => Object.fromEntries(Object.entries(r).map(([k, v]) => [k[0]!.toLowerCase() + k.slice(1), v]))
  const upper = (r: Record<string, unknown>): Row => Object.fromEntries(Object.entries(r).map(([k, v]) => [k[0]!.toUpperCase() + k.slice(1), v == null ? null : String(v)]))
  let made = 0
  await page.route(url => url.pathname.startsWith('/api/') || url.pathname.startsWith('/apps/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Agency', slug: 'agency', description: null, rootNamespace: 'Agency', provider: 'SqlLite', role: 'Owner', created: at, stub: 'agency' })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/app-stub') return json(route, { stub: 'agency' })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models, pages: [projectsPage, projectPage], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Projects', children: [] }, { name: 'Project', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const body = request.postDataJSON()
      store.reads.push(body)
      const parent = body.values?.$parent as Row | undefined
      if (body.item === 'projects') return json(route, table(store.projects, ['Id', 'Title', 'ClientId']))
      if (body.item === 'recent') return json(route, table([{ Summary: 'Launch' }, { Summary: 'Wiring' }], ['Summary']))
      if (body.item === 'project') return json(route, table(store.projects.filter(p => p.Id === body.values?.$record), ['Id', 'Title', 'ClientId']))
      if (body.item === 'projectClient')
        return json(route, { ...table(store.clients.filter(c => parent?.ClientId && c.Id === parent.ClientId), ['Id', 'Name']),
          child: { relation: 'Client', many: false, key: 'ClientId', targetKey: 'Id', value: parent?.ClientId ?? null } })
      if (body.item === 'projectTasks')
        return json(route, { ...table(store.tasks.filter(t => parent?.Id && t.ProjectId === parent.Id), ['Id', 'Summary', 'ProjectId']),
          child: { relation: 'Task.Project', many: true, key: 'Id', targetKey: 'ProjectId', value: parent?.Id ?? null } })
      return json(route, { columns: [], rows: [], total: 0 })
    }
    // The app's API, through Gears' proxy.
    const app = /^\/apps\/development\/agency\/api\/agency\/(project|task)(?:\/([^/]+))?$/.exec(path)
    if (app) {
      const [, model, id] = app
      const list = model === 'project' ? store.projects : store.tasks
      const method = request.method()
      if (method === 'GET' && id) return json(route, lower(list.find(r => r.Id === id)!))
      const body = request.postDataJSON() as Record<string, unknown> | Record<string, unknown>[]
      store.saved.push({ method, path, body })
      if (method === 'PUT' && id) {
        Object.assign(list.find(r => r.Id === id)!, upper(body as Record<string, unknown>))
        return json(route, lower(list.find(r => r.Id === id)!))
      }
      if (method === 'POST') {
        const records = (Array.isArray(body) ? body : [body]).map(r => ({ ...upper(r), Id: `${model![0]}${++made + 8}` }))
        list.push(...records)
        return json(route, Array.isArray(body) ? records.map(lower) : lower(records[0]!))
      }
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 1100 })
  page.setDefaultTimeout(15_000)
  return store
}

test('Tables read a Model item with their own filter and sort, and a Query item', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Projects')
  const projectTable = page.locator('.page-table').first()
  await expect(projectTable.getByText('Apollo')).toBeVisible()
  await expect(projectTable.getByText('Gemini')).toBeVisible()
  // The table's own filter and sort go with its read of the item.
  expect(store.reads.find(r => r.item === 'projects')).toMatchObject({
    component: 'projectTable', sort: [{ field: 'Title', descending: true }],
    filter: { kind: 'group', logic: 'And', children: [{ kind: 'condition', field: 'Title', operator: 'NotEquals', value: 'Archived' }] }
  })
  // The Advanced table on the saved query.
  await expect(page.locator('.page-table').nth(1).getByText('Wiring')).toBeVisible()
  expect(store.reads.find(r => r.item === 'recent')).toMatchObject({ component: 'recentTable' })
})

test('A form shows its Record item, saves it, and the tables on its child add tasks to it', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Project?id=p1')
  await expect(page.locator('h2.page-title')).toHaveText('Apollo')
  await expect(page.getByText('Client: Acme Ltd')).toBeVisible()
  // The form shows the record; both tables show its tasks, not another project's.
  const title = page.getByRole('textbox', { name: 'Title' })
  await expect(title).toHaveValue('Apollo')
  const formTasks = page.locator('.rt-form .page-table')
  const taskTable = page.locator('.page-table').last()
  await expect(formTasks.getByText('Launch')).toBeVisible()
  await expect(taskTable.getByText('Launch')).toBeVisible()
  await expect(taskTable.getByText('Wiring')).toHaveCount(0)

  // Saving the form saves the record, and the page reads it again.
  await title.fill('Apollo 11')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.locator('h2.page-title')).toHaveText('Apollo 11')
  expect(store.saved.find(s => s.method === 'PUT')).toMatchObject({ path: '/apps/development/agency/api/agency/project/p1', body: { title: 'Apollo 11' } })

  // A task added in the table outside the form belongs to the project.
  await taskTable.getByRole('button', { name: 'Add row' }).click()
  await page.keyboard.type('Land')
  await page.keyboard.press('Enter')
  await taskTable.getByRole('button', { name: 'Save' }).click()
  await expect(taskTable.getByText('Land')).toBeVisible()
  const added = store.saved.find(s => s.method === 'POST' && s.path.endsWith('/task'))
  expect(added?.body).toEqual([expect.objectContaining({ summary: 'Land', projectId: 'p1' })])
  // The table in the form reads the same child item, and shows the new task once it's refreshed.
  await formTasks.getByRole('button', { name: 'Refresh' }).click()
  await expect(formTasks.getByText('Land')).toBeVisible()
})

test('Without a record there is nothing to add to, until the form makes one', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Project')
  await expect(page.locator('h2.page-title')).toHaveText('New project')
  const taskTable = page.locator('.page-table').last()
  const add = taskTable.getByRole('button', { name: 'Add row' })
  await expect(add).toBeDisabled()
  await expect(add).toHaveAttribute('title', 'There\'s no project to add to: a new Task belongs to one.')
  // A child reads nothing without its parent's record.
  expect(store.reads.filter(r => r.item === 'projectTasks').every(r => !r.values?.$parent)).toBe(true)

  // Made in Edit mode: the address takes the new record, and its tasks can be added to.
  await page.getByRole('textbox', { name: 'Title' }).fill('Zephyr')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page).toHaveURL(/\/Project\?id=p9$/)
  await expect(page.locator('h2.page-title')).toHaveText('Zephyr')
  await expect(add).toBeEnabled()
  expect(store.saved.find(s => s.method === 'POST')).toMatchObject({ path: '/apps/development/agency/api/agency/project', body: { title: 'Zephyr' } })
})
