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

const titles: Record<string, string> = { s1: 'The pick lists and models', s2: 'The sample data', s3: 'A last check' }
const step = (id: string, state: string, more: Record<string, unknown> = {}) => ({
  id, kind: id, title: titles[id], instructions: `Do ${titles[id]}.`, state, summary: null, error: null, commit: null, turnId: null, ...more
})
const build = (state: string, steps: unknown[]) => ({ id: 'b1', projectId: 'p9', name: 'Field Desk Pro', state, steps, created: at, buildRun: null })

test('A described app becomes a plan, then a project', async ({ page }) => {
  const asked: Record<string, unknown>[] = []
  const runs: Record<string, unknown>[] = []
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
      // A staged build (AI-Build-Quality-Plan step 6): the models are made; the sample data fails, and the build waits.
      return ndjson(route, [
        { type: 'project', text: 'p9' },
        { type: 'staged', text: JSON.stringify(build('Running', [step('s1', 'Pending'), step('s2', 'Pending'), step('s3', 'Pending')])) },
        { type: 'step', text: JSON.stringify(step('s1', 'Running')) },
        { type: 'tool', tool: 'save_model', text: 'Customer' }, { type: 'result', saved: true, text: 'Added the model Customer.' },
        { type: 'text', text: 'Made Customer and Job.' },
        { type: 'saved', text: 'AI: Add the model Customer, add the model Job', commit: 'abc', changes: [] },
        { type: 'step', text: JSON.stringify(step('s1', 'Done', { summary: 'Made Customer and Job.', commit: 'abc' })) },
        { type: 'step', text: JSON.stringify(step('s2', 'Running')) },
        { type: 'error', text: 'The provider had a problem. overloaded Nothing was saved.' },
        { type: 'step', text: JSON.stringify(step('s2', 'Failed', { error: 'The provider had a problem. overloaded' })) },
        { type: 'done' }
      ])
    }
    // Carried on: the sample data step changed and run, then the last check, and Gears' build.
    if (path === '/api/projects/p9/ai/builds/b1/run') {
      runs.push(request.postDataJSON())
      return ndjson(route, [
        { type: 'step', text: JSON.stringify(step('s2', 'Running')) },
        { type: 'tool', tool: 'save_samples', text: 'Customer' }, { type: 'result', saved: true, text: 'Saved 3 sample records for Customer.' },
        { type: 'step', text: JSON.stringify(step('s2', 'Done', { summary: 'Added three customers.' })) },
        { type: 'step', text: JSON.stringify(step('s3', 'Running')) },
        { type: 'text', text: 'Field Desk is ready to try.' },
        { type: 'step', text: JSON.stringify(step('s3', 'Done', { summary: 'Field Desk is ready to try.' })) },
        { type: 'build', text: 'r1' },
        { type: 'staged', text: JSON.stringify(build('Done', [step('s1', 'Done'), step('s2', 'Done'), step('s3', 'Done')])) },
        { type: 'done' }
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

  // Made step by step: the models are done; the sample data failed, and the build waits.
  const steps = page.getByTestId('ai-build-steps')
  await expect(steps.getByText('1 of 3 steps through · paused')).toBeVisible()
  await expect(steps.locator('[data-state="Done"]')).toContainText('Made Customer and Job.')
  const failed = steps.locator('[data-state="Failed"]')
  await expect(failed).toContainText('The provider had a problem. overloaded')
  await expect(page.getByText('The build is paused')).toBeVisible()
  // Changed and run: it carries on, through the last check, and Gears builds it.
  await failed.getByRole('button', { name: 'Change' }).click()
  await steps.getByRole('textbox', { name: 'What The sample data should do' }).fill('Three customers, no jobs.')
  await steps.getByRole('button', { name: 'Run with these' }).click()
  await expect(steps.getByText('3 of 3 steps through')).toBeVisible()
  expect(runs).toEqual([{ action: 'change', step: 's2', instructions: 'Three customers, no jobs.', build: true }])
  await steps.getByRole('button', { name: '3. A last check' }).click()
  await expect(steps.getByText('Field Desk is ready to try.').first()).toBeVisible()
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

test('A paused build opens from its project, and a stopped step is skipped', async ({ page }) => {
  const runs: Record<string, unknown>[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/ai/status') return json(route, { available: true, reason: null, model: 'claude-opus-5-5' })
    if (path === '/api/projects/p9/ai/builds/latest')
      return json(route, build('Paused', [step('s1', 'Done', { summary: 'Made Customer and Job.' }), step('s2', 'Stopped', { error: 'It was stopped before it finished; nothing of this step was saved.' }), step('s3', 'Pending')]))
    if (path === '/api/projects/p9/ai/builds/b1/run') {
      runs.push(request.postDataJSON())
      return ndjson(route, [
        { type: 'step', text: JSON.stringify(step('s2', 'Skipped')) },
        { type: 'step', text: JSON.stringify(step('s3', 'Running')) }, { type: 'text', text: 'All checked.' },
        { type: 'step', text: JSON.stringify(step('s3', 'Done', { summary: 'All checked.' })) },
        { type: 'staged', text: JSON.stringify(build('Done', [step('s1', 'Done'), step('s2', 'Skipped'), step('s3', 'Done')])) }, { type: 'done' }
      ])
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/ai?project=p9')

  await expect(page.getByText('Making Field Desk Pro')).toBeVisible()
  const steps = page.getByTestId('ai-build-steps')
  await expect(steps.getByText('1 of 3 steps through · paused')).toBeVisible()
  const stopped = steps.locator('[data-state="Stopped"]')
  await expect(stopped).toContainText('stopped before it finished')
  // No chat and no plan: only the build.
  await expect(page.getByRole('textbox', { name: 'Message' })).toHaveCount(0)
  await stopped.getByRole('button', { name: 'Skip' }).click()
  await expect(steps.getByText('3 of 3 steps through')).toBeVisible()
  await expect(steps.locator('[data-state="Skipped"]')).toContainText('The sample data')
  expect(runs).toEqual([{ action: 'skip', step: 's2', build: true }])
})
