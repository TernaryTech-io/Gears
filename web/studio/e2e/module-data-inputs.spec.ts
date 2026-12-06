import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// Modules' data inputs (Page-Data-Plan Phase 5): a module's Record or Model item that the page gives
// it, by its Module component's dataInputs.
// - In the app, a Record input is the page's item: the module's form shows and saves its record, its
//   child item reads through it, and a record made in Edit mode goes in the page's address. A Model
//   input's reads say where the module's placed, so the server reads the page's item.
// - In the Page Builder, placing a module gives each input the page's one item that suits it, or a
//   new one; the inspector changes it, and renaming the page's item keeps the mapping.
// A small fake Gears server, and the app's API behind it, answer here.

const at = '2026-12-06T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const property = (name: string, type = 'String', required = false) => ({ name, originalName: null, type, array: false, textFormat: null, nullable: !required, required })
const models = [
  { name: 'Project', route: 'api/agency/project', display: 'Title', properties: [property('Id'), property('Title', 'String', true)], relations: [] },
  {
    name: 'Task', route: 'api/agency/task', display: 'Summary', properties: [property('Id'), property('Summary', 'String', true), property('ProjectId')],
    relations: [{ name: 'Project', kind: 'HasOne', target: 'Project', inverseProperty: null, foreignKey: 'ProjectId', inverseKey: null }]
  }
]
const layout = (y: number, h = 12) => ({ x: 0, y, w: 12, h })
const editor = {
  name: 'ProjectEditor', description: 'Edits a project', width: 12, height: 40,
  data: [
    { id: 'm-project', name: 'record', kind: 'record', source: null, model: 'Project', query: null, input: true },
    { id: 'm-tasks', name: 'recordTasks', kind: 'model', source: null, model: 'Task', query: null, parent: 'm-project', relation: 'Task.Project' }
  ],
  components: [
    { id: 'mt', type: 'text', name: 'heading', layout: layout(0, 3), props: { value: 'Editing {{ record.record.Title ?? \'nothing\' }}' } },
    {
      id: 'mf', type: 'form', name: 'projectForm', layout: layout(3, 20), props: { mode: 'edit', data: { item: 'record', pageSize: 0 } },
      slots: { body: [{ id: 'mi', type: 'textInput', name: 'titleInput', layout: { x: 0, y: 0, w: 12, h: 4 }, props: { field: 'Title', label: 'Title' } }] }
    },
    { id: 'mtt', type: 'table', name: 'taskTable', layout: layout(23, 14), props: { data: { item: 'recordTasks', pageSize: 25 } } }
  ],
  variables: []
}
const lister = {
  name: 'ProjectList', description: 'Lists projects', width: 12, height: 14,
  data: [{ id: 'm-rows', name: 'rows', kind: 'model', source: null, model: 'Project', query: null, input: true }],
  components: [{ id: 'lt', type: 'table', name: 'rowTable', layout: layout(0, 14), props: { data: { item: 'rows', pageSize: 25 } } }],
  variables: []
}
const projectPage = {
  name: 'Project',
  params: [{ name: 'id', type: 'text' }],
  props: { title: '{{ project.record.Title ?? \'New project\' }}' },
  data: [
    { id: 'd-project', name: 'project', kind: 'record', source: null, model: 'Project', query: null, recordId: '{{ page.params.id }}' },
    { id: 'd-projects', name: 'projects', kind: 'model', source: null, model: 'Project', query: null }
  ],
  components: [
    { id: 'e', type: 'module', name: 'editor1', layout: layout(0, 40), props: { module: 'ProjectEditor', dataInputs: { record: 'project' } } },
    { id: 'l', type: 'module', name: 'list1', layout: layout(40, 14), props: { module: 'ProjectList', dataInputs: { rows: 'projects' } } }
  ]
}

type Row = Record<string, string | null>
interface Read { item: string; module?: string; component: string | null; values?: Record<string, unknown>; placement?: unknown }
interface Store { projects: Row[]; tasks: Row[]; reads: Read[]; saved: { method: string; path: string; body: unknown }[] }

