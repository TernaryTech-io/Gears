import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The other data components on page data format 4 (Page-Data-Plan Phase 6), in the app: a bar
// chart and a stat card on a Model item, with their own filters; a stat card on a Record item's
// child Model item (its read sends the parent's record); an Image grid and a List view on a Model
// item. A small fake Gears server answers here, grouping and counting as the server would.

const at = '2026-12-06T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const property = (name: string, type = 'String') => ({ name, originalName: null, type, array: false, textFormat: null, nullable: true, required: false })
const models = [
  { name: 'Project', route: 'api/agency/project', display: 'Title', properties: [property('Id'), property('Title'), property('Status'), property('Picture')], relations: [] },
  {
    name: 'Task', route: 'api/agency/task', display: 'Summary', properties: [property('Id'), property('Summary'), property('ProjectId')],
    relations: [{ name: 'Project', kind: 'HasOne', target: 'Project', inverseProperty: null, foreignKey: 'ProjectId', inverseKey: null }]
  }
]
const layout = (y: number, h = 12, x = 0, w = 12) => ({ x, y, w, h })
const notArchived = [{ field: 'Status', operator: 'NotEquals', value: 'Archived' }]
const dashboard = {
  name: 'Dashboard',
  data: [
    { id: 'd-projects', name: 'projects', kind: 'model', source: null, model: 'Project', query: null },
    { id: 'd-apollo', name: 'apollo', kind: 'record', source: null, model: 'Project', query: null, recordId: 'p1' },
    { id: 'd-tasks', name: 'apolloTasks', kind: 'model', source: null, model: 'Task', query: null, parent: 'd-apollo', relation: 'Task.Project' }
  ],
  components: [
    { id: 'c1', type: 'statCard', name: 'liveCard', layout: layout(0, 8, 0, 6), props: { label: 'Live projects', data: { item: 'projects', pageSize: 25, filters: notArchived }, total: { aggregate: 'Count' }, detail: '' } },
    { id: 'c2', type: 'statCard', name: 'taskCard', layout: layout(0, 8, 6, 6), props: { label: 'Apollo tasks', data: { item: 'apolloTasks', pageSize: 25 }, total: { aggregate: 'Count' }, detail: '' } },
    { id: 'ch', type: 'barChart', name: 'statusChart', layout: layout(8, 16), props: { data: { item: 'projects', pageSize: 25, filters: notArchived }, chart: { x: { field: 'Status' }, series: [{ field: null, aggregate: 'Count' }] } } },
    { id: 'g', type: 'imageGrid', name: 'pictures', layout: layout(24, 14), props: { itemsFrom: 'data', data: { item: 'projects', pageSize: 25 }, gallery: { image: 'Picture', from: 'url', caption: 'Title' } } },
    {
      id: 'l', type: 'listView', name: 'projectList', layout: layout(38, 16), props: { title: 'Projects', data: { item: 'projects', pageSize: 25 } },
      slots: { body: [{ id: 'lt', type: 'text', name: 'rowText', layout: { x: 0, y: 0, w: 12, h: 3 }, props: { value: 'Project {{ item.Title }}' } }] }
    }
  ]
}

type Row = Record<string, string | null>
interface Read { item: string; component: string | null; values?: Record<string, unknown>; filter?: { children?: { field: string; operator: string; value: unknown }[] } | null; groupBy?: { field: string }[]; aggregates?: { function: string; field?: string | null; name?: string | null }[] }

const shelfPage = {
  name: 'Shelf',
  data: [{ id: 'd-projects', name: 'projects', kind: 'model', source: null, model: 'Project', query: null }],
  components: [
    { id: 'i', type: 'textInput', name: 'statusInput', layout: layout(0, 4), props: { label: 'Status', value: 'Open' } },
    { id: 'k', type: 'statCard', name: 'allCard', layout: layout(4, 8), props: { label: 'All projects', data: { item: 'projects', pageSize: 25 }, total: { aggregate: 'Count' }, detail: '' } },
    {
      id: 'ct', type: 'container', name: 'shelf', layout: layout(12, 30),
      props: { title: 'Shelf', filters: [{ model: 'Project', field: 'Status', operator: 'Equals', component: 'statusInput' }, { model: 'Task', field: 'Summary', operator: 'Equals', value: 'x' }] },
      slots: { body: [{ id: 't', type: 'table', name: 'shelfTable', layout: layout(0, 20), props: { data: { item: 'projects', pageSize: 25, filters: [{ field: 'Title', operator: 'NotEquals', value: 'Gemini' }] } } }] }
    }
  ]
}

