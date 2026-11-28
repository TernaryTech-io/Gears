import { expect, test, type Route } from '@playwright/test'

// "What do you want to build?" (AI-Studio-Plan step 6): from the Projects page, the AI proposes a
// plan, the builder changes it, and approving it makes the project, builds it with the AI, builds it
// with Gears, and opens it. A small fake Gears server answers here; the plan and the scaffold are the
// server's (AiPlansTests, AiScaffoldServerTests).

const at = '2026-11-27T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const ndjson = (route: Route, events: unknown[]) => route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: events.map(e => JSON.stringify(e)).join('\n') + '\n' })
const plan = {
  name: 'Field Desk', description: 'Jobs for customers.',
  models: [{ name: 'Customer', description: null, details: ['Name', 'Email'] }, { name: 'Job', description: null, details: ['Title', 'Customer'] }],
  pickLists: [{ name: 'JobStatus', description: null, details: ['open', 'done'] }],
  pages: [{ name: 'Jobs', description: 'Every job', details: [] }, { name: 'Dashboard', description: null, details: [] }],
  workflows: [], sampleData: true
}

test('A described app becomes a plan, then a project', async ({ page }) => {
  const asked: Record<string, unknown>[] = []
  let made: Record<string, unknown> | null = null
  let reads = 0
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 0, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/ai/status') return json(route, { available: true, reason: null, model: 'claude-opus-5-5' })
    if (path === '/api/projects' && request.method() === 'GET') return json(route, [])
    if (path === '/api/projects/providers') return json(route, [{ provider: 'SqlLite', navigations: true, references: true, migrations: true, isDefault: false }, { provider: 'PgSql', navigations: true, references: true, migrations: true, isDefault: true }])
    if (path === '/api/ai/plan') {
      asked.push(request.postDataJSON())
      // First it asks (AI-Build-Quality-Plan step 5); then it proposes.
      if (asked.length === 1)
        return ndjson(route, [{ type: 'tool', tool: 'ask_builder' }, { type: 'result' }, { type: 'questions', text: JSON.stringify([
          { question: 'Who uses it?', header: 'Users', multiple: false, options: [{ label: 'The office', description: 'Dispatchers book the jobs.', recommended: true }, { label: 'Technicians' }] },
          { question: 'What should the dashboard show?', header: 'Dashboard', multiple: true, options: [{ label: 'Open jobs', recommended: true }, { label: 'Jobs by status' }] }
        ]) }, { type: 'done' }])
      return ndjson(route, [{ type: 'tool', tool: 'propose_plan' }, { type: 'result' }, { type: 'plan', text: JSON.stringify(plan) }, { type: 'text', text: 'Here\'s a first version.' }, { type: 'done' }])
    }
    if (path === '/api/ai/scaffold') {
      made = request.postDataJSON()
      return ndjson(route, [
        { type: 'project', text: 'p9' },
        { type: 'tool', tool: 'save_model', text: 'Customer' }, { type: 'result', saved: true, text: 'Added the model Customer.' },
        { type: 'tool', tool: 'save_samples', text: 'Customer' }, { type: 'result', saved: true, text: 'Saved 3 sample records for Customer.' },
        { type: 'text', text: 'Field Desk is ready to try.' },
        { type: 'saved', text: 'AI: Add the model Customer and 5 more', commit: 'abc', changes: [] },
        { type: 'build', text: 'r1' }, { type: 'done' }
      ])
    }
    if (path === '/api/projects/p9/builds/r1')
      return json(route, { id: 'r1', title: 'Build', status: ++reads < 2 ? 'Running' : 'Succeeded', commit: 'abc', started: at, finished: at, log: '' })
    if (path === '/api/projects/p9') return json(route, { id: 'p9', name: 'Field Desk', slug: 'field-desk', description: null, rootNamespace: 'FieldDesk', provider: 'SqlLite', role: 'Owner', created: at })
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects')

  // The Projects page asks; the plan comes back.
  await page.getByRole('textbox', { name: 'What do you want to build?' }).fill('A field desk for jobs and customers.')
  await page.getByRole('button', { name: 'Plan it' }).click()
  await expect(page).toHaveURL(/\/projects\/ai/)
  // The database first: what was described waits for it, and goes with it.
  await expect(page.getByRole('textbox', { name: 'Message' })).toHaveValue('A field desk for jobs and customers.')
  await expect(page.getByRole('combobox', { name: 'Database' }).locator('option:checked')).toHaveText('SQLite (a file Gears keeps)')
  await page.getByRole('button', { name: 'Send' }).click()
  expect(asked[0]).toEqual({ history: [], message: 'A field desk for jobs and customers.', provider: 'SqlLite' })
  // It asks as cards: one choice, several, or in their own words; the answers are the next message.
  const questions = page.getByTestId('ai-questions')
  await expect(questions.getByText('Who uses it?')).toBeVisible()
  await expect(questions.getByText('(recommended)').first()).toBeVisible()
  await expect(page.getByTestId('plan-database')).toHaveCount(0)
  await expect(page.getByText('Database: SQLite').first()).toBeVisible()
  await questions.getByText('The office').click()
  await questions.getByText('Open jobs').click()
  await questions.getByRole('textbox', { name: 'Your own answer: What should the dashboard show?' }).fill('jobs due this week')
  await questions.getByRole('button', { name: 'Send answers' }).click()
  await expect(page.getByText('Here\'s a first version.')).toBeVisible()
  expect(asked[1]).toMatchObject({ provider: 'SqlLite', message: 'My answers:\n- Who uses it? The office\n- What should the dashboard show? Open jobs; jobs due this week' })
  await expect(questions.getByText('Answered.')).toBeVisible()
  await expect(page.getByRole('textbox', { name: 'Project name' })).toHaveValue('Field Desk')

  // Changed here: renamed, the dashboard left out, a field added, SQLite kept.
  await page.getByRole('textbox', { name: 'Project name' }).fill('Field Desk Pro')
  await page.getByRole('button', { name: 'Remove Dashboard' }).click()
  await page.getByRole('textbox', { name: 'Customer\'s details' }).fill('Name\nEmail\nPhone')

  // Asked to change it: the chat carries the plan as it is now.
  await page.getByRole('textbox', { name: 'Message' }).fill('Add invoices later, not now.')
  await page.getByRole('button', { name: 'Send' }).click()
  await expect.poll(() => asked.length).toBe(3)
  expect(JSON.stringify(asked[2]!.history)).toContain('Field Desk')
  // The new plan comes back as proposed: change it again, and make it.
  await page.getByRole('textbox', { name: 'Project name' }).fill('Field Desk Pro')
  await page.getByRole('button', { name: 'Remove Dashboard' }).click()
  await page.getByRole('button', { name: 'Make the project' }).click()

  await expect(page.getByText('Field Desk is ready to try.')).toBeVisible()
  await expect(page.getByText('Save the sample data for Customer')).toBeVisible()
  // The plan folds away while it's made, and opens again on asking; the feed scrolls within itself, and folds too.
  await expect(page.getByRole('textbox', { name: 'Project name' })).toBeHidden()
  await page.getByRole('button', { name: 'Show the plan' }).click()
  await expect(page.getByRole('textbox', { name: 'Project name' })).toHaveValue('Field Desk Pro')
  const feed = page.getByTestId('making-feed')
  expect(await feed.evaluate(el => getComputedStyle(el).overflowY)).toBe('auto')
  await page.getByRole('button', { name: 'Hide what it\'s doing' }).click()
  await expect(feed).toBeHidden()
  await page.getByRole('button', { name: 'Show what it\'s doing' }).click()
  await expect(feed).toBeVisible()
  expect(made).toMatchObject({ name: 'Field Desk Pro', provider: 'SqlLite', build: true, connectionString: null })
  expect((made!.plan as typeof plan).pages.map(p => p.name)).toEqual(['Jobs'])
  // Built, then opened.
  await expect(page.getByText('Built.')).toBeVisible()
  await page.getByRole('button', { name: 'Open the project' }).click()
  await expect(page).toHaveURL(/\/projects\/p9/)
})
