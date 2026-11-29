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

async function serve(page: Page) {
  const apps: Record<string, { status: string; commit: string | null; wanted: boolean }> = {
    development: { status: 'Stopped', commit: null, wanted: false },
    production: { status: 'Running', commit: '9876543210', wanted: true }
  }
  const calls: string[] = []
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

test('The dashboard follows the environment selected in the top bar', async ({ page }) => {
  await serve(page)
  await page.addInitScript(() => localStorage.setItem('gears-studio:environment:p1', 'production'))
  await page.goto('/projects/p1')

  const heading = page.getByTestId('dashboard-heading')
  await expect(heading.getByRole('heading', { name: 'Production' })).toBeVisible()
  await expect(heading).toContainText('v1')
  await expect(page.getByTestId('dashboard-app')).toContainText('Running 9876543')
})
