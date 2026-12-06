import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// A handler sets a Record item's record (setRecord), in the app: an employee directory, where a
// row's click sets the employee item's record and shows a side panel with a form on it. The form,
// a card's text in the panel and a text on the page all follow the item, without the page reloading.
// A New button sets no record: the form makes one, and the item takes it.
// A small fake Gears server, and the app's API behind it, answer here, keeping what's saved.

const at = '2026-12-06T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const property = (name: string, type = 'String', required = false) => ({ name, originalName: null, type, array: false, textFormat: null, nullable: !required, required })
const models = [{ name: 'Employee', route: 'api/agency/employee', display: 'Name', properties: [property('Id'), property('Name', 'String', true), property('Title')], relations: [] }]
const layout = (y: number, h = 12) => ({ x: 0, y, w: 12, h })
const show = { id: 'h-show', event: '', action: 'controlComponent', target: 'editPanel', method: 'show', params: {} }
const directory = {
  name: 'Employees',
  data: [
    { id: 'd-employees', name: 'employees', kind: 'model', source: null, model: 'Employee', query: null },
    { id: 'd-employee', name: 'employee', kind: 'record', source: null, model: 'Employee', query: null }
  ],
  components: [
    { id: 's', type: 'text', name: 'selectedText', layout: layout(0, 3), props: { value: 'Selected: {{ employee.record.Name ?? \'none\' }}' } },
    {
      id: 'n', type: 'button', name: 'newButton', layout: layout(3, 3), props: { label: 'New employee' },
      events: [{ id: 'h-new', event: 'click', action: 'controlComponent', target: 'employee', method: 'setRecord', params: { id: '' }, onSuccess: [show] }]
    },
    {
      id: 't', type: 'table', name: 'employeesTable', layout: layout(6, 24), props: { data: { item: 'employees', pageSize: 25 } },
      events: [{ id: 'h-row', event: 'rowClick', action: 'controlComponent', target: 'employee', method: 'setRecord', params: { id: '{{ employeesTable.selectedRow.Id }}' }, onSuccess: [show] }]
    }
  ],
  frames: [{
    id: 'p', type: 'sidePanel', name: 'editPanel', layout: layout(0, 0), props: { title: 'Employee' },
    slots: { body: [
      { id: 'c', type: 'text', name: 'cardText', layout: layout(0, 3), props: { value: 'Card: {{ employee.record.Name }}, {{ employee.record.Title }}' } },
      {
        id: 'f', type: 'form', name: 'employeeForm', layout: layout(3, 20), props: { mode: 'edit', data: { item: 'employee', pageSize: 0 } },
        slots: { body: [{ id: 'i', type: 'textInput', name: 'nameInput', layout: { x: 0, y: 0, w: 12, h: 4 }, props: { field: 'Name', label: 'Name' } }] }
      }
    ] }
  }]
}

type Row = Record<string, string | null>
interface Store { employees: Row[]; versions: Record<string, number>; fetched: string[]; reads: { item: string; component: string | null; values?: Record<string, unknown> }[]; saved: { method: string; path: string; body: unknown }[] }

async function serve(page: Page): Promise<Store> {
  const store: Store = { employees: [{ Id: 'e1', Name: 'Ada', Title: 'Engineer' }, { Id: 'e2', Name: 'Grace', Title: 'Admiral' }], versions: { e1: 3, e2: 1 }, fetched: [], reads: [], saved: [] }
  const fields = ['Id', 'Name', 'Title']
  const table = (rows: Row[]) => ({ columns: fields.map(f => ({ name: f, type: f === 'Id' ? 'Key' : 'Text' })), rows: rows.map(r => fields.map(f => r[f] ?? null)), total: rows.length })
  const lower = (r: Row) => Object.fromEntries(Object.entries(r).map(([k, v]) => [k[0]!.toLowerCase() + k.slice(1), v]))
  // As the app's API gives a record: with its version (the page's reads carry none; the data source keeps it).
  const given = (r: Row) => ({ ...lower(r), version: { createdBy: 'pat', createdAt: at, updatedBy: 'pat', updatedAt: at, versionNum: store.versions[r.Id!] } })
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
        environment: 'development', commit: 'abc', role: 'Owner', models, pages: [directory], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Employees', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data') {
      const body = request.postDataJSON()
      store.reads.push(body)
      if (body.item === 'employees') return json(route, table(store.employees))
      if (body.item === 'employee') return json(route, table(store.employees.filter(e => e.Id === body.values?.$record)))
      return json(route, { columns: [], rows: [], total: 0 })
    }
    // The app's API, through Gears' proxy.
    const app = /^\/apps\/development\/agency\/api\/agency\/employee(?:\/([^/]+))?$/.exec(path)
    if (app) {
      const [, id] = app
      const method = request.method()
      if (method === 'GET' && id) store.fetched.push(id)
      if (method === 'GET' && id) return json(route, given(store.employees.find(r => r.Id === id)!))
      const { version: _, ...body } = request.postDataJSON() as Record<string, unknown>
      store.saved.push({ method, path, body })
      if (method === 'PUT' && id) {
        Object.assign(store.employees.find(r => r.Id === id)!, upper(body))
        store.versions[id]!++
        return json(route, given(store.employees.find(r => r.Id === id)!))
      }
      if (method === 'POST') {
        const made = { Title: null, ...upper(body), Id: `e${store.employees.length + 1}` }
        store.employees.push(made)
        store.versions[made.Id] = 1
        return json(route, given(made))
      }
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 1000 })
  page.setDefaultTimeout(15_000)
  return store
}

