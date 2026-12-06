import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The page's data items in the Page Builder (Page-Data-Plan Phase 3): the setup modal makes a
// Record item reading the page's address value, with its related items as child items (a has-one
// a Record child, a has-many a Model child), listed under it; a table chooses only from the kinds
// it takes; and the page saves in format 4. A small fake Gears server answers here.

const at = '2026-12-05T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const field = (name: string, type = 'Text') => ({ name, type, nullable: true, operators: ['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty'] })
const schema = {
  sources: [{
    name: null, label: 'Project Database', kind: 'Database', writable: true,
    models: [
      {
        name: 'Project', fields: [field('Id', 'Key'), field('Title'), field('ClientId', 'Key')],
        related: [
          { name: 'Client', target: 'Client', many: false, key: 'ClientId', targetKey: 'Id' },
          { name: 'Task.Project', target: 'Task', many: true, key: 'Id', targetKey: 'ProjectId' }
        ]
      },
      { name: 'Client', fields: [field('Id', 'Key'), field('Name')], related: [{ name: 'Project.Client', target: 'Project', many: true, key: 'Id', targetKey: 'ClientId' }] },
      { name: 'Task', fields: [field('Id', 'Key'), field('Summary'), field('ProjectId', 'Key')], related: [{ name: 'Project', target: 'Project', many: false, key: 'ProjectId', targetKey: 'Id' }] }
    ]
  }],
  queries: []
}
const projectPage = {
  name: 'Project', props: { title: 'Project' }, data: [],
  components: [
    { id: 't', type: 'table', name: 'taskTable', layout: { x: 0, y: 0, w: 12, h: 20 }, props: {} },
    { id: 'f', type: 'form', name: 'projectForm', layout: { x: 0, y: 20, w: 12, h: 20 }, props: {} }
  ]
}

async function serve(page: Page, saved: unknown[], shown: object = projectPage) {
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
    if (path === '/api/projects/p1/modules') return json(route, { commit: 'abc', modules: [], issues: [] })
    if (path === '/api/projects/p1/footer') return json(route, { commit: 'abc', footer: null, issues: [] })
    if (path === '/api/projects/p1/app-builder')
      return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation: { menu: [], hidden: [], access: {} }, logo: false, frameDomains: null })
    if (path.endsWith('/page-data')) return json(route, { columns: [], rows: [], total: 0 })
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
}

test('A Record item brings its related items, and each component chooses the kinds it takes', async ({ page }) => {
  const saved: unknown[] = []
  await serve(page, saved)
  await page.goto('/projects/p1/pages?page=Project')
  await expect(page.getByRole('combobox', { name: 'Title' }).first()).toBeVisible()

  // The page's Data: a new Record item on Project, with its client and its tasks.
  await page.getByRole('tab', { name: 'Data' }).click()
  await page.getByRole('button', { name: 'Add a data item' }).click()
  const dialog = page.getByRole('dialog', { name: 'New data item' })
  await dialog.getByRole('tab', { name: /Record/ }).click()
  await dialog.getByRole('combobox', { name: 'Model' }).selectOption({ label: 'Project' })
  await expect(dialog.getByRole('textbox', { name: 'Data item name' })).toHaveValue('project')
  await expect(dialog.getByRole('combobox', { name: 'Record id' })).toHaveValue('{{ page.params.id }}')
  await expect(dialog).toContainText('projectClient')
  await expect(dialog).toContainText('projectTasks')
  await dialog.getByRole('checkbox', { name: 'Client' }).check()
  await dialog.getByRole('checkbox', { name: 'Task.Project' }).check()
  await dialog.getByRole('button', { name: 'Add' }).click()
  await expect(dialog).toBeHidden()

  // Listed with their kinds, the children under their parent.
  for (const [name, what] of [['project', 'Record · Project'], ['projectClient', 'Record · through Client'], ['projectTasks', 'Model · through Task.Project']])
    await expect(page.getByRole('button', { name: `Edit ${name}`, exact: true })).toContainText(what)

  // A table takes a Model or Query item: the child Model item, not the Record items.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('taskTable', { exact: true }).click()
  await page.getByRole('tab', { name: 'Data' }).click()
  const tableData = page.getByRole('combobox', { name: 'Data item' })
  await expect(tableData.locator('option')).toContainText(['projectTasks'])
  await expect(tableData.locator('option', { hasText: /^project$/ })).toHaveCount(0)
  await tableData.selectOption({ label: 'projectTasks' })

  // A form takes a Record item.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('projectForm', { exact: true }).click()
  await page.getByRole('tab', { name: 'Data' }).click()
  const formData = page.getByRole('combobox', { name: 'Data item' })
  await expect(formData.locator('option', { hasText: 'projectTasks' })).toHaveCount(0)
  await formData.selectOption({ label: 'project' })

  // Saved in format 4: the address value, the items and the bindings.
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(1)
  const page4 = saved[0] as { params: { name: string }[]; data: Record<string, unknown>[]; components: { name: string; props: { data?: { item: string } } }[] }
  expect(page4.params.map(p => p.name)).toEqual(['id'])
  const [project, client, tasks] = page4.data
  expect(project).toMatchObject({ name: 'project', kind: 'record', model: 'Project', recordId: '{{ page.params.id }}' })
  expect(client).toMatchObject({ name: 'projectClient', kind: 'record', model: 'Client', parent: project!.id, relation: 'Client' })
  expect(tasks).toMatchObject({ name: 'projectTasks', kind: 'model', model: 'Task', parent: project!.id, relation: 'Task.Project' })
  expect(page4.data).toHaveLength(3)
  expect(page4.components.find(c => c.name === 'taskTable')?.props.data?.item).toBe('projectTasks')
  expect(page4.components.find(c => c.name === 'projectForm')?.props.data?.item).toBe('project')
})

