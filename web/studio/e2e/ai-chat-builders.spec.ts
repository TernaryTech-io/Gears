import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// Ask AI in the App Builder and in Automations (AI-Studio-Plan step 4): each sends its own place and
// what's open, and once the AI saves, the builder reads its pages (or workflows) again with the open
// one still open. A small fake Gears server answers here; the turns are the server's (AiTurnsTests).

const at = '2026-11-27T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const field = (name: string, type = 'Text') => ({ name, type, nullable: true, operators: ['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty'] })
const jobsPage = { name: 'Jobs', data: [], components: [], props: { title: 'Jobs' } }
const remind = {
  name: 'Remind', description: null, stages: [], connections: [],
  nodes: [{ id: 'start', type: 'ManualTrigger', name: 'Start', stage: null, worker: 'default', settings: {}, retry: { attempts: 3, delaySeconds: 30, whenQuiet: false }, position: { x: 24, y: 64 } }]
}
const events = (saved: string) => [
  { type: 'tool', tool: 'gears_overview' }, { type: 'result' },
  { type: 'text', text: 'Done.' },
  { type: 'saved', text: saved, commit: 'def', changes: [saved.slice(4)] },
  { type: 'done' }
].map(e => JSON.stringify(e)).join('\n') + '\n'

async function serve(page: Page, turns: Record<string, unknown>[], reads: Record<string, number>) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    reads[path] = (reads[path] ?? 0) + 1
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Field Desk', slug: 'field-desk', description: null, rootNamespace: 'FieldDesk', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/ai/status') return json(route, { available: true, reason: null, model: 'claude-opus-5-5' })
    // The App Builder.
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/page-builder/data')
      return json(route, { sources: [{ name: null, label: 'Project Database', kind: 'Database', writable: true, models: [{ name: 'Job', fields: [field('Id', 'Key'), field('Title')] }] }], queries: [] })
    if (path === '/api/projects/p1/pages') return json(route, { commit: 'abc', pages: [jobsPage], issues: [] })
    if (path === '/api/projects/p1/modules') return json(route, { commit: 'abc', modules: [], issues: [] })
    if (path === '/api/projects/p1/footer') return json(route, { commit: 'abc', footer: null, issues: [] })
    if (path === '/api/projects/p1/app-builder')
      return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation: { menu: [], hidden: [], access: {} }, logo: false, frameDomains: null })
    if (path.endsWith('/page-data')) return json(route, { columns: [], rows: [], total: 0 })
    // Automations.
    if (path === '/api/projects/p1/workflows') return json(route, { commit: 'abc', pipelines: [{ name: 'Remind', description: null, nodes: 1, connections: 0, workers: ['default'] }], unreadable: [] })
    if (path === '/api/projects/p1/workflows/Remind') return json(route, { commit: 'abc', pipeline: remind, issues: [] })
    if (path === '/api/projects/p1/nodes') return json(route, { commit: 'abc', described: true, since: null, builtAt: null, nodeTypes: [], pipelines: [], unreadable: [] })
    if (path === '/api/projects/p1/model')
      return json(route, { document: { models: [], datasets: [], dataSources: [] }, provider: 'SqlLite', navigations: true, references: true, migrations: true, canEdit: true, build: null })
    if (path === '/api/projects/p1/automation-groups/workflows') return json(route, { groups: [] })
    if (path === '/api/projects/p1/ai/chat') {
      const turn = request.postDataJSON()
      turns.push(turn)
      return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: events(turn.place === 'automations' ? 'AI: Change the workflow Remind' : 'AI: Add the page Job') })
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
}

async function ask(page: Page, text: string) {
  await page.getByRole('button', { name: 'Ask AI' }).click()
  await page.getByRole('textbox', { name: 'Message' }).fill(text)
  await page.getByRole('button', { name: 'Send' }).click()
}

test('Ask AI in the App Builder works on the pages, and the open page stays open', async ({ page }) => {
  const turns: Record<string, unknown>[] = []
  const reads: Record<string, number> = {}
  await serve(page, turns, reads)
  await page.goto('/projects/p1/pages?page=Jobs')
  await expect(page.getByRole('combobox', { name: 'Page' }).locator('option:checked')).toHaveText('Jobs')
  const before = reads['/api/projects/p1/pages'] ?? 0

  await ask(page, 'Add a page for one job.')
  await expect(page.getByText('AI: Add the page Job')).toBeVisible()
  expect(turns[0]).toMatchObject({ place: 'app-builder', context: 'the App Builder\'s Page Builder, with the page Jobs open.' })
  // Read again, and Jobs is still the one open.
  await expect.poll(() => reads['/api/projects/p1/pages'] ?? 0).toBeGreaterThan(before)
  await expect(page.getByRole('combobox', { name: 'Page' }).locator('option:checked')).toHaveText('Jobs')
})

test('Ask AI in Automations works on the workflows', async ({ page }) => {
  const turns: Record<string, unknown>[] = []
  const reads: Record<string, number> = {}
  await serve(page, turns, reads)
  await page.goto('/projects/p1/workflows')
  await page.getByText('Remind', { exact: true }).first().click()
  const before = reads['/api/projects/p1/workflows'] ?? 0

  await ask(page, 'Email the office too.')
  await expect(page.getByText('AI: Change the workflow Remind')).toBeVisible()
  expect(turns[0]).toMatchObject({ place: 'automations', context: 'Automations, with the workflow Remind open.' })
  await expect.poll(() => reads['/api/projects/p1/workflows'] ?? 0).toBeGreaterThan(before)
})
