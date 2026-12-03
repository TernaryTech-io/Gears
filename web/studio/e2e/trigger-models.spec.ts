import { expect, test, type Page, type Route } from '@playwright/test'

// Trigger-Models-Plan step 5: a Manual trigger picks its model from a grouped list (Models, External
// Data Sources, File Types, Shapes); its window shows what it sends in that model's shape, and
// Generate test data fills its Starting values, which are the flow's test data: an unsaved change,
// saved with it, and where the Run dialog starts. A small fake Gears server answers here.

const at = '2026-11-29T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const project = { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at }
const field = (name: string, label: string, extra: Record<string, unknown> = {}) => ({ name, type: 'text', label, description: null, required: false, ...extra })
const nodeTypes = [
  { key: 'ManualTrigger', name: 'Manual', category: 'Triggers', description: 'Starts a run by hand.', gather: 'Item', changesShape: false, outputs: ['Success'],
    settings: [field('model', 'Model', { picks: 'anyModel' })], assembly: null, kind: 'Trigger', standard: true },
  { key: 'ExplorerActionTrigger', name: 'Explorer action', category: 'Triggers', description: 'Starts a run from the File Explorer.', gather: 'Item', changesShape: false,
    outputs: ['Success'], assembly: null, kind: 'Trigger', standard: true,
    settings: [
      { ...field('takes', 'Takes'), type: 'choice', options: ['files', 'folders'], default: 'files' },
      field('fileType', 'File type', { picks: 'fileType', when: { setting: 'takes', values: ['files'] } })
    ] },
  { key: 'PageActionTrigger', name: 'Page action', category: 'Triggers', description: 'Starts a run from a page.', gather: 'Item', changesShape: false, outputs: ['Success'],
    settings: [field('model', 'Model', { picks: 'anyModel' }), { ...field('runs', 'Runs'), type: 'choice', options: ['oncePerRow', 'onceForAllRows'], default: 'oncePerRow' }],
    assembly: null, kind: 'Trigger', standard: true },
  { key: 'SetValues', name: 'Set values', category: 'Transform & Map', description: 'Sets values.', gather: 'Item', changesShape: true, outputs: ['Success', 'Failure'],
    settings: [{ ...field('values', 'Values', { picks: 'assignments' }), type: 'json' }], assembly: null, kind: 'Transform', standard: true }
]
const workflow = {
  name: 'greet', description: null, stages: [], connections: [{ from: 'start', output: 'Success', to: 'set' }],
  nodes: [
    { id: 'start', type: 'ManualTrigger', name: 'Start', worker: 'default', settings: {}, retry: { attempts: 1, delaySeconds: 5, whenQuiet: false }, position: { x: 40, y: 40 } },
    { id: 'set', type: 'SetValues', name: 'Greet', worker: 'default', settings: {}, retry: { attempts: 1, delaySeconds: 5, whenQuiet: false }, position: { x: 320, y: 40 } }
  ]
}
const review = {
  name: 'review', description: null, stages: [], connections: [],
  nodes: [{ id: 'picked', type: 'ExplorerActionTrigger', name: 'Picked', worker: 'default', settings: { takes: 'files' }, retry: { attempts: 1, delaySeconds: 5, whenQuiet: false }, position: { x: 40, y: 40 } }]
}
const retry = { attempts: 1, delaySeconds: 5, whenQuiet: false }
// Two triggers into one step: Manual with no test data, and a Page action with its rows.
const mail = {
  name: 'mail', description: null, stages: [],
  connections: [{ from: 'start', output: 'Success', to: 'set' }, { from: 'page', output: 'Success', to: 'set' }],
  nodes: [
    { id: 'start', type: 'ManualTrigger', name: 'Start', worker: 'default', settings: {}, retry, position: { x: 40, y: 40 } },
    { id: 'page', type: 'PageActionTrigger', name: 'From a page', worker: 'default', settings: { model: 'Customer' }, retry, position: { x: 40, y: 240 },
      testData: { rows: [{ Name: 'Felix Nguyen' }] } },
    { id: 'set', type: 'SetValues', name: 'Greet', worker: 'default', settings: {}, retry, position: { x: 320, y: 140 } }
  ]
}
const customer = (n: number) => ({ Id: `${n}`.padStart(32, '0'), Name: `Ada ${n}`, Email: `ada${n}@example.com` })

