import { expect, test, type Page, type Route } from '@playwright/test'

// The project dashboard (Project-Dashboard-Plan): opening a project lands on it. It's about the
// environment selected in the top bar: its name heads the page with its version, and the app can
// be started and stopped from here. A small fake Gears server answers here.

const at = '2026-11-29T10:00:00Z'
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const project = { id: 'p1', name: 'Project Tracker', slug: 'project-tracker', description: null, rootNamespace: 'ProjectTracker', provider: 'SqlLite', role: 'Owner', created: at }
const environments = [
  { slug: 'development', name: 'Development', description: 'Where builders work', order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abcdef1234', appliedAt: at, resultLimit: 2000 },
  { slug: 'production', name: 'Production', description: null, order: 1, configured: true, isDefault: false, connectionString: null, appliedCommit: '9876543210', appliedAt: at, resultLimit: 2000 }
]

async function serve(page: Page, behind = false) {
  const apps: Record<string, { status: string; commit: string | null; wanted: boolean }> = {
    development: { status: 'Stopped', commit: null, wanted: false },
    production: { status: 'Running', commit: '9876543210', wanted: true }
  }
  const calls: string[] = []
  const recently = new Date().toISOString()
  const workers = [
    { id: 'main', runBy: 'Gears', enabled: true, pools: [], settings: {}, status: 'Running', commit: 'abcdef1234', started: at, message: null, wanted: true, reports: [] },
    { id: 'west-2', runBy: 'Gears', enabled: true, pools: ['imports'], settings: {}, status: 'Stopped', commit: null, started: null, message: null, wanted: false, reports: [] },
    { id: 'azure', runBy: 'Elsewhere', enabled: true, pools: [], settings: {}, status: 'Stopped', commit: null, started: null, message: null, wanted: false,
      reports: [{ machine: 'az-01', processId: 42, pools: ['default'], lastSeen: recently, started: at }] }
  ]
  const workerInfo = (kind: string) => ({
    kind, status: 'Running', commit: 'abcdef1234', started: at, message: null, wanted: true, hasWorker: true, environmentCommit: 'abcdef1234',
    pipelines: [], unreadable: [], workers: [], instances: workers, saved: true
  })
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    const method = route.request().method()
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects') return json(route, [project])
    if (path === '/api/projects/p1') return json(route, project)
    if (path === '/api/projects/p1/environments') return json(route, environments)
    if (path === '/api/projects/p1/app-builder') return json(route, { hasApplication: true })
    const release = path.match(/^\/api\/projects\/p1\/environments\/(\w+)\/releases$/)
    if (release) return json(route, release[1] === 'development'
      ? [{ number: 3, commit: 'abcdef1234', what: 'Build', by: 'Pat Builder', at }, { number: 2, commit: '1111111', what: 'Build', by: 'Pat Builder', at }]
      : [{ number: 1, commit: '9876543210', what: 'Promotion', by: 'Pat Builder', at }])
    const app = path.match(/^\/api\/projects\/p1\/environments\/(\w+)\/app(\/start|\/stop)?$/)
    if (app) {
      const kind = app[1]
      if (app[2]) calls.push(`${method} ${kind}${app[2]}`)
      if (app[2] === '/start') {
        apps[kind] = { status: 'Running', commit: 'abcdef1234', wanted: true }
        return json(route, { run: { id: 'r1', title: 'Start the app', status: 'Running', commit: 'abcdef1234', started: at, finished: null, log: null } })
      }
      if (app[2] === '/stop') apps[kind] = { status: 'Stopped', commit: null, wanted: false }
      return json(route, { kind, ...apps[kind], started: apps[kind].commit ? at : null, message: null, address: `/apps/${kind}/project-tracker/`, stub: 'project-tracker' })
    }
    const worker = path.match(/^\/api\/projects\/p1\/environments\/(\w+)\/worker$/)
    if (worker) return json(route, workerInfo(worker[1]))
    const instance = path.match(/^\/api\/projects\/p1\/environments\/(\w+)\/workers\/([\w-]+)\/(start|stop)$/)
    if (instance) {
      const w = workers.find(x => x.id === instance[2])!
      calls.push(`${method} ${instance[1]} worker ${w.id}/${instance[3]}`)
      Object.assign(w, instance[3] === 'start'
        ? { status: 'Running', commit: 'abcdef1234', started: at, wanted: true }
        : { status: 'Stopped', commit: null, started: null, wanted: false })
      return instance[3] === 'start'
        ? json(route, { run: { id: 'r1', title: 'Start the Worker', status: 'Running', commit: 'abcdef1234', started: at, finished: null, log: null } })
        : json(route, workerInfo(instance[1]))
    }
    const versions = path.match(/^\/api\/projects\/p1\/environments\/(\w+)\/versions$/)
    if (versions) return json(route, {
      gears: '1.4.0', ternaryData: { pinned: behind ? '1.0.0-dev.20261101' : '1.0.0-dev.20261128', shipped: '1.0.0-dev.20261128' },
      parts: behind && versions[1] === 'development' ? [{ part: 'Api', commit: '1111111aaa', running: true, workerId: '' }, { part: 'Worker', commit: null, running: false, workerId: 'west-2' }] : []
    })
    if (path === '/api/projects/p1/build') {
      if (method === 'POST') { calls.push('POST build'); return json(route, { run: { id: 'r1', title: 'Build', status: 'Running', commit: null, started: at, finished: null, log: null }, changes: [] }) }
      return json(route, { builtCommit: 'abcdef1234', saves: behind ? 2 : 0, since: null, changes: [], needsConfirmation: false, needed: behind })
    }
    if (path === '/api/projects/p1/environments/development/update') {
      calls.push('POST update')
      return json(route, { run: { id: 'r1', title: 'Update Development database', status: 'Running', commit: null, started: at, finished: null, log: null } })
    }
    if (path === '/api/projects/p1/environments/production/promotion')
      return json(route, { target: 'production', source: 'development', commit: 'abcdef1234', current: '9876543210', commits: [], migrations: null, configured: true, upToDate: false })
    if (path === '/api/projects/p1/commits') return json(route, [
      { commit: 'c2c2c2c2c2', author: 'Pat Builder', date: '2026-11-29T09:00:00-05:00', subject: 'Build' },
      { commit: 'c1c1c1c1c1', author: 'Sam Saver', date: '2026-11-28T09:00:00-05:00', subject: 'Add the Order model' }
    ])
    if (path === '/api/projects/p1/builds') return json(route, [
      { id: 'b3', title: 'Start the Development app', status: 'Succeeded', commit: null, started: '2026-11-29T16:00:00', finished: '2026-11-29T16:01:00', log: null },
      { id: 'b2', title: 'Build', status: 'Failed', commit: null, started: '2026-11-29T15:00:00', finished: '2026-11-29T15:01:00', log: null },
      { id: 'b1', title: 'Build', status: 'Warning', commit: 'c2c2c2c2c2', started: '2026-11-29T14:00:00', finished: '2026-11-29T14:01:00', log: null },
      { id: 'b0', title: 'Save model', status: 'Succeeded', commit: 'c1c1c1c1c1', started: '2026-11-28T14:00:00', finished: '2026-11-28T14:01:00', log: null }
    ])
    if (path === '/api/projects/p1/builds/r1') return json(route, { id: 'r1', title: 'Start the app', status: 'Succeeded', commit: 'abcdef1234', started: at, finished: at, log: 'Started.' })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  page.setDefaultTimeout(15_000)
  return calls
}

test('Opening a project lands on its dashboard, headed by the environment, and starts and stops its app', async ({ page }) => {
  const calls = await serve(page)
  await page.goto('/projects/p1')

  const heading = page.getByTestId('dashboard-heading')
  await expect(heading.getByRole('heading', { name: 'Development' })).toBeVisible()
  await expect(heading).toContainText('v3')
  await expect(heading).toContainText('Where builders work')
  await expect(heading).toContainText('abcdef1')
  // The project's entry in the sidebar is the current page.
  await expect(page.locator('aside').getByRole('link', { name: 'Project Tracker' })).toHaveClass(/active/)

  const app = page.getByTestId('dashboard-app')
  await expect(app).toContainText('Stopped')
  await app.getByRole('button', { name: 'Start' }).click()
  await expect(app).toContainText('Running abcdef1')
  // The start's log goes once it succeeds: the dashboard is a summary.
  await expect(app.getByText('Start the app')).toHaveCount(0)
  await expect(app.getByRole('link', { name: 'Open' })).toHaveAttribute('href', '/projects/p1/app/development')
  await app.getByRole('button', { name: 'Stop' }).click()
  await expect(app).toContainText('Not running')
  expect(calls).toEqual(['POST development/start', 'POST development/stop'])
  await page.screenshot({ path: test.info().outputPath('dashboard.png') })
})

test('The Workers card counts the running Workers and starts and stops the ones Gears runs', async ({ page }) => {
  const calls = await serve(page)
  await page.goto('/projects/p1')

  const card = page.getByTestId('dashboard-workers')
  await expect(card).toContainText('3 Workers, 2 running')
  await expect(page.getByTestId('worker-main')).toContainText('abcdef1')
  await expect(page.getByTestId('worker-azure')).toContainText('Reporting')
  // One that runs elsewhere is started there, not here.
  await expect(page.getByTestId('worker-azure').getByRole('button')).toHaveCount(0)

  await card.getByRole('button', { name: 'Start the Worker west-2' }).click()
  await expect(card).toContainText('3 Workers, 3 running')
  await card.getByRole('button', { name: 'Stop the Worker main' }).click()
  await expect(card).toContainText('3 Workers, 2 running')
  expect(calls).toEqual(['POST development worker west-2/start', 'POST development worker main/stop'])
  await expect(card.getByRole('link', { name: 'Manage' })).toHaveAttribute('href', '/projects/p1/environments')
  await page.screenshot({ path: test.info().outputPath('dashboard.png') })
})

test('The Versions card flags what\'s behind, each with its fix', async ({ page }) => {
  const calls = await serve(page, true)
  await page.goto('/projects/p1')

  const card = page.getByTestId('dashboard-versions')
  await expect(card).toContainText('4 behind')
  await expect(page.getByTestId('version-gears')).toContainText('1.4.0')
  await expect(page.getByTestId('version-gears-ui')).toContainText(/\d+\.\d+\.\d+/)
  await expect(page.getByTestId('version-ternary-data')).toContainText('This Gears ships 1.0.0-dev.20261128')
  await expect(page.getByTestId('version-saves')).toContainText('2 not built')
  await expect(page.getByTestId('version-app')).toContainText('1111111')
  await expect(page.getByTestId('version-app')).toContainText('Behind the latest save')
  await expect(page.getByTestId('version-worker-west-2')).toContainText('Not running')

  await page.getByTestId('version-ternary-data').getByRole('button', { name: 'Update' }).click()
  await page.getByTestId('version-saves').getByRole('button', { name: 'Build' }).click()
  await page.getByTestId('version-app').getByRole('button', { name: 'Restart' }).click()
  await page.getByTestId('version-worker-west-2').getByRole('button', { name: 'Start' }).click()
  await expect.poll(() => calls).toEqual(['POST update', 'POST build', 'POST development/start', 'POST development worker west-2/start'])
  await page.screenshot({ path: test.info().outputPath('dashboard.png'), fullPage: true })
})

test('Recent changes merge Development\'s saves and builds, newest first, without app starts', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1')

  const card = page.getByTestId('dashboard-changes')
  const changes = card.getByTestId('change')
  await expect(changes).toHaveCount(3)
  // A failed build that committed nothing; the build that made c2 with how it ended; the save.
  await expect(changes.nth(0)).toContainText('Build')
  await expect(changes.nth(0)).toContainText('Failed')
  await expect(changes.nth(0)).toContainText('Nothing committed')
  await expect(changes.nth(1)).toContainText('c2c2c2c')
  await expect(changes.nth(1)).toContainText('Warning')
  await expect(changes.nth(2)).toContainText('Add the Order model')
  await expect(changes.nth(2)).toContainText('Sam Saver')
  await expect(card).not.toContainText('Start the Development app')
  await expect(card.getByRole('link', { name: 'History' })).toHaveAttribute('href', '/projects/p1/history')

  // Both themes.
  await page.emulateMedia({ colorScheme: 'dark' })
  await page.screenshot({ path: test.info().outputPath('dashboard-dark.png'), fullPage: true })
  await page.emulateMedia({ colorScheme: 'light' })
  await page.screenshot({ path: test.info().outputPath('dashboard-light.png'), fullPage: true })
})

