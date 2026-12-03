import { expect, test, type Route } from '@playwright/test'

// Start from a template (File-Storage-Plan S8 step 6): New pipeline offers a blank one or Gears'
// templates; a template asks for its values, and what the server builds opens in the editor,
// unsaved. A small fake Gears server answers here; the templates' building is the server's
// (AutomationTemplateRouteTests), so its answer is a fixed one with that shape.

const at = '2026-11-20T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const node = (id: string, type: string, name: string, x: number, settings: Record<string, unknown> = {}) =>
  ({ id, type, name, stage: null, worker: 'default', settings, retry: { attempts: 3, delaySeconds: 30, whenQuiet: false }, position: { x, y: 64 } })

test('New pipeline starts from a template, asking for its values', async ({ page }) => {
  let built: { name: string; values: Record<string, string> } | null = null
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'ada@example.com', name: 'Ada Admin', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Shop', slug: 'shop', description: null, rootNamespace: 'Shop', provider: 'SqlLite', role: 'Owner', created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/pipelines') return json(route, { commit: 'abc', pipelines: [], unreadable: [] })
    if (path === '/api/projects/p1/nodes') return json(route, { commit: 'abc', described: true, since: null, builtAt: null, nodeTypes: [], pipelines: [], unreadable: [] })
    if (path === '/api/projects/p1/environments/development/storages')
      return json(route, { commit: 'abc', kinds: [], storages: [{ storage: { name: 'Archive', kind: 'Path' }, kind: null, locationSet: true }] })
    if (path === '/api/projects/p1/model') return json(route, { document: { interface: 'IShop', models: [{ name: 'Invoice', fileType: true }, { name: 'Customer' }] } })
    if (path === '/api/projects/p1/automation-templates')
      return json(route, [{
        id: 'tiering', kind: 'pipeline', title: 'Hot to cold tiering', description: 'Moves files untouched for a number of days.',
        parameters: [
          { name: 'from', label: 'From storage', description: null, type: 'Storage', required: true, default: 'App files' },
          { name: 'to', label: 'To storage', description: null, type: 'Storage', required: true, default: null },
          { name: 'fileType', label: 'File type', description: null, type: 'FileType', required: false, default: null },
          { name: 'days', label: 'Untouched for (days)', description: null, type: 'Number', required: true, default: '90' }
        ]
      }])
    if (path === '/api/projects/p1/automation-templates/tiering' && request.method() === 'POST') {
      built = request.postDataJSON()
      return json(route, {
        issues: [],
        pipeline: {
          name: built!.name, description: 'Moves files untouched for 30 days.', stages: [],
          nodes: [node('daily', 'ScheduleTrigger', 'Each day', 24), node('list', 'ListFiles', 'Untouched files', 284), node('move', 'MoveFile', 'Move to cold storage', 544)],
          connections: [{ from: 'daily', output: 'Success', to: 'list' }, { from: 'list', output: 'Files', to: 'move' }]
        }
      })
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/pipelines')

  await page.getByRole('button', { name: 'New pipeline' }).first().click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByText('Blank')).toBeVisible()
  await dialog.getByText('Hot to cold tiering').click()
  // Create waits for what's needed: the colder storage.
  await expect(dialog.getByRole('button', { name: 'Create' })).toBeDisabled()
  await dialog.getByRole('combobox', { name: 'To storage' }).selectOption({ label: 'Archive' })
  await dialog.getByRole('combobox', { name: 'File type' }).selectOption({ label: 'Invoice' })
  await dialog.getByLabel('Untouched for (days)').fill('30')
  await dialog.getByLabel('Name').fill('to-cold')
  await dialog.getByRole('button', { name: 'Create' }).click()

  expect(built).toEqual({ name: 'to-cold', values: { from: 'App files', to: 'Archive', fileType: 'Invoice', days: '30' } })
  // Unsaved, in the editor, under its name.
  await expect(page.locator('.card-title', { hasText: 'to-cold' })).toBeVisible()
  await expect(page.getByText('Unsaved changes')).toBeVisible()
})