async function serve(page: Page) {
  const asked: { count?: number; seed?: number; settings?: Record<string, unknown> }[] = []
  const saved: unknown[] = []
  const steps: { node: string; inputs: { values: Record<string, unknown> }[] }[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, project)
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/app-builder') return json(route, { hasApplication: true })
    // What record() completes in a {{ }} field (Related-Records-Plan step 6).
    if (path === '/api/projects/p1/page-builder/data')
      return json(route, { sources: [{ name: null, label: 'Project Database', kind: 'Database', models: [
        { name: 'Customer', fields: [{ name: 'Id', type: 'Key', nullable: false, operators: [] }, { name: 'Email', type: 'Text', nullable: true, operators: [] }] }
      ] }], queries: [] })
    if (path === '/api/projects/p1/model')
      return json(route, { document: { interface: 'IShop', models: [
        { name: 'Statement', shape: true, properties: [] }, { name: 'Invoice', fileType: true, properties: [] },
        { name: 'CustomerRow', source: 'Customer List', properties: [] }, { name: 'Customer', properties: [] }
      ] }, provider: 'SqlLite', canEdit: true, build: { builtCommit: 'abc', saves: 0, since: null, changes: [], needsConfirmation: false } })
    if (path === '/api/projects/p1/nodes') return json(route, { commit: 'abc', described: true, since: null, builtAt: null, nodeTypes, pipelines: [], unreadable: [], packages: [] })
    if (path === '/api/projects/p1/workflows')
      return json(route, { commit: 'abc', pipelines: [{ name: 'greet', description: null, nodes: 2, connections: 1, workers: [] }, { name: 'review', description: null, nodes: 1, connections: 0, workers: [] },
        { name: 'mail', description: null, nodes: 3, connections: 2, workers: [] }], unreadable: [] })
    if (path === '/api/projects/p1/workflows/greet' && request.method() === 'GET') return json(route, { commit: 'abc', pipeline: workflow, issues: [] })
    if (path === '/api/projects/p1/workflows/mail' && request.method() === 'GET') return json(route, { commit: 'abc', pipeline: mail, issues: [] })
    if (path === '/api/projects/p1/pipelines/step') {
      const body = request.postDataJSON() as { node: string; inputs: { values: Record<string, unknown> }[] }
      steps.push(body)
      const inputs = body.inputs.length ? body.inputs : [{ values: {} }]
      return json(route, {
        outcomes: inputs.map((_, i) => ({ input: i, outcome: 'Success', output: 'Success', message: null })),
        items: inputs.map((s, i) => ({ input: i, output: 'Success', state: { values: body.node === 'set' ? { ...s.values, greeted: true } : s.values, fields: body.node === 'set' ? { greeted: { status: 'ok' } } : {} }, source: null, emitted: false })),
        total: inputs.length, writes: [], log: [], milliseconds: 3
      })
    }
    if (path === '/api/projects/p1/workflows/review' && request.method() === 'GET') return json(route, { commit: 'abc', pipeline: review, issues: [] })
    if (path === '/api/projects/p1/workflows/greet' && request.method() === 'PUT') {
      const body = request.postDataJSON() as { workflow: unknown }
      saved.push(body.workflow)
      return json(route, { commit: 'def', pipeline: body.workflow, issues: [] })
    }
    if (path.endsWith('/check')) return json(route, [])
    if (path === '/api/projects/p1/converters') return json(route, { commit: 'abc', converters: [], uses: [] })
    if (path === '/api/projects/p1/environments/development/storages') return json(route, { commit: 'abc', kinds: [], storages: [] })
    if (path.startsWith('/api/projects/p1/automation-groups/')) return json(route, { groups: [] })
    if (path === '/api/projects/p1/automation/trigger-items') {
      const body = request.postDataJSON() as { type: string; count?: number; seed?: number; settings: Record<string, unknown> }
      asked.push(body)
      if (body.type === 'ExplorerActionTrigger') {
        const file = { id: 'f1', name: 'Invoice 1.pdf', fileType: body.settings.fileType ?? null, ...(body.settings.fileType ? { fields: { Vendor: 'Contoso Ltd', Total: 12.5 } } : {}) }
        return json(route, { model: body.settings.fileType ?? null, sends: { file }, items: [{ file }], note: null })
      }
      if (!body.settings.model) return json(route, { model: null, sends: null, items: [], note: 'Choose its model to see what it sends and make test data.' })
      const items = Array.from({ length: body.count ?? 1 }, (_, i) => customer(i + 1))
      return json(route, { model: 'Customer', sends: items[0], items, note: null })
    }
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  return { asked, saved, steps }
}