test('The dashboard follows the environment selected in the top bar', async ({ page }) => {
  await serve(page)
  await page.addInitScript(() => localStorage.setItem('gears-studio:environment:p1', 'production'))
  await page.goto('/projects/p1')

  const heading = page.getByTestId('dashboard-heading')
  await expect(heading.getByRole('heading', { name: 'Production' })).toBeVisible()
  await expect(heading).toContainText('v1')
  await expect(page.getByTestId('dashboard-app')).toContainText('Running 9876543')
  // Not Development: its database waits for a promotion, and nothing here builds or updates.
  await expect(page.getByTestId('version-database')).toContainText('Development has changes not promoted here.')
  await expect(page.getByTestId('version-database').getByRole('link', { name: 'Promote' })).toHaveAttribute('href', '/projects/p1/environments')
  await expect(page.getByTestId('version-saves')).toHaveCount(0)
  await expect(page.getByTestId('version-running')).toContainText('Up to date')
  // Its changes are its releases.
  const changes = page.getByTestId('dashboard-changes').getByTestId('change')
  await expect(changes).toHaveCount(1)
  await expect(changes.first()).toContainText('v1 · Promotion')
  await expect(page.getByTestId('dashboard-changes').getByRole('link', { name: 'Releases' })).toHaveAttribute('href', '/projects/p1/environments')
})