async function serveApp(page: Page): Promise<Store> {
  const store: Store = {
    projects: [{ Id: 'p1', Title: 'Apollo' }, { Id: 'p2', Title: 'Gemini' }],
    tasks: [{ Id: 't1', Summary: 'Launch', ProjectId: 'p1' }, { Id: 't2', Summary: 'Wiring', ProjectId: 'p2' }],
    reads: [], saved: []
  }
  const table = (rows: Row[], fields: string[]) => ({ columns: fields.map(f => ({ name: f, type: f.endsWith('Id') || f === 'Id' ? 'Key' : 'Text' })), rows: rows.map(r => fields.map(f => r[f] ?? null)), total: rows.length })
  const lower = (r: Row) => Object.fromEntries(Object.entries(r).map(([k, v]) => [k[0]!.toLowerCase() + k.slice(1), v]))
  const upper = (r: Record<string, unknown>): Row => Object.fromEntries(Object.entries(r).map(([k, v]) => [k[0]!.toUpperCase() + k.slice(1), v == null ? null : String(v)]))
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
        environment: 'development', commit: 'abc', role: 'Owner', models, pages: [projectPage], modules: [editor, lister], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Project', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const body = request.postDataJSON() as Read
      store.reads.push(body)
      const parent = body.values?.$parent as Row | undefined
      if (!body.module && body.item === 'project') return json(route, table(store.projects.filter(p => p.Id === body.values?.$record), ['Id', 'Title']))
      if (!body.module && body.item === 'projects') return json(route, table(store.projects, ['Id', 'Title']))
      // The Model input reads as the page's projects, where the module's placed.
      if (body.module === 'ProjectList' && body.item === 'rows') return json(route, table(store.projects, ['Id', 'Title']))
      if (body.module === 'ProjectEditor' && body.item === 'recordTasks')
        return json(route, { ...table(store.tasks.filter(t => parent?.Id && t.ProjectId === parent.Id), ['Id', 'Summary', 'ProjectId']),
          child: { relation: 'Task.Project', many: true, key: 'Id', targetKey: 'ProjectId', value: parent?.Id ?? null } })
      return json(route, { columns: [], rows: [], total: 0 })
    }
    const app = /^\/apps\/development\/agency\/api\/agency\/project(?:\/([^/]+))?$/.exec(path)
    if (app) {
      const [, id] = app
      const method = request.method()
      if (method === 'GET' && id) return json(route, lower(store.projects.find(r => r.Id === id)!))
      const body = request.postDataJSON() as Record<string, unknown>
      store.saved.push({ method, path, body })
      if (method === 'PUT' && id) {
        Object.assign(store.projects.find(r => r.Id === id)!, upper(body))
        return json(route, lower(store.projects.find(r => r.Id === id)!))
      }
      if (method === 'POST') {
        const record = { ...upper(body), Id: 'p9' }
        store.projects.push(record)
        return json(route, lower(record))
      }
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 1200 })
  page.setDefaultTimeout(15_000)
  return store
}

test('A module reads, saves and adds through the page items its data inputs are given', async ({ page }) => {
  const store = await serveApp(page)
  await page.goto('/projects/p1/app/development/Project?id=p1')
  await expect(page.locator('h2.page-title')).toHaveText('Apollo')

  // The Record input is the page's project: its form and text show it, and its child reads through it.
  await expect(page.getByText('Editing Apollo')).toBeVisible()
  const title = page.getByRole('textbox', { name: 'Title' })
  await expect(title).toHaveValue('Apollo')
  const taskTable = page.locator('.rt-module').first().locator('.page-table')
  await expect(taskTable.getByText('Launch')).toBeVisible()
  await expect(taskTable.getByText('Wiring')).toHaveCount(0)
  expect(store.reads.filter(r => r.item === 'recordTasks').at(-1)).toMatchObject({ module: 'ProjectEditor', values: { $parent: { Id: 'p1' } } })
  // Its record is read once, by the page: the module doesn't read the input itself.
  expect(store.reads.filter(r => r.item === 'record')).toHaveLength(0)

  // The Model input's reads say where the module's placed.
  const rowTable = page.locator('.rt-module').nth(1).locator('.page-table')
  await expect(rowTable.getByText('Gemini')).toBeVisible()
  expect(store.reads.find(r => r.item === 'rows')).toMatchObject({ module: 'ProjectList', component: 'rowTable', placement: { page: 'Project', component: 'list1' } })

  // Saving the module's form saves the page's record, and the page reads it again.
  await title.fill('Apollo 11')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.locator('h2.page-title')).toHaveText('Apollo 11')
  await expect(page.getByText('Editing Apollo 11')).toBeVisible()
  expect(store.saved.find(s => s.method === 'PUT')).toMatchObject({ path: '/apps/development/agency/api/agency/project/p1', body: { title: 'Apollo 11' } })
})