test('A Manual trigger picks its model, shows what it sends, and generates test data saved with the flow', async ({ page }) => {
  const { asked, saved } = await serve(page)
  await page.goto('/projects/p1/workflows')
  await page.getByRole('button', { name: 'greet', exact: true }).click()
  await page.getByText('Start', { exact: true }).first().dblclick()
  const dialog = page.getByRole('dialog')

  // No model yet: why there's nothing to show.
  await expect(dialog.getByTestId('trigger-note')).toHaveText('Choose its model to see what it sends and make test data.')

  // The model picker, grouped.
  const model = dialog.getByRole('combobox', { name: 'Model' })
  await expect(model.locator('optgroup')).toHaveCount(4)
  expect(await model.locator('optgroup').evaluateAll(groups => groups.map(g => (g as HTMLOptGroupElement).label)))
    .toEqual(['Models', 'External Data Sources', 'File Types', 'Shapes'])
  await model.selectOption({ label: 'Customer' })

  // What it sends, in Customer's shape.
  await expect(dialog.getByText('What it sends', { exact: true })).toBeVisible()
  await expect(dialog.getByRole('cell', { name: 'Email', exact: true })).toBeVisible()

  // Generate: three records, as the flow's test data, an unsaved change.
  await dialog.getByLabel('How many records').fill('3')
  await dialog.getByRole('button', { name: 'Generate test data' }).click()
  const values = dialog.getByLabel('Starting values (JSON)')
  await expect(values).toHaveValue(/ada3@example\.com/)
  expect(asked.at(-1)).toMatchObject({ count: 3, seed: 1, settings: { model: 'Customer' } })
  // Again: it asks before replacing, with a new seed.
  page.once('dialog', d => d.accept())
  await dialog.getByRole('button', { name: 'Generate test data' }).click()
  await expect.poll(() => asked.at(-1)?.seed).toBe(2)

  await page.keyboard.press('Escape')
  await expect(page.getByText('Unsaved changes')).toBeVisible()

  // Saved with the flow, as its test data.
  await page.getByRole('button', { name: 'Save' }).first().click()
  await expect.poll(() => saved.length).toBe(1)
  const start = (saved[0] as typeof workflow & { nodes: { id: string; settings: Record<string, unknown>; testData?: unknown }[] }).nodes.find(n => n.id === 'start')!
  expect(start.settings).toEqual({ model: 'Customer' })
  expect((start.testData as unknown[]).length).toBe(3)
  await expect(page.getByText('Unsaved changes')).toHaveCount(0)

  // The Run dialog starts from its first record.
  await page.getByRole('button', { name: 'Run', exact: true }).first().click()
  await expect(page.getByRole('dialog').getByLabel('Starting values (JSON)')).toHaveValue(/ada1@example\.com/)
})

test('An Explorer action takes files or folders, and one file type whose fields its item holds', async ({ page }) => {
  const { asked } = await serve(page)
  await page.goto('/projects/p1/workflows')
  await page.getByRole('button', { name: 'review', exact: true }).click()
  await page.getByText('Picked', { exact: true }).first().dblclick()
  const dialog = page.getByRole('dialog')

  // Files or folders, not either; file types only.
  const takes = dialog.getByRole('combobox', { name: 'Takes' })
  await expect(takes).toBeVisible()
  expect(await takes.locator('option').allInnerTexts()).toEqual(expect.arrayContaining([expect.stringMatching(/files/i), expect.stringMatching(/folders/i)]))
  expect(await takes.locator('option').count()).toBe(2)
  const type = dialog.getByRole('combobox', { name: 'File type' })
  expect(await type.locator('option').allInnerTexts()).toEqual(['None', 'Invoice'])

  // A type picked: what it sends holds the type's fields.
  await type.selectOption({ label: 'Invoice' })
  await expect.poll(() => asked.at(-1)?.settings).toEqual({ takes: 'files', fileType: 'Invoice' })
  await expect(dialog.getByRole('cell', { name: 'file.fields.Vendor', exact: true })).toBeVisible()

  // Folders: no file type to pick.
  await takes.selectOption({ index: 1 })
  await expect(dialog.getByRole('combobox', { name: 'File type' })).toHaveCount(0)
})

test('With two triggers into a step, Execute step runs over the source shown, and the JSON is the values', async ({ page }) => {
  const { steps } = await serve(page)
  await page.goto('/projects/p1/workflows')
  await page.getByRole('button', { name: 'mail', exact: true }).click()
  await page.getByText('Greet', { exact: true }).first().dblclick()
  const dialog = page.getByRole('dialog')

  // The Page action's rows: picked as the source, then executed alone.
  await dialog.getByRole('combobox', { name: 'From' }).selectOption({ label: 'From a page · Success' })
  await dialog.getByRole('button', { name: 'Execute step' }).click()
  await expect.poll(() => steps.find(s => s.node === 'set')?.inputs.length).toBe(1)
  expect(steps.find(s => s.node === 'set')!.inputs[0].values).toEqual({ rows: [{ Name: 'Felix Nguyen' }] })

  // The output as JSON: the values, as {{ }} reads them, without the item's wrapper.
  const output = dialog.getByRole('region', { name: 'Output' })
  await output.getByRole('tab', { name: 'JSON' }).click()
  const shown = JSON.parse(await output.locator('pre').innerText())
  expect(shown).toEqual([{ rows: [{ Name: 'Felix Nguyen' }], greeted: true }])

  // The Page action runs once per row, or once for all rows.
  await page.keyboard.press('Escape')
  await page.getByText('From a page', { exact: true }).first().dblclick()
  const runs = page.getByRole('dialog').getByRole('combobox', { name: 'Runs' })
  await expect(runs).toBeVisible()
  expect(await runs.locator('option').allInnerTexts()).toEqual(['Once per row', 'Once for all rows'])
})

