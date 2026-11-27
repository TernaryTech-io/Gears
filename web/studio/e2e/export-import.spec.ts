import { expect, test, type Route } from '@playwright/test'

// Administration › Export and import (Project-Export-Plan step 4): a project downloads as one
// file; a file makes a new project through a wizard (the file, the name and database, a review
// with the warnings of another provider, then what it needs in Development). A small fake Gears
// server answers here; the import itself is the server's (ProjectExportServerTests).

const at = '2026-11-27T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const exported = {
  format: 'gears-export/1', kind: 'Project', name: 'Tracker', exportedAt: at, gearsVersion: '1.0.0', provider: 'PgSql',
  model: { models: [{ name: 'Ticket' }] }, files: {}, assets: {}, savedQueries: [], needs: {}
}
const needs = {
  credentials: [{ name: 'Drive.Key', shape: 's3', usedBy: ['Storage Drive'] }],
  secrets: [{ name: 'Hook.Token', usedBy: ['Workflow notify'] }],
  storages: [{ name: 'Drive', kind: 'S3', settings: ['bucket', 'prefix'] }],
  mail: true, groups: ['Finance'], nodePackages: []
}

test('A project is made from an export, then asks for what it needs', async ({ page }) => {
  const calls: { path: string; body: unknown }[] = []
  let builds = 0
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (request.method() !== 'GET') calls.push({ path, body: request.postDataJSON() })
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Admin', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects') return json(route, [{ id: 'p1', name: 'Tracker', slug: 'tracker', description: null, rootNamespace: 'Tracker', provider: 'PgSql', role: 'Owner', created: at }])
    if (path === '/api/projects/providers')
      return json(route, ['PgSql', 'SqlLite'].map(provider => ({ provider, navigations: true, references: true, migrations: true, isDefault: provider === 'PgSql' })))
    if (path === '/api/imports/plan')
      return json(route, {
        name: 'Tracker', provider: 'PgSql', needs,
        items: [{ kind: 'model', name: 'Ticket', status: 'New' }, { kind: 'page', name: 'Tickets', status: 'New' }, { kind: 'workflow', name: 'notify', status: 'New' }],
        warnings: ['It was designed on PgSql, and goes on SqlLite: its models are built again for SqlLite.']
      })
    if (path === '/api/imports') return json(route, { project: 'p9', run: { id: 'r1', title: 'Import Tracker', status: 'Running', commit: null, started: at, finished: null, log: null } }, 202)
    if (path === '/api/projects/p9/builds/r1')
      return json(route, { id: 'r1', title: 'Import Tracker', status: ++builds < 2 ? 'Running' : 'Succeeded', commit: 'abc', started: at, finished: at, log: '' })
    if (path === '/api/projects/p9/environments/development/vault') return json(route, { available: true, message: null, secrets: [] })
    if (path === '/api/projects/p9/environments/development/storages')
      return json(route, { commit: 'abc', kinds: [], storages: [{ storage: { name: 'Drive', kind: 'S3', managed: false }, kind: null, locationSet: false }] })
    if (path === '/api/projects/p9/environments/development/groups')
      return json(route, request.method() === 'POST' ? { id: 'g1', name: 'Finance', description: null, members: [] } : [])
    if (path.startsWith('/api/projects/p9/environments/development/vault/')) return json(route, { name: 'Hook.Token', description: null, hasValue: true })
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1280, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/export-import')

  // Export: a project's file is a link to download.
  await page.getByRole('combobox', { name: 'Project to export' }).selectOption({ label: 'Tracker' })
  await expect(page.getByRole('link', { name: 'Download' })).toHaveAttribute('href', '/api/projects/p1/export')

  // Import: the file, then the project on another provider.
  await page.locator('input[type=file]').setInputFiles({ name: 'Tracker.gears.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(exported)) })
  await expect(page.getByText('Designed on')).toBeVisible()
  await expect(page.getByText('PostgreSQL', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Next' }).click()
  await expect(page.getByLabel('The new project\'s name')).toHaveValue('Tracker')
  await page.getByLabel('The new project\'s name').fill('Tracker copy')
  await page.getByRole('combobox', { name: 'Database provider' }).selectOption({ label: 'SQLite' })
  await page.getByRole('button', { name: 'Review' }).click()

  // The review: what it holds, the provider's warning, and how many things it needs.
  await expect(page.getByText('designed on PgSql, and goes on SqlLite')).toBeVisible()
  await expect(page.getByText('Ticket', { exact: true })).toBeVisible()
  await expect(page.getByText('5 things to set in Development')).toBeVisible()
  await page.getByRole('button', { name: 'Make Tracker copy' }).click()

  // Made: what it needs, each to set.
  await expect(page.getByText('Tracker copy is made')).toBeVisible()
  expect(calls.find(c => c.path === '/api/imports')?.body).toMatchObject({ name: 'Tracker copy', provider: 'SqlLite', connectionString: null, build: false })
  await expect(page.getByText('Drive.Key')).toBeVisible()
  await expect(page.getByText('Storage Drive')).toBeVisible()
  await page.getByLabel('Hook.Token\'s value').fill('s3cret')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByLabel('Hook.Token\'s value')).toHaveValue('')
  expect(calls.some(c => c.path === '/api/projects/p9/environments/development/vault/Hook.Token')).toBe(true)
  await page.getByRole('button', { name: 'Make them' }).click()
  await expect(page.getByRole('button', { name: 'Make them' })).toBeDisabled()
  expect(calls.find(c => c.path === '/api/projects/p9/environments/development/groups')?.body).toMatchObject({ name: 'Finance' })
  await expect(page.getByRole('link', { name: 'Open the project' })).toHaveAttribute('href', '/projects/p9')
})
