import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The expression field's suggestions: as {{ }} is typed, it offers what can be read: a Record item's
// state and record fields, a Model item's state, a form's values and record, a module's components
// (and theirs), user, and the date functions; and the has-one relations a Model item includes,
// then their fields (Page-Data-Plan step 3.6). A small fake Gears server answers here, with a
// Project page in the Page Builder.

const at = '2026-11-20T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const field = (name: string, type = 'Text') => ({ name, type, nullable: true, operators: ['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty'] })
const schema = {
  sources: [{
    name: null, label: 'Project Database', kind: 'Database', writable: true,
    models: [
      { name: 'Project', fields: [field('Id', 'Key'), field('Name'), field('Status')], related: [{ name: 'Task.Project', target: 'Task', many: true, key: 'Id', targetKey: 'ProjectId' }] },
      { name: 'Task', fields: [field('Id', 'Key'), field('Title'), field('ProjectId', 'Key')], related: [{ name: 'Project', target: 'Project', many: false, key: 'ProjectId', targetKey: 'Id' }] }
    ]
  }],
  queries: []
}
const projectPage = {
  name: 'Project', params: [{ name: 'id', type: 'text' }],
  data: [
    { id: 'd-project', name: 'project', kind: 'record', source: null, model: 'Project', query: null, recordId: '{{ page.params.id }}' },
    { id: 'd-tasks', name: 'projectTasks', kind: 'model', source: null, model: 'Task', query: null, parent: 'd-project', relation: 'Task.Project' }
  ],
  components: [
    { id: 'f', type: 'form', name: 'projectForm', layout: { x: 0, y: 0, w: 6, h: 20 }, props: { data: { item: 'project', pageSize: 0 } } },
    { id: 'm', type: 'module', name: 'summary1', layout: { x: 6, y: 0, w: 6, h: 20 }, props: { module: 'Summary' } }
  ]
}
const summary = {
  name: 'Summary', width: 6, height: 20,
  data: [{ id: 'd-t', name: 'items', kind: 'model', source: null, model: 'Task', query: null, include: ['Project'] }],
  components: [{ id: 't', type: 'table', name: 'taskTable', layout: { x: 0, y: 0, w: 6, h: 20 }, props: { data: { item: 'items', pageSize: 10 } } }]
}

async function serve(page: Page) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/page-builder/data') return json(route, schema)
    if (path === '/api/projects/p1/pages') return json(route, { commit: 'abc', pages: [projectPage], issues: [] })
    if (path === '/api/projects/p1/pages/Project') return json(route, { commit: 'abc', page: projectPage })
    if (path === '/api/projects/p1/modules') return json(route, { commit: 'abc', modules: [summary], issues: [] })
    if (path === '/api/projects/p1/footer') return json(route, { commit: 'abc', footer: null, issues: [] })
    if (path === '/api/projects/p1/app-builder')
      return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation: { menu: [], hidden: [], access: {} }, logo: false, frameDomains: null })
    if (path.endsWith('/page-data')) return json(route, { columns: [], rows: [], total: 0 })
    return json(route, route.request().method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
}

/** Types into an expression field, and gives the suggestions it offers. */
async function offered(page: Page, input: ReturnType<Page['getByRole']>, text: string): Promise<string[]> {
  await input.click()
  await input.fill('')
  await input.pressSequentially(text)
  const menu = page.getByRole('listbox')
  await expect(menu).toBeVisible()
  return (await menu.getByRole('option').locator('span.font-monospace').allTextContents()).map(s => s.trim())
}

