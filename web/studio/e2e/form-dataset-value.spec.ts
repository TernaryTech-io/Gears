import { readFileSync } from 'node:fs'
import { expect, test, type Route } from '@playwright/test'

// A form's relation field given by a dataset's data value (a hidden Status input defaulting to
// "in_review", as a page the AI made has it) saves the value's record key: the app takes keys only.
// The choices carry each value's data value, so it's matched even where its name differs ("In review").
// A small fake Gears server, and the app's API behind it, answer here.

const at = '2026-12-12T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const property = (name: string, type = 'String', required = false) => ({ name, originalName: null, type, array: false, textFormat: null, nullable: !required, required })
const models = [{
  name: 'Task', route: 'api/agency/task', display: 'Summary', properties: [property('Id'), property('Summary', 'String', true), property('StatusId')],
  relations: [{ name: 'Status', kind: 'HasOne', target: 'TaskStatus', inverseProperty: null, foreignKey: 'StatusId', inverseKey: null }]
}]
const tasksPage = {
  name: 'Tasks',
  data: [{ id: 'd-task', name: 'task', kind: 'record', source: null, model: 'Task', query: null }],
  components: [{
    id: 'f', type: 'form', name: 'taskForm', layout: { x: 0, y: 0, w: 12, h: 30 }, props: { mode: 'create', submitLabel: 'Add task', data: { item: 'task', pageSize: 0 } },
    slots: {
      body: [
        { id: 'i', type: 'textInput', name: 'summaryInput', layout: { x: 0, y: 0, w: 12, h: 9 }, props: { field: 'Summary', label: 'Summary' } },
        { id: 's', type: 'select', name: 'statusInput', layout: { x: 0, y: 9, w: 12, h: 9 }, props: { field: 'StatusId', label: 'Status', value: 'in_review', hidden: true } }
      ]
    }
  }]
}

test('A form saves a relation field given by a dataset\'s data value as its record\'s key', async ({ page }) => {
  const saved: Record<string, unknown>[] = []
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
        environment: 'development', commit: 'abc', role: 'Owner', models, pages: [tasksPage], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null, navigation: { menu: [{ name: 'Tasks', children: [] }], hidden: [], access: {}, files: null } }
      })
    if (path === '/api/projects/p1/environments/development/page-data/choices')
      return json(route, { choices: [{ key: 'k1', name: 'Done', value: 'done' }, { key: 'k2', name: 'In review', value: 'in_review' }, { key: 'k3', name: 'Open', value: 'open' }], more: false })
    if (path === '/api/projects/p1/environments/development/page-data') return json(route, { columns: [], rows: [], total: 0 })
    if (path === '/apps/development/agency/api/agency/task' && request.method() === 'POST') {
      const body = request.postDataJSON() as Record<string, unknown>
      saved.push(body)
      return json(route, { ...body, id: 't9' })
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/app/development/Tasks')

  await page.getByRole('textbox', { name: 'Summary' }).fill('Check the copy')
  await page.getByRole('button', { name: 'Add task' }).click()
  await expect.poll(() => saved.length).toBe(1)
  expect(saved[0]).toMatchObject({ summary: 'Check the copy', statusId: 'k2' })
})
