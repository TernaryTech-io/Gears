import { expect, test, type Page, type Route } from '@playwright/test'

// An External Database's connection, in the Data Sources wizard: Details fills the database's own
// fields and builds the connection string (Test sends it), Connection string shows it to change
// as it is, and a string pasted there is read back into the fields. A small fake Gears server
// answers here.

const at = '2026-12-15T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const project = { id: 'p1', name: 'Project Tracker', slug: 'project-tracker', description: null, rootNamespace: 'ProjectTracker', provider: 'Sqlite', role: 'Owner', created: at }

async function serve(page: Page, tested: string[]) {
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, project)
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/app-builder') return json(route, { hasApplication: true })
    if (path === '/api/projects/p1/environments/development/vault') return json(route, { available: true, message: null, secrets: [] })
    if (path === '/api/projects/p1/environments/development/data-sources/test-connection') {
      tested.push(route.request().postDataJSON().connectionString)
      return json(route, { database: 'crm', serverVersion: '17.2', milliseconds: 12 })
    }
    return json(route, route.request().method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1280, height: 1000 })
  page.setDefaultTimeout(15_000)
}

test('An External Database\'s connection is filled in as details, and a pasted string is read back into them', async ({ page }) => {
  const tested: string[] = []
  await serve(page, tested)
  await page.goto('/projects/p1/sources?new=1')
  await page.getByText('External Database', { exact: true }).click()
  await page.getByText('PostgreSQL', { exact: true }).click()
  await page.getByRole('button', { name: 'Next', exact: true }).click()

  // Details: nothing to test until the required fields are in.
  const testButton = page.getByRole('button', { name: 'Test connection' })
  await expect(testButton).toBeDisabled()
  await page.getByLabel('Host').fill('crm.example.com')
  await page.getByLabel('Port').fill('5433')
  await expect(page.getByText('Connection string: fill in the required fields')).toBeVisible()
  await page.getByLabel('Database', { exact: true }).fill('crm')
  await page.getByLabel('Username').fill('gears_reader')
  await page.getByLabel('Password').fill('s3cret;x')
  // The password is hidden in the string shown, but sent whole.
  await expect(page.locator('.connection-string')).toHaveText('Host=crm.example.com;Port=5433;Database=crm;Username=gears_reader;Password=****')
  await testButton.click()
  await expect(page.getByText('Connected to crm in 12 ms.')).toBeVisible()
  expect(tested).toEqual(['Host=crm.example.com;Port=5433;Database=crm;Username=gears_reader;Password="s3cret;x"'])
  await expect(page.getByRole('button', { name: 'Next', exact: true })).toBeEnabled()

  // Connection string: the one the details make, to change as it is; and back to the details.
  await page.getByRole('tab', { name: 'Connection string' }).click()
  const pasted = page.getByLabel('Connection string')
  await expect(pasted).toHaveValue('Host=crm.example.com;Port=5433;Database=crm;Username=gears_reader;Password="s3cret;x"')
  await pasted.fill('Host=db.internal;Database=sales;Username=pat;SSL Mode=Require;Timeout=30')
  await page.getByRole('tab', { name: 'Details' }).click()
  await expect(page.getByLabel('Host')).toHaveValue('db.internal')
  await expect(page.getByLabel('Database', { exact: true })).toHaveValue('sales')
  await expect(page.getByLabel('Other options')).toHaveValue('Timeout=30')
  await expect(page.locator('.connection-string')).toHaveText('Host=db.internal;Database=sales;Username=pat;SSL Mode=Require;Timeout=30')
})

test('Snowflake and Azure Cosmos DB have their own details', async ({ page }) => {
  const tested: string[] = []
  await serve(page, tested)
  await page.goto('/projects/p1/sources?new=1')
  await page.getByText('External Database', { exact: true }).click()
  await page.getByText('Snowflake', { exact: true }).click()
  await page.getByRole('button', { name: 'Next', exact: true }).click()
  await page.getByLabel('Account', { exact: true }).fill('myorg-crm')
  await page.getByLabel('User', { exact: true }).fill('GEARS_READER')
  await page.getByLabel('Password').fill('pw')
  await page.getByLabel('Database', { exact: true }).fill('CRM')
  await page.getByLabel('Warehouse').fill('REPORTING')
  await page.getByRole('button', { name: 'Test connection' }).click()
  await expect.poll(() => tested).toEqual(['account=myorg-crm;user=GEARS_READER;password=pw;db=CRM;warehouse=REPORTING'])

  await page.getByRole('button', { name: 'Back' }).click()
  await page.getByText('Azure Cosmos DB', { exact: true }).click()
  await page.getByRole('button', { name: 'Next', exact: true }).click()
  // A new database's form starts empty.
  await expect(page.getByLabel('Account endpoint')).toHaveValue('')
  await page.getByLabel('Account endpoint').fill('https://crm.documents.azure.com:443/')
  await page.getByLabel('Account key').fill('abc==')
  await page.getByLabel('Database', { exact: true }).fill('crm')
  await expect(page.locator('.connection-string')).toHaveText('AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey=****;Database=crm')
})
