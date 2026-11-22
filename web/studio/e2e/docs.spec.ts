import { readFileSync } from 'node:fs'
import { expect, test, type Page } from '@playwright/test'

// The API documentation page (Api-Documentation-Plan.md, step 4), on a fixed document:
// e2e/fixtures/openapi.json, the shop that OpenApiBuilderTests builds (it fails when this file is
// out of date). No Gears server is needed: the page's reads are answered here.

const spec = readFileSync(new URL('./fixtures/openapi.json', import.meta.url), 'utf8')
const densities = ['compact', 'comfortable', 'spacious'] as const
const modes = ['light', 'dark'] as const

/** Answers the published document (or 404), and the members' copy for project p1. */
async function serve(page: Page, published = true) {
  await page.route('**/docs/development/online-shop/openapi.json', route => published
    ? route.fulfill({ status: 200, contentType: 'application/json', body: spec, headers: { 'Last-Modified': 'Sat, 31 Jan 2026 09:30:00 GMT' } })
    : route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, error: 'not_found', title: 'No API documentation is published here.' }) }))
  await page.route('**/api/projects/p1/environments/development/api-docs', route => route.fulfill({
    status: 200, contentType: 'application/json',
    body: JSON.stringify({
      published: false, address: '/docs/development/online-shop', commit: '0123456789abcdef', release: 'v3',
      builtAt: '2026-01-31T09:30:00', reason: 'requested', hash: 'abc', spec: JSON.parse(spec)
    })
  }))
}

async function open(page: Page, path: string, mode = 'light', width = 1440) {
  await page.setViewportSize({ width, height: 1000 })
  await page.addInitScript(m => localStorage.setItem('gears-color-mode', m), mode)
  await page.goto(path)
  await page.locator('.docs-page').waitFor()
  await page.evaluate(() => document.fonts.ready)
}

test('it lists each data source\'s models, and opens and links endpoints', async ({ page }) => {
  await serve(page)
  await open(page, '/docs/development/online-shop#create-product')

  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Online Shop API')
  await expect(page.locator('.docs-nav .t-panel-list-heading')).toHaveText(['Online Shop', 'CRM Database', 'Suppliers'])
  await expect(page.locator('.docs-nav .t-panel-list').first().locator('.t-panel-list-item')).toHaveText([/Customer/, /Product/, /Status/, /Files/])

  // The link opened its endpoint: the request body links to Product's properties, with an example.
  const create = page.locator('#create-product')
  await expect(create.locator('#create-product-body')).toBeVisible()
  await expect(create.getByRole('link', { name: 'Product\'s properties' }).first()).toHaveAttribute('href', '#product')
  await expect(create.locator('.t-code').first()).toContainText('"name": "Example name"')
  await expect(create.getByText('409', { exact: true })).toBeVisible()

  // An endpoint opens in place; a property with properties of its own opens a level deeper.
  const query = page.locator('#query-product')
  await query.getByRole('button', { name: /\/online-shop\/product\/query/ }).click()
  await expect(query.getByRole('region', { name: /request body/ })).toBeVisible()
  await query.getByRole('button', { name: 'Open filter' }).click()
  await expect(query.locator('.docs-schema-name', { hasText: 'logic' })).toBeVisible()

  // A model chosen on the left is scrolled to.
  await page.locator('.docs-nav').getByRole('button', { name: /Supplier/ }).click()
  await expect(page.locator('#supplier')).toBeInViewport()

  // The search keeps the matching endpoints.
  await page.locator('.docs-nav').getByPlaceholder('Search endpoints').fill('upsert')
  await expect(page.locator('.docs-model:not(#errors)')).toHaveCount(3)
  await expect(page.locator('.docs-operation')).toHaveCount(3)

  // The downloads are the published files.
  await expect(page.getByRole('link', { name: 'Download openapi.json' })).toHaveAttribute('href', '/docs/development/online-shop/openapi.json')
  await expect(page.getByRole('link', { name: 'Download openapi.yaml' })).toHaveAttribute('href', '/docs/development/online-shop/openapi.yaml')
})

test('a member reads it before it\'s published; anyone else is told it isn\'t there', async ({ page }) => {
  await serve(page, false)
  await open(page, '/docs/development/online-shop?project=p1')
  await expect(page.getByText('Not published')).toBeVisible()
  await expect(page.getByRole('link', { name: 'Download openapi.json' })).toHaveAttribute('href', '/api/projects/p1/environments/development/api-docs/openapi.json')

  await page.goto('/docs/development/online-shop')
  await expect(page.getByText('No API documentation is published here.')).toBeVisible()
})

test('on a phone, the models are a menu and nothing scrolls sideways', async ({ page }) => {
  await serve(page)
  await open(page, '/docs/development/online-shop#update-product', 'light', 390)
  await expect(page.locator('.docs-nav')).toBeHidden()
  await expect(page.getByRole('combobox', { name: 'Go to a model' }).or(page.getByLabel('Go to a model'))).toBeVisible()
  await expect(page.locator('#update-product-body')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0)
})

for (const density of densities) {
  for (const mode of modes) {
    test(`it looks right: ${density}, ${mode}`, async ({ page }) => {
      await serve(page)
      // Opened without a link, so nothing has scrolled; settled, so the first model is the current one.
      await open(page, `/docs/development/online-shop?density=${density}`, mode)
      await expect(page.locator('.docs-nav .t-panel-list-item.active')).toHaveText(/Customer/)
      await page.waitForTimeout(500)
      await expect(page).toHaveScreenshot(`docs-${density}-${mode}.png`)
      const create = page.locator('#create-product')
      await create.getByRole('button', { name: /Add a product/ }).click()
      await create.locator('#create-product-body').waitFor()
      await create.scrollIntoViewIfNeeded()
      await page.waitForTimeout(300)
      await expect(create).toHaveScreenshot(`docs-endpoint-${density}-${mode}.png`)
    })
  }
}