test('Taking away a related item that a component reads asks first', async ({ page }) => {
  await serve(page, [])
  await page.goto('/projects/p1/pages?page=Project')
  await expect(page.getByRole('combobox', { name: 'Title' }).first()).toBeVisible()
  await page.getByRole('tab', { name: 'Data' }).click()
  await page.getByRole('button', { name: 'Add a data item' }).click()
  const adding = page.getByRole('dialog', { name: 'New data item' })
  await adding.getByRole('tab', { name: /Record/ }).click()
  await adding.getByRole('combobox', { name: 'Model' }).selectOption({ label: 'Project' })
  await adding.getByRole('checkbox', { name: 'Task.Project' }).check()
  await adding.getByRole('button', { name: 'Add' }).click()

  // The table reads the tasks.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('taskTable', { exact: true }).click()
  await page.getByRole('tab', { name: 'Data' }).click()
  await page.getByRole('combobox', { name: 'Data item' }).selectOption({ label: 'projectTasks' })

  // The child's own setup says what it reads through.
  await page.getByRole('button', { name: 'Edit projectTasks' }).click()
  const childDialog = page.getByRole('dialog', { name: 'Data item projectTasks' })
  await expect(childDialog).toContainText('project.Task.Project')
  await childDialog.getByRole('button', { name: 'Cancel' }).click()

  // The page's own Data again: the outline's root is the page.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline-root').click()
  await page.getByRole('tab', { name: 'Data' }).click()
  // Unticking it on the project: kept when the question is turned down, gone when it's taken.
  await page.getByRole('button', { name: 'Edit project', exact: true }).click()
  const editing = page.getByRole('dialog', { name: 'Data item project' })
  await editing.getByRole('checkbox', { name: 'Task.Project' }).uncheck()
  await expect(editing).toContainText('Saving removes projectTasks.')
  const questions: string[] = []
  page.once('dialog', d => { questions.push(d.message()); void d.dismiss() })
  await editing.getByRole('button', { name: 'Save' }).click()
  await expect.poll(() => questions.length).toBe(1)
  expect(questions[0]).toContain('projectTasks is read by taskTable.')
  await expect(editing).toBeVisible()
  page.once('dialog', d => void d.accept())
  await editing.getByRole('button', { name: 'Save' }).click()
  await expect(editing).toBeHidden()
  await expect(page.getByRole('button', { name: 'Edit projectTasks' })).toHaveCount(0)
})

test('A container\'s filters are on a model, and say which components inside they reach', async ({ page }) => {
  const saved: unknown[] = []
  await serve(page, saved, {
    name: 'Project', props: { title: 'Project' },
    data: [{ id: 'd-tasks', name: 'tasks', kind: 'model', source: null, model: 'Task', query: null }],
    components: [{
      id: 'ct', type: 'container', name: 'board', layout: { x: 0, y: 0, w: 12, h: 30 }, props: { title: 'Board' },
      slots: { body: [{ id: 't', type: 'table', name: 'taskTable', layout: { x: 0, y: 0, w: 12, h: 20 }, props: { data: { item: 'tasks', pageSize: 25 } } }] }
    }]
  })
  await page.goto('/projects/p1/pages?page=Project')
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('board', { exact: true }).click()
  await page.getByRole('tab', { name: 'Data' }).click()
  // A new filter starts on the model the page's Model item reads.
  await page.getByRole('button', { name: 'Add a filter' }).click()
  await expect(page.getByRole('combobox', { name: 'Filter 1 model' }).locator('option:checked')).toHaveText('Task')
  await expect(page.getByText('Filters taskTable.')).toBeVisible()
  // On another model, it reaches nothing inside.
  await page.getByRole('combobox', { name: 'Filter 1 model' }).selectOption({ label: 'Project' })
  await expect(page.getByText('Nothing inside reads Project rows yet.')).toBeVisible()
  await page.getByRole('combobox', { name: 'Filter 1 model' }).selectOption({ label: 'Task' })

  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(1)
  const board = (saved[0] as { components: { props: { filters?: unknown[] } }[] }).components[0]!
  expect(board.props.filters).toEqual([expect.objectContaining({ model: 'Task', field: 'Id', operator: 'Equals' })])
})