test('A row\'s click sets the Record item\'s record: the form, a card and the page follow it, without reloading', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Employees')
  await expect(page.getByText('Selected: none')).toBeVisible()
  // With no record, the item isn't read.
  expect(store.reads.filter(r => r.item === 'employee').every(r => r.values?.$record === undefined || r.values?.$record === null)).toBe(true)

  const table = page.locator('.page-table')
  await table.getByRole('cell', { name: 'Grace', exact: true }).click()
  await expect(page.getByText('Selected: Grace')).toBeVisible()
  await expect(page.getByText('Card: Grace, Admiral')).toBeVisible()
  const name = page.getByRole('textbox', { name: 'Name' })
  await expect(name).toHaveValue('Grace')
  expect(store.reads.filter(r => r.item === 'employee').at(-1)?.values?.$record).toBe('e2')
  await expect(page).toHaveURL(/\/Employees$/)

  // Closed, and another row: everything follows.
  const panel = page.getByRole('dialog', { name: 'Employee' })
  await panel.getByRole('button', { name: 'Close' }).click()
  await expect(panel).toBeHidden()
  await table.getByRole('cell', { name: 'Ada', exact: true }).click()
  await expect(page.getByText('Card: Ada, Engineer')).toBeVisible()
  await expect(name).toHaveValue('Ada')
  await expect(page.getByText('Selected: Ada')).toBeVisible()

  // Saving the form saves that employee, and the item reads it again.
  await name.fill('Ada Lovelace')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Selected: Ada Lovelace')).toBeVisible()
  expect(store.saved.find(s => s.method === 'PUT')).toMatchObject({ path: '/apps/development/agency/api/agency/employee/e1', body: { name: 'Ada Lovelace' } })
})

test('Setting no record empties the item; a form that makes one gives the item its record', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Employees')
  await page.locator('.page-table').getByRole('cell', { name: 'Grace', exact: true }).click()
  await expect(page.getByText('Selected: Grace')).toBeVisible()
  await page.getByRole('dialog', { name: 'Employee' }).getByRole('button', { name: 'Close' }).click()

  await page.getByRole('button', { name: 'New employee' }).click()
  await expect(page.getByText('Selected: none')).toBeVisible()
  const name = page.getByRole('textbox', { name: 'Name' })
  await expect(name).toHaveValue('')
  await name.fill('Katherine')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Selected: Katherine')).toBeVisible()
  expect(store.saved.find(s => s.method === 'POST')).toMatchObject({ path: '/apps/development/agency/api/agency/employee', body: { name: 'Katherine' } })
  expect(store.reads.filter(r => r.item === 'employee').at(-1)?.values?.$record).toBe('e3')
  // The page has no address value to take it: it stays where it is.
  await expect(page).toHaveURL(/\/Employees$/)

  // Saved again, it's edited: the record it made, not a new one.
  await name.fill('Katherine Johnson')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Selected: Katherine Johnson')).toBeVisible()
  expect(store.saved.at(-1)).toMatchObject({ method: 'PUT', path: '/apps/development/agency/api/agency/employee/e3', body: { name: 'Katherine Johnson' } })
  // And again: its version moved with the last save.
  await name.fill('Katherine G. Johnson')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Selected: Katherine G. Johnson')).toBeVisible()
  expect(store.versions.e3).toBe(3)
})

test('A form doesn\'t save over someone else\'s change; Reset loads it, and then it saves', async ({ page }) => {
  const store = await serve(page)
  await page.goto('/projects/p1/app/development/Employees')
  await page.locator('.page-table').getByRole('cell', { name: 'Ada', exact: true }).click()
  const name = page.getByRole('textbox', { name: 'Name' })
  await expect(name).toHaveValue('Ada')
  // The form has read the version it started from.
  await expect.poll(() => store.fetched.includes('e1')).toBe(true)

  // Someone else saves Ada meanwhile.
  store.employees[0]!.Name = 'Ada King'
  store.versions.e1!++
  await name.fill('Ada Lovelace')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Someone else changed this record since it was loaded.')).toBeVisible()
  expect(store.saved).toHaveLength(0)

  // Reset reads it again: their change is shown, and a save starts from it.
  await page.getByRole('button', { name: 'Reset' }).click()
  await expect(name).toHaveValue('Ada King')
  await expect(page.getByText('Someone else changed')).toHaveCount(0)
  await name.fill('Ada King, Countess of Lovelace')
  await page.getByRole('button', { name: 'Submit' }).click()
  await expect(page.getByText('Selected: Ada King, Countess of Lovelace')).toBeVisible()
  expect(store.saved).toEqual([expect.objectContaining({ method: 'PUT', body: expect.objectContaining({ name: 'Ada King, Countess of Lovelace' }) })])
})