async function serve(page: Page) {
  const reads: Read[] = []
  const projects: Row[] = [
    { Id: 'p1', Title: 'Apollo', Status: 'Open', Picture: '/pictures/apollo.png' },
    { Id: 'p2', Title: 'Gemini', Status: 'Open', Picture: '/pictures/gemini.png' },
    { Id: 'p3', Title: 'Mercury', Status: 'Archived', Picture: '/pictures/mercury.png' }
  ]
  const tasks: Row[] = [{ Id: 't1', Summary: 'Launch', ProjectId: 'p1' }, { Id: 't2', Summary: 'Land', ProjectId: 'p1' }, { Id: 't3', Summary: 'Wiring', ProjectId: 'p2' }]
  // Rows the read keeps: its filter's conditions (Equals and NotEquals), and a child's parent.
  const kept = (rows: Row[], read: Read) => rows.filter(r => (read.filter?.children ?? []).every(c =>
    c.operator === 'Equals' ? r[c.field] === c.value : c.operator === 'NotEquals' ? r[c.field] !== c.value : true))
  function answer(rows: Row[], read: Read) {
    const fields = Object.keys(rows[0] ?? {})
    if (!read.aggregates?.length) return { columns: fields.map(name => ({ name, type: 'Text' })), rows: rows.map(r => fields.map(f => r[f])), total: rows.length }
    const groups = new Map<string, Row[]>()
    for (const r of rows) {
      const key = JSON.stringify((read.groupBy ?? []).map(g => r[g.field]))
      groups.set(key, [...(groups.get(key) ?? []), r])
    }
    if (!read.groupBy?.length && !groups.size) groups.set('[]', [])
    const names = [...(read.groupBy ?? []).map(g => g.field), ...read.aggregates.map(a => a.name ?? 'Count')]
    return {
      columns: names.map(name => ({ name, type: 'Text' })),
      rows: [...groups.entries()].map(([key, list]) => [...JSON.parse(key) as unknown[], ...read.aggregates!.map(() => list.length)]),
      total: groups.size
    }
  }
  await page.route(url => url.pathname.startsWith('/api/') || url.pathname.startsWith('/apps/') || url.pathname.startsWith('/pictures/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path.startsWith('/pictures/')) return route.fulfill({ status: 200, contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>' })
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
        environment: 'development', commit: 'abc', role: 'Owner', models, pages: [dashboard, shelfPage], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Dashboard', children: [] }, { name: 'Shelf', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const read = request.postDataJSON() as Read
      reads.push(read)
      if (read.item === 'projects') return json(route, answer(kept(projects, read), read))
      if (read.item === 'apollo') return json(route, answer(projects.filter(p => p.Id === read.values?.$record), read))
      if (read.item === 'apolloTasks') {
        const parent = read.values?.$parent as Row | undefined
        return json(route, { ...answer(kept(tasks.filter(t => parent?.Id && t.ProjectId === parent.Id), read), read),
          child: { relation: 'Task.Project', many: true, key: 'Id', targetKey: 'ProjectId', value: parent?.Id ?? null } })
      }
      return json(route, { columns: [], rows: [], total: 0 })
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 1400 })
  page.setDefaultTimeout(15_000)
  return reads
}

test('Charts, cards, an Image grid and a List view read the page\'s data items', async ({ page }) => {
  const reads = await serve(page)
  await page.goto('/projects/p1/app/development/Dashboard')

  // The stat cards: live projects (their own filter), and Apollo's tasks (through the Record item).
  await expect(page.locator('.rt-card, .card').filter({ hasText: 'Live projects' })).toContainText('2')
  await expect(page.locator('.rt-card, .card').filter({ hasText: 'Apollo tasks' })).toContainText('2')
  const live = reads.find(r => r.component === 'liveCard')!
  expect(live.aggregates).toEqual([{ function: 'Count', field: null, name: 'v' }])
  expect(live.filter?.children).toEqual([expect.objectContaining({ field: 'Status', operator: 'NotEquals', value: 'Archived' })])
  await expect.poll(() => reads.filter(r => r.component === 'taskCard').some(r => (r.values?.$parent as Row | undefined)?.Id === 'p1')).toBe(true)

  // The chart groups by status, with its own filter.
  await expect.poll(() => reads.some(r => r.component === 'statusChart')).toBe(true)
  const chart = reads.find(r => r.component === 'statusChart')!
  expect(chart.groupBy?.map(g => g.field)).toEqual(['Status'])
  expect(chart.filter?.children).toEqual([expect.objectContaining({ field: 'Status', operator: 'NotEquals' })])
  const drawn = page.getByRole('img', { name: 'statusChart' })
  await expect(drawn).toContainText('Open')
  await expect(drawn).not.toContainText('Archived')

  // The Image grid's pictures and captions, from the item's rows.
  await expect(page.locator('img[src="/pictures/gemini.png"]')).toHaveCount(1)
  await expect(page.getByText('Mercury', { exact: true }).first()).toBeVisible()

  // The List view draws its template once per row.
  for (const title of ['Apollo', 'Gemini', 'Mercury']) await expect(page.getByText(`Project ${title}`)).toBeVisible()
  expect(reads.find(r => r.component === 'projectList')).toMatchObject({ item: 'projects' })
})

test('A container\'s filter on a model narrows the components inside reading it, on top of their own', async ({ page }) => {
  const reads = await serve(page)
  await page.goto('/projects/p1/app/development/Shelf')
  const table = page.locator('.page-table')
  await expect(table.getByRole('cell', { name: 'Apollo', exact: true })).toBeVisible()
  await expect(table.getByRole('cell', { name: 'Mercury', exact: true })).toHaveCount(0)
  await expect(table.getByRole('cell', { name: 'Gemini', exact: true })).toHaveCount(0)
  // Inside: the container's filter (the input's value), then its own; the Task filter isn't its model's.
  const inside = reads.filter(r => r.component === 'shelfTable').at(-1)!
  expect(inside.filter?.children).toEqual([
    expect.objectContaining({ field: 'Status', operator: 'Equals', value: 'Open' }),
    expect.objectContaining({ field: 'Title', operator: 'NotEquals', value: 'Gemini' })
  ])
  // Outside, the card counts every project.
  await expect(page.locator('.card').filter({ hasText: 'All projects' })).toContainText('3')
  expect(reads.filter(r => r.component === 'allCard').every(r => !r.filter)).toBe(true)

  // The input's value changes: the table reads again.
  await page.getByRole('textbox', { name: 'Status' }).fill('Archived')
  await expect(table.getByRole('cell', { name: 'Mercury', exact: true })).toBeVisible()
  await expect(table.getByRole('cell', { name: 'Apollo', exact: true })).toHaveCount(0)
})