test('The expression field suggests records, forms, modules and dates', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/pages')
  // The page's own settings: its Title takes expressions.
  const title = page.getByRole('combobox', { name: 'Title' }).first()
  await expect(title).toBeVisible()

  // A Record item's state and its record's fields; a Model item's state.
  expect(await offered(page, title, '{{ project.')).toEqual(expect.arrayContaining(['record', 'found', 'loading']))
  expect(await offered(page, title, '{{ project.')).not.toContain('total')
  expect(await offered(page, title, '{{ project.record.')).toEqual(expect.arrayContaining(['Id', 'Name', 'Status']))
  expect(await offered(page, title, '{{ projectTasks.')).toEqual(expect.arrayContaining(['total', 'loading']))
  expect(await offered(page, title, '{{ projectTasks.')).not.toContain('record')
  // There's no page.record any more.
  expect(await offered(page, title, '{{ page.')).toEqual(['params'])
  // A form's values and record: its item's fields.
  expect(await offered(page, title, '{{ projectForm.values.')).toEqual(expect.arrayContaining(['Name', 'Status']))
  expect(await offered(page, title, '{{ projectForm.record.')).toEqual(expect.arrayContaining(['Name']))
  // A module's components, and theirs.
  expect(await offered(page, title, '{{ summary1.')).toEqual(expect.arrayContaining(['hidden', 'taskTable']))
  expect(await offered(page, title, '{{ summary1.taskTable.')).toEqual(expect.arrayContaining(['selectedRow', 'rows']))
  expect(await offered(page, title, '{{ summary1.taskTable.selectedRow.')).toEqual(expect.arrayContaining(['Title', 'ProjectId']))
  // What a Model item includes: a has-one's record, and its fields.
  expect(await offered(page, title, '{{ summary1.taskTable.selectedRow.Pro')).toEqual(expect.arrayContaining(['Project', 'ProjectId']))
  expect(await offered(page, title, '{{ summary1.taskTable.selectedRow.Project.')).toEqual(expect.arrayContaining(['Name', 'Status']))
  // record(): a model's name in its quotes, then after the call, the model's fields (Related-Records-Plan step 4).
  expect(await offered(page, title, "{{ record('")).toEqual(expect.arrayContaining(['Project', 'Task']))
  expect(await offered(page, title, "{{ record('Ta")).toEqual(['Task'])
  expect(await offered(page, title, "{{ record('Task', project.record.Id).")).toEqual(expect.arrayContaining(['Title', 'ProjectId']))
  expect(await offered(page, title, "{{ record('Project', record('Task', page.params.id).ProjectId).Na")).toEqual(['Name'])
  expect(await offered(page, title, '{{ rec')).toEqual(expect.arrayContaining(["record('Model', key, 'Data source'?)"]))
  // Gears' names and the date functions.
  expect(await offered(page, title, '{{ tod')).toEqual(expect.arrayContaining(['today']))
  expect(await offered(page, title, '{{ addD')).toEqual(expect.arrayContaining(['addDays(date, days)']))
  expect(await offered(page, title, '{{ user.')).toEqual(expect.arrayContaining(['email', 'groups']))
})

test('Expand opens the expression field in a dialog with room, completing names there', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/pages')
  const title = page.getByRole('combobox', { name: 'Title' }).first()
  await expect(title).toBeVisible()
  await title.fill('Hi')

  await page.getByRole('button', { name: 'Expand Title' }).first().click()
  const dialog = page.getByRole('dialog', { name: 'Title' })
  const large = dialog.getByRole('combobox', { name: 'Title' })
  // The same value, the caret at its end.
  await expect(large).toBeFocused()
  await expect(large).toHaveValue('Hi')
  await large.pressSequentially(' {{project.record.Na')
  await expect(dialog.getByRole('listbox').getByRole('option', { name: /Name/ })).toBeVisible()
  // Escape closes the suggestions, not the dialog.
  await large.press('Escape')
  await expect(dialog.getByRole('listbox')).toBeHidden()
  await expect(dialog).toBeVisible()
  await large.press('Control+Space')
  await large.press('Enter')
  await expect(large).toHaveValue('Hi {{ project.record.Name }}')
  // The field changes as it's typed; a one-line field's Enter is Done.
  await expect(title).toHaveValue('Hi {{ project.record.Name }}')
  await large.press('Enter')
  await expect(dialog).toBeHidden()
  await expect(title).toHaveValue('Hi {{ project.record.Name }}')
})
