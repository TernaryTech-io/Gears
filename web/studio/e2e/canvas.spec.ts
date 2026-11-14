import { expect, test, type Page } from '@playwright/test'

// The Page Builder's canvas (App-Design-Plan.md, phase 2): it draws the page with the app's own
// components, so each component takes the same place as in the app, and editing still works on it.

async function open(page: Page, builder: boolean, density = 'comfortable') {
  await page.setViewportSize({ width: 1440, height: builder ? 9000 : 900 })
  await page.goto(`/kitchen-sink?density=${density}${builder ? '&builder=1' : ''}`)
  await page.waitForLoadState('networkidle')
  await page.waitForTimeout(1000)
}

/** Each of the page's own components: its place as a share of the grid's width, and its height in px. */
async function places(page: Page, builder: boolean) {
  return page.evaluate(builder => {
    const grid = document.querySelector<HTMLElement>(builder ? '.page-sheet > .grid-surface' : '.rt-main > .rt-grid')!
    const g = grid.getBoundingClientRect()
    const cells = [...grid.querySelectorAll<HTMLElement>(builder ? ':scope > .builder-item' : ':scope > .rt-cell')]
    return Object.fromEntries(cells.map(c => {
      const r = c.getBoundingClientRect()
      return [c.dataset.componentId!, { x: (r.left - g.left) / g.width, w: r.width / g.width, h: Math.round(r.height) }]
    }))
  }, builder)
}

/** Each component's place in the app and on the canvas. */
async function both(page: Page, density: string) {
  await open(page, false, density)
  const app = await places(page, false)
  await open(page, true, density)
  const canvas = await places(page, true)
  expect(Object.keys(canvas).sort()).toEqual(Object.keys(app).sort())
  return Object.entries(app).map(([id, a]) => ({ id, a, c: canvas[id]! }))
}

for (const density of ['compact', 'comfortable', 'spacious']) {
  test(`${density}: each component takes the same columns on the canvas as in the app`, async ({ page }) => {
    const differ = (await both(page, density))
      .filter(({ a, c }) => Math.abs(a.x - c.x) > 0.005 || Math.abs(a.w - c.w) > 0.005)
      .map(({ id, a, c }) => `${id}: across ${a.x.toFixed(3)}+${a.w.toFixed(3)} in the app, ${c.x.toFixed(3)}+${c.w.toFixed(3)} on the canvas`)
    expect(differ, differ.join('; ')).toEqual([])
  })

  // In the app a row grows when what's in it needs more room; on the canvas a component's rows
  // are fixed (phase 4, the elastic grid, makes them the same). Expected to fail until then; it
  // lists them.
  test(`${density}: each component is as high on the canvas as in the app`, async ({ page }) => {
    test.fail(true, 'The canvas keeps rows fixed where the app grows them (App-Design-Plan.md, phase 4).')
    const differ = (await both(page, density))
      .filter(({ a, c }) => Math.abs(a.h - c.h) > 1)
      .map(({ id, a, c }) => `${id}: ${a.h} px high in the app, ${c.h} on the canvas`)
    test.info().annotations.push({ type: 'higher in the app', description: differ.join('; ') })
    expect(differ, differ.join('; ')).toEqual([])
  })
}

test.describe('editing on the canvas', () => {
  test.beforeEach(async ({ page }) => open(page, true))

  test('a click selects a component, and one inside a container', async ({ page }) => {
    const container = page.locator('.page-sheet > .grid-surface > .builder-item').first()
    // What's inside takes no clicks; the click lands on the component's place.
    await container.click({ position: { x: 40, y: 20 } })
    await expect(container).toHaveClass(/selected/)
    const inner = container.locator('.builder-item').first()
    await inner.click({ position: { x: 20, y: 20 } })
    await expect(inner).toHaveClass(/selected/)
    await expect(container).not.toHaveClass(/selected/)
  })

  test("a stepped container's steps choose the step being edited", async ({ page }) => {
    const stepped = page.locator('.builder-item:has(.step-indicator)').first()
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(3)
    await stepped.locator('.step-indicator li').nth(1).locator('button').click()
    // Step 2 is empty: its surface invites a drop.
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(0)
    await expect(stepped.locator('.grid-empty')).toBeVisible()
    await stepped.getByRole('button', { name: 'Previous' }).click()
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(3)
  })

  test("a collapsible container's header sets whether it starts folded", async ({ page }) => {
    const collapsible = page.locator('.builder-item:has(.rt-toggle)').first()
    await expect(collapsible.locator('.grid-surface')).toHaveCount(1)
    await collapsible.locator('.rt-toggle').click()
    await expect(collapsible.locator('.grid-surface')).toHaveCount(0)
    await collapsible.locator('.rt-toggle').click()
    await expect(collapsible.locator('.grid-surface')).toHaveCount(1)
  })

  test('a component is dragged to another place', async ({ page }) => {
    const item = page.locator('.page-sheet > .grid-surface > .builder-item[data-component-id^="button"]').first()
    const before = (await item.boundingBox())!
    await page.mouse.move(before.x + 20, before.y + 10)
    await page.mouse.down()
    await page.mouse.move(before.x + 120, before.y + 10, { steps: 8 })
    await page.mouse.move(before.x + 260, before.y + 10, { steps: 8 })
    await page.mouse.up()
    const after = (await item.boundingBox())!
    expect(after.x).toBeGreaterThan(before.x + 100)
  })
})

for (const density of ['compact', 'comfortable', 'spacious']) {
  test(`${density}: the canvas looks as it did`, async ({ page }) => {
    await open(page, true, density)
    await expect(page).toHaveScreenshot(`canvas-${density}.png`)
  })
}
