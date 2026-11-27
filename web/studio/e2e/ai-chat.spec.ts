import { expect, test, type Route } from '@playwright/test'

// Ask AI in the Model Builder (AI-Studio-Plan step 3): the chat says what it's doing as it goes
// (what Gears refused, and the fix), streams its reply, and its changes are saved as one change,
// after which the Model Builder shows them. It works on what's saved, so unsaved changes come
// first. A small fake Gears server answers here; the turns themselves are the server's (AiTurnsTests).

const at = '2026-11-27T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const field = (name: string) => ({ name, type: 'String', nullable: false, required: true, maxLength: 100 })

test('Ask AI works on the models and saves what it changed as one change', async ({ page }) => {
  let models: unknown[] = [{ name: 'Job', properties: [field('Title')], relations: [] }]
  let turn: Record<string, unknown> | null = null
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Field Desk', slug: 'field-desk', description: null, rootNamespace: 'FieldDesk', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/model')
      return json(route, { document: { interface: 'IFieldDesk', baseCommit: 'abc', models, datasets: [], dataSources: [] }, provider: 'SqlLite', navigations: true, references: true, migrations: true, canEdit: true, build: null })
    if (path === '/api/ai/status') return json(route, { available: true, reason: null, model: 'claude-opus-5-5' })
    if (path === '/api/projects/p1/ai/chat') {
      turn = request.postDataJSON()
      models = [...models, { name: 'Customer', properties: [field('Name')], relations: [] }]
      const events = [
        { type: 'tool', tool: 'save_model', text: 'Job' },
        { type: 'result', saved: false, text: 'Job isn\'t saved. Job.Customer: There\'s no model or dataset named Customer.' },
        { type: 'tool', tool: 'save_model', text: 'Customer' },
        { type: 'result', saved: true, text: 'Added the model Customer.' },
        { type: 'tool', tool: 'save_model', text: 'Job' },
        { type: 'result', saved: true, text: 'Saved the model Job.' },
        { type: 'text', text: 'I added a Customer, ' },
        { type: 'text', text: 'and each Job belongs to one.' },
        { type: 'saved', text: 'AI: Add the model Customer, change the model Job', commit: 'def', changes: ['Add the model Customer', 'Change the model Job'] },
        { type: 'done' }
      ]
      return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: events.map(e => JSON.stringify(e)).join('\n') + '\n' })
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 900 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/model')

  await page.getByRole('button', { name: 'Ask AI' }).click()
  const chat = page.getByRole('dialog', { name: 'Ask AI' })
  await expect(chat.getByText('Say what you\'d like, in your own words.')).toBeVisible()
  await chat.getByRole('textbox', { name: 'Message' }).fill('Jobs belong to customers.')
  await chat.getByRole('button', { name: 'Send' }).click()

  // What it did, as it went: the refusal, then the fix.
  await expect(chat.getByText('There\'s no model or dataset named Customer.')).toBeVisible()
  await expect(chat.getByText('Save the model Customer')).toBeVisible()
  await expect(chat.getByText('I added a Customer, and each Job belongs to one.')).toBeVisible()
  await expect(chat.getByText('AI: Add the model Customer, change the model Job')).toBeVisible()
  expect(turn).toEqual({ place: 'model-builder', history: [], message: 'Jobs belong to customers.', context: 'The Model Builder, with the model Job open.' })

  // Saved: the Model Builder reads the models again.
  await chat.getByRole('button', { name: 'Close' }).click()
  await expect(page.getByText('Customer', { exact: true }).first()).toBeVisible()

  // The next turn carries the chat so far.
  await page.getByRole('button', { name: 'Ask AI' }).click()
  const message = page.getByRole('textbox', { name: 'Message' })
  await message.fill('Thanks.')
  await message.press('Enter')
  await expect.poll(() => (turn?.history as unknown[] | undefined)?.length).toBe(2)
  expect((turn!.history as { role: string }[]).map(m => m.role)).toEqual(['user', 'assistant'])
})

test('The Model Builder shows the sample data, and loads it on asking', async ({ page }) => {
  let loaded = false
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Field Desk', slug: 'field-desk', description: null, rootNamespace: 'FieldDesk', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/model')
      return json(route, { document: { interface: 'IFieldDesk', baseCommit: 'abc', models: [{ name: 'Customer', properties: [field('Name')], relations: [] }], datasets: [], dataSources: [] },
        provider: 'SqlLite', navigations: true, references: true, migrations: true, canEdit: true, build: null })
    if (path === '/api/ai/status') return json(route, { available: false, reason: 'AI is off.', model: null })
    if (path === '/api/projects/p1/samples')
      return json(route, { models: [{ model: 'Customer', records: 2 }, { model: 'Job', records: 3 }], loadedAt: loaded ? at : null, loadedRecords: loaded ? 5 : 0, current: loaded })
    if (path === '/api/projects/p1/samples/load') { loaded = true; return json(route, { summary: '2 Customer, 3 Job' }) }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 900 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/model')

  // AI off: no chat; the samples are the project's, shown all the same.
  await expect(page.getByTestId('sample-data')).toContainText('Sample data: Customer (2), Job (3). It loads into Development when it\'s built.')
  await expect(page.getByRole('button', { name: 'Ask AI' })).toHaveCount(0)
  await page.getByRole('button', { name: 'Load now' }).click()
  await expect(page.getByText('Loaded the sample data: 2 Customer, 3 Job.')).toBeVisible()
  await expect(page.getByTestId('sample-data')).toContainText('Loaded into Development')
  await expect(page.getByRole('button', { name: 'Load again' })).toBeVisible()
})