test('A {{ }} field completes the input\'s names, shows its value, and inserts a field', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/workflows')
  await page.getByRole('button', { name: 'mail', exact: true }).click()
  await page.getByText('Greet', { exact: true }).first().dblclick()
  const dialog = page.getByRole('dialog')
  // The Page action's test data is the input, before anything is executed.
  await dialog.getByRole('combobox', { name: 'From' }).selectOption({ label: 'From a page · Success' })
  await dialog.getByRole('button', { name: 'Add a value' }).click()
  const value = dialog.getByRole('combobox', { name: 'Value 1 value' })

  // {{ closes itself; the names are the input's, a list's first item too.
  await value.click()
  await value.pressSequentially('{{')
  await expect(value).toHaveValue('{{  }}')
  await value.pressSequentially('ro')
  const menu = dialog.locator('.flow-expression-menu')
  await expect(menu.getByRole('option').first()).toContainText('rows')
  await menu.getByRole('option', { name: /rows\[0\]/ }).click()
  await value.pressSequentially('.')
  await expect(menu.getByRole('option', { name: /Name/ })).toBeVisible()
  await value.press('Enter')
  await expect(value).toHaveValue('{{ rows[0].Name }}')

  // Its value on the first item; a name the input hasn't, said so.
  const result = dialog.getByTestId('expression-result').first()
  await expect(result).toContainText('"Felix Nguyen"')
  await value.fill('{{ values.rows[0].Name }}')
  await expect(result).toContainText('The input has no value named values: it has rows')

  // record(): the project's models in its quotes, then after the call the model's fields.
  await value.fill('')
  await value.pressSequentially("{{record('Cu")
  await expect(menu.getByRole('option', { name: /Customer/ })).toBeVisible()
  await value.press('Enter')
  await value.pressSequentially("', rows[0].CustomerId).Em")
  await expect(menu.getByRole('option', { name: /Email/ })).toBeVisible()
  await value.press('Enter')
  await expect(value).toHaveValue("{{ record('Customer', rows[0].CustomerId).Email }}")
  // Worked out here, it reads no records: null until it runs.
  await expect(result).toContainText('null')

  // Insert field puts {{ path }} in.
  await value.fill('Hello ')
  await dialog.getByRole('button', { name: 'Insert field' }).first().click()
  await page.getByRole('menuitem', { name: /rows\[0\]\.Name/ }).click()
  await expect(value).toHaveValue('Hello {{ rows[0].Name }}')
  await expect(result).toContainText('"Hello Felix Nguyen"')
  await dialog.screenshot({ path: test.info().outputPath('expression.png') })
})

test('Expand opens a workflow {{ }} field in a dialog over the step\'s, with its completion', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/workflows')
  await page.getByRole('button', { name: 'mail', exact: true }).click()
  await page.getByText('Greet', { exact: true }).first().dblclick()
  const step = page.getByRole('dialog').first()
  await step.getByRole('combobox', { name: 'From' }).selectOption({ label: 'From a page · Success' })
  await step.getByRole('button', { name: 'Add a value' }).click()
  const value = step.getByRole('combobox', { name: 'Value 1 value' })

  await step.getByRole('button', { name: 'Expand Value 1 value' }).click()
  const dialog = page.getByRole('dialog', { name: 'Value 1 value' })
  const large = dialog.getByRole('combobox', { name: 'Value 1 value' })
  await expect(large).toBeFocused()
  await large.pressSequentially('Hello {{ro')
  await dialog.locator('.flow-expression-menu').getByRole('option', { name: /rows\[0\]/ }).click()
  await large.pressSequentially('.Na')
  await large.press('Enter')
  await expect(large).toHaveValue('Hello {{ rows[0].Name }}')
  await expect(dialog.getByTestId('expression-result')).toContainText('"Hello Felix Nguyen"')
  // Escape closes the suggestions only; Ctrl+Enter is Done, back to the step with the value.
  await large.pressSequentially(' {{ro')
  await large.press('Escape')
  await expect(dialog).toBeVisible()
  await large.fill('Hello {{ rows[0].Name }}')
  await large.press('Control+Enter')
  await expect(dialog).toBeHidden()
  await expect(step).toBeVisible()
  await expect(value).toHaveValue('Hello {{ rows[0].Name }}')
})
