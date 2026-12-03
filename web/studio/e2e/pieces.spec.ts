import { expect, test, type Route } from '@playwright/test'

// Pieces (Project-Export-Plan step 5): a workflow exports from its editor with what it uses (each
// ticked, to untick), and an export imports into the project, each clash answered. A small fake
// Gears server answers here; the export and import themselves are the server's (ProjectExportServerTests).

const at = '2026-11-27T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const notify = {
  name: 'notify', description: null, stages: [], connections: [],
  nodes: [{ id: 'start', type: 'ManualTrigger', name: 'Start', stage: null, worker: 'default', settings: {}, retry: { attempts: 3, delaySeconds: 30, whenQuiet: false }, position: { x: 24, y: 64 } }]
}
const piece = { format: 'gears-export/1', kind: 'Piece', name: 'Intake', exportedAt: at, provider: 'SqlLite', files: {}, assets: {}, savedQueries: [], needs: {} }

test('A workflow exports with what it uses, and an export imports with each clash answered', async ({ page }) => {
  const posts: { path: string; body: any }[] = []
  let builds = 0
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (request.method() === 'POST') posts.push({ path, body: request.postDataJSON() })
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/workflows') return json(route, { commit: 'abc', pipelines: [{ name: 'notify', description: null, nodes: 1, connections: 0, workers: ['default'] }], unreadable: [] })
    if (path === '/api/projects/p1/workflows/notify') return json(route, { commit: 'abc', pipeline: notify, issues: [] })
    if (path === '/api/projects/p1/nodes') return json(route, { commit: 'abc', described: true, since: null, builtAt: null, nodeTypes: [], pipelines: [], unreadable: [] })
    // What the workflow editor's pickers read.
    if (path === '/api/projects/p1/model')
      return json(route, { document: { models: [], datasets: [], dataSources: [] }, provider: 'SqlLite', navigations: true, references: true, migrations: true, canEdit: true, build: null })
    if (path === '/api/projects/p1/pipelines') return json(route, { commit: 'abc', pipelines: [], unreadable: [] })
    if (path === '/api/projects/p1/converters') return json(route, { commit: 'abc', converters: [], uses: [] })
    if (path === '/api/projects/p1/environments/development/storages') return json(route, { commit: 'abc', kinds: [], storages: [] })
    if (path === '/api/projects/p1/environments/development/vault') return json(route, { available: true, message: null, secrets: [] })
    if (path === '/api/projects/p1/automation-groups/workflows') return json(route, { groups: [] })
    if (path === '/api/projects/p1/export/dependencies')
      return json(route, [{ kind: 'model', name: 'Ticket', usedBy: 'Workflow notify' }, { kind: 'storage', name: 'Archive', usedBy: 'Workflow notify' }])
    if (path === '/api/projects/p1/export/piece') return json(route, { ...piece, name: request.postDataJSON().name })
    if (path === '/api/projects/p1/import/plan')
      return json(route, {
        name: 'Intake', provider: 'SqlLite', warnings: [],
        needs: { credentials: [], secrets: [{ name: 'Hook.Token', usedBy: ['Workflow intake'] }], storages: [], mail: false, groups: [], nodePackages: [] },
        items: [{ kind: 'workflow', name: 'intake', status: 'New' }, { kind: 'model', name: 'Ticket', status: 'Clash' }, { kind: 'storage', name: 'Archive', status: 'Same' }]
      })
    if (path === '/api/projects/p1/import') return json(route, { project: 'p1', run: { id: 'r1', title: 'Import Intake', status: 'Running', commit: null, started: at, finished: null, log: null } }, 202)
    if (path === '/api/projects/p1/builds/r1') return json(route, { id: 'r1', title: 'Import Intake', status: ++builds < 2 ? 'Running' : 'Succeeded', commit: 'def', started: at, finished: at, log: '' })
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/workflows')
  await page.getByText('notify', { exact: true }).first().click()

  // Export: what it uses, ticked; one unticked goes without it.
  await page.getByRole('button', { name: 'Export', exact: true }).click()
  const exporting = page.getByRole('dialog')
  await expect(exporting.getByText('Model Ticket')).toBeVisible()
  await expect(exporting.getByText('Used by Workflow notify').first()).toBeVisible()
  await exporting.getByLabel('Storage Archive').uncheck()
  await exporting.getByLabel('The export\'s name').fill('Intake')
  const download = page.waitForEvent('download')
  await exporting.getByRole('button', { name: 'Download' }).click()
  expect((await download).suggestedFilename()).toBe('Intake.gears.json')
  expect(posts.find(p => p.path === '/api/projects/p1/export/piece')?.body).toEqual({
    items: [{ kind: 'workflow', name: 'notify' }, { kind: 'model', name: 'Ticket' }], name: 'Intake'
  })

  // Import: the plan, each clash answered (Skip until changed), then one commit.
  await page.getByRole('button', { name: 'Import', exact: true }).click()
  const importing = page.getByRole('dialog')
  await importing.locator('input[type=file]').setInputFiles({ name: 'Intake.gears.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(piece)) })
  await expect(importing.getByText('1 new, 1 the same as here, 1 with a name this project has already')).toBeVisible()
  await expect(importing.getByText('Secret Hook.Token (Workflow intake)')).toBeVisible()
  await expect(importing.getByRole('button', { name: 'Import 1 item' })).toBeVisible()
  // Keep both: the import's under a new name ("Ticket 2" to start with; none can't import).
  await importing.getByRole('combobox', { name: 'Model Ticket' }).selectOption({ label: 'Keep both, the import\'s renamed' })
  await expect(importing.getByLabel('Model Ticket, imported as')).toHaveValue('Ticket 2')
  await importing.getByLabel('Model Ticket, imported as').fill('')
  await expect(importing.getByRole('button', { name: 'Import 2 items' })).toBeDisabled()
  await importing.getByLabel('Model Ticket, imported as').fill('Ticket copy')
  await importing.getByRole('button', { name: 'Import 2 items' }).click()
  await expect(page.getByText('Imported Intake.')).toBeVisible()
  expect(posts.find(p => p.path === '/api/projects/p1/import')?.body).toMatchObject({
    answers: [{ kind: 'model', name: 'Ticket', choice: 'KeepBoth', newName: 'Ticket copy' }], build: false, confirmed: false
  })
})
