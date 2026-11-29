import { expect, test, type Page, type Route } from '@playwright/test'

// Schema › Converters: a Converter's steps are tabs (Prepare the value, Read the value, Test the
// value); the culture's search finds a culture by its name (de-DE) as well as its language; a tab
// says how many of a save's problems are on it, and a save with problems opens the first one's tab.
// A small fake Gears server answers here.

const at = '2026-11-29T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const project = { id: 'p1', name: 'Project Tracker', slug: 'project-tracker', description: null, rootNamespace: 'ProjectTracker', provider: 'SqlLite', role: 'Owner', created: at }
const converter = {
  name: 'Date Converter', description: null, output: 'DateTime', replace: [], trim: true, culture: null,
  numberStyles: [], dateStyles: [], dateFormats: [], datePattern: 'yyyy-MMM-dd hh:mm:ss.fffffffff tt', extract: null, casing: null
}

async function serve(page: Page) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    const method = route.request().method()
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, project)
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/app-builder') return json(route, { hasApplication: true })
    if (path === '/api/converters/options') return json(route, {
      cultures: [{ name: 'de-DE', label: 'German (Germany)' }, { name: 'en-US', label: 'English (United States)' }, { name: 'fr-FR', label: 'French (France)' }],
      numberStyles: ['AllowThousands', 'AllowDecimalPoint'], dateStyles: ['AllowWhiteSpaces', 'AssumeUniversal']
    })
    if (path === '/api/projects/p1/converters/test') {
      const { values } = route.request().postDataJSON() as { values: string[] }
      return json(route, values.map(v => v === 'n/a'
        ? { input: v, success: false, value: null, problem: 'Not a date', steps: [] }
        : { input: v, success: true, value: '2026-11-29T10:00:00', problem: null, steps: [] }))
    }
    if (path === '/api/projects/p1/converters' && method === 'PUT')
      return json(route, { error: 'invalid_converters', title: 'Some Converters have problems.', issues: [{ path: 'converters[0].datePattern', message: 'The pattern has too many f\'s.' }] }, 400)
    if (path === '/api/projects/p1/converters') return json(route, { commit: 'abc', converters: [converter], uses: [] })
    return json(route, [])
  })
  await page.setViewportSize({ width: 1280, height: 900 })
  page.setDefaultTimeout(15_000)
}

test('A Converter\'s steps are tabs, and its culture is found by its name', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/converters')

  const tabs = page.getByRole('tab')
  await expect(tabs).toHaveText(['Prepare the value', 'Read the value', 'Test the value'])
  await expect(page.getByText('Trim white space at the ends')).toBeVisible()
  await expect(page.getByText('Date pattern')).toHaveCount(0)

  await page.getByRole('tab', { name: 'Read the value' }).click()
  await expect(page.getByText('Trim white space at the ends')).toHaveCount(0)
  await expect(page.getByText('Date pattern')).toBeVisible()

  // The culture, by its name.
  const culture = page.getByRole('button', { name: 'Culture' })
  await expect(culture).toHaveText('Invariant')
  await culture.click()
  await page.getByRole('searchbox', { name: 'Search the options' }).fill('de-de')
  const options = page.locator('.t-select-menu-panel.show').getByRole('option')
  await expect(options).toHaveText(['German (Germany) · de-DE'])
  await options.first().click()
  await expect(culture).toHaveText('German (Germany) · de-DE')

  // A sample that fails says so on its tab.
  await page.getByRole('tab', { name: 'Test the value' }).click()
  await page.getByLabel('Sample values').fill('2026-Nov-29 10:00:00.000000000 AM\nn/a')
  await expect(page.getByText('1 of 2 converted')).toBeVisible()
  await expect(page.getByRole('tab', { name: /Test the value/ })).toContainText('1 failed')
  await page.screenshot({ path: test.info().outputPath('converters.png') })
})

test('A save with problems opens the tab of the first, which counts them', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/converters')
  await page.getByLabel('Name').fill('Dates')
  await page.getByRole('button', { name: 'Save', exact: true }).click()

  await expect(page.getByText('Some Converters have problems. Nothing was saved.')).toBeVisible()
  await expect(page.getByRole('tab', { name: /Read the value/ })).toHaveAttribute('aria-selected', 'true')
  await expect(page.getByRole('tab', { name: /Read the value/ })).toContainText('1')
  await expect(page.getByText('The pattern has too many f\'s.')).toBeVisible()
})