test('A record made through a module goes in the page\'s address', async ({ page }) => {
  const store = await serveApp(page)
  await page.goto('/projects/p1/app/development/Project')
  await expect(page.locator('h2.page-title')).toHaveText('New project')
  await expect(page.getByText('Editing nothing')).toBeVisible()
  await page.getByRole('textbox', { name: 'Title' }).fill('Zephyr')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page).toHaveURL(/\/Project\?id=p9$/)
  await expect(page.locator('h2.page-title')).toHaveText('Zephyr')
  await expect(page.getByText('Editing Zephyr')).toBeVisible()
  expect(store.saved.find(s => s.method === 'POST')).toMatchObject({ path: '/apps/development/agency/api/agency/project', body: { title: 'Zephyr' } })
})

// ---- The Page Builder ----

const field = (name: string, type = 'Text') => ({ name, type, nullable: true, operators: ['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty'] })
const schema = {
  sources: [{
    name: null, label: 'Project Database', kind: 'Database', writable: true,
    models: [
      { name: 'Project', fields: [field('Id', 'Key'), field('Title')], related: [{ name: 'Task.Project', target: 'Task', many: true, key: 'Id', targetKey: 'ProjectId' }] },
      { name: 'Task', fields: [field('Id', 'Key'), field('Summary'), field('ProjectId', 'Key')], related: [{ name: 'Project', target: 'Project', many: false, key: 'ProjectId', targetKey: 'Id' }] }
    ]
  }],
  queries: []
}
const builderPage = {
  name: 'Project', props: { title: 'Project' }, params: [{ name: 'id', type: 'text' }],
  data: [{ id: 'd-project', name: 'project', kind: 'record', source: null, model: 'Project', query: null, recordId: '{{ page.params.id }}' }],
  components: []
}

async function serveBuilder(page: Page, saved: unknown[], shown: typeof builderPage = builderPage, modules: unknown[] = [editor, lister]) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Agency', slug: 'agency', description: null, rootNamespace: 'Agency', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/page-builder/data') return json(route, schema)
    if (path === '/api/projects/p1/pages/Project' && request.method() === 'PUT') {
      const body = request.postDataJSON()
      saved.push(body.page)
      return json(route, { commit: 'def', pages: [body.page], issues: [] })
    }
    if (path === '/api/projects/p1/pages') return json(route, { commit: 'abc', pages: [shown], issues: [] })
    if (path === '/api/projects/p1/pages/Project') return json(route, { commit: 'abc', page: shown })
    if (path.startsWith('/api/projects/p1/modules/') && request.method() === 'PUT') {
      modules.push(request.postDataJSON().module)
      return json(route, { commit: 'def', modules, issues: [] })
    }
    if (path === '/api/projects/p1/modules') return json(route, { commit: 'abc', modules, issues: [] })
    if (path === '/api/projects/p1/footer') return json(route, { commit: 'abc', footer: null, issues: [] })
    if (path === '/api/projects/p1/app-builder')
      return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation: { menu: [], hidden: [], access: {} }, logo: false, frameDomains: null })
    if (path.endsWith('/page-data')) return json(route, { columns: [], rows: [], total: 0 })
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
}

test('Placing a module gives its data inputs the page\'s items, or new ones', async ({ page }) => {
  const saved: unknown[] = []
  await serveBuilder(page, saved)
  await page.goto('/projects/p1/pages?page=Project')
  await page.getByRole('tab', { name: 'Modules' }).click()
  const tile = (name: string) => page.locator('.module-tile').filter({ hasText: name })

  // The editor's Record input takes the page's one Record item of Project.
  await tile('ProjectEditor').getByRole('button', { name: 'Add' }).click()
  await page.getByRole('tab', { name: 'Content' }).click()
  const record = page.getByRole('combobox', { name: 'Data input record' })
  await expect(record.locator('option:checked')).toHaveText('project')

  // The list's Model input: there's no Model item of Project, so a new one is made.
  await tile('ProjectList').getByRole('button', { name: 'Add' }).click()
  await page.getByRole('tab', { name: 'Content' }).click()
  const rows = page.getByRole('combobox', { name: 'Data input rows' })
  await expect(rows.locator('option:checked')).toHaveText('projects')

  // Renaming the page's item keeps what it's given to.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline-root').click()
  await page.getByRole('tab', { name: 'Data' }).click()
  await page.getByRole('button', { name: 'Edit project', exact: true }).click()
  // (Its title follows the name as it's typed.)
  const dialog = page.getByRole('dialog', { name: /^Data item / })
  await dialog.getByRole('textbox', { name: 'Data item name' }).fill('current')
  await dialog.getByRole('button', { name: 'Save' }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('button', { name: 'Edit current', exact: true })).toContainText('1 component')

  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(1)
  const result = saved[0] as { data: { name: string; kind: string; model: string }[]; components: { type: string; props: Record<string, unknown> }[] }
  expect(result.data.map(i => [i.name, i.kind, i.model])).toEqual([['current', 'record', 'Project'], ['projects', 'model', 'Project']])
  expect(result.components.map(c => c.props)).toEqual([
    expect.objectContaining({ module: 'ProjectEditor', dataInputs: { record: 'current' } }),
    expect.objectContaining({ module: 'ProjectList', dataInputs: { rows: 'projects' } })
  ])
})

test('Detached, a module\'s Record input is the page\'s item; saved as a module again, it\'s an input', async ({ page }) => {
  const saved: unknown[] = []
  const modules: { name: string; data?: Record<string, unknown>[] }[] = [editor, lister]
  const placed = { ...builderPage, components: [projectPage.components[0]!] } as unknown as typeof builderPage
  await serveBuilder(page, saved, placed, modules)
  await page.goto('/projects/p1/pages?page=Project')
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('editor1', { exact: true }).click()
  await page.getByRole('button', { name: 'More', exact: true }).click()
  await page.getByRole('menuitem', { name: /Detach/ }).click()

  // Its child item joins the page's under the project; what read the input reads the project.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline-root').click()
  await page.getByRole('tab', { name: 'Data' }).click()
  await expect(page.getByRole('button', { name: 'Edit recordTasks', exact: true })).toContainText('through Task.Project')
  await expect(page.getByRole('button', { name: 'Edit record', exact: true })).toHaveCount(0)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(1)
  type Saved = { data: { id: string; name: string; parent?: string; input?: boolean }[]; components: { type: string; props: Record<string, unknown>; slots?: { body: { name: string; props: Record<string, unknown>; slots?: { body: { name: string }[] } }[] } }[] }
  const detached = saved[0] as Saved
  expect(detached.data.map(i => [i.name, i.parent ?? null])).toEqual([['project', null], ['recordTasks', 'd-project']])
  const body = detached.components[0]!.slots!.body
  expect(body.find(c => c.name === 'heading')?.props.value).toBe('Editing {{ project.record.Title ?? \'nothing\' }}')
  expect(body.find(c => c.name === 'projectForm')?.props.data).toMatchObject({ item: 'project' })
  expect(body.find(c => c.name === 'taskTable')?.props.data).toMatchObject({ item: 'recordTasks' })

  // Saved as a module, the project is a data input again, which the page gives the same item.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText(/^container\d+$/).click()
  page.once('dialog', d => void d.accept('ProjectCard'))
  await page.getByRole('button', { name: 'More', exact: true }).click()
  await page.getByRole('menuitem', { name: /Save as module/ }).click()
  await expect.poll(() => modules.length).toBe(3)
  const card = modules[2]!
  expect(card.data?.map(i => [i.name, i.input ?? false, i.recordId ?? null])).toEqual([['project', true, null], ['recordTasks', false, null]])
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(2)
  const again = saved[1] as Saved
  expect(again.components.map(c => c.props)).toEqual([expect.objectContaining({ module: 'ProjectCard', dataInputs: { project: 'project' } })])
  expect(again.data.map(i => i.name)).toEqual(['project', 'recordTasks'])
})
