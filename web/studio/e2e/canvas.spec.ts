import { expect, test, type Page } from '@playwright/test'

// The Page Builder's canvas (App-Design-Plan.md, phase 2): it draws the page with the app's own
// components, so each component takes the same place as in the app, and editing still works on it.

async function open(page: Page, builder: boolean, density = 'comfortable', width = 1440) {
  await page.setViewportSize({ width, height: builder ? 9000 : 900 })
  await page.goto(`/kitchen-sink?density=${density}${builder ? '&builder=1' : ''}`)
  await page.waitForLoadState('networkidle')
  await page.locator(builder ? '.page-sheet .builder-item' : '.rt-main .rt-cell').first().waitFor()
  await page.waitForTimeout(1000)
  // The canvas scrolls inside its frame: a window as tall as the whole page shows it all.
  if (builder) {
    const tall = await page.evaluate(() => document.querySelector('.canvas-zoom')!.scrollHeight)
    // Drawn again at that size: a table draws the rows it can see.
    await page.setViewportSize({ width: 1440, height: Math.ceil(tall) + 400 })
    await page.reload()
    await page.waitForLoadState('networkidle')
    await page.waitForTimeout(1000)
  }
}

/**
 * Each of the page's own components: its place as a share of the grid's width, and its height in
 * px, once they've stopped changing (a slider's plugin, a table's rows, arrive late).
 */
async function places(page: Page, builder: boolean) {
  let last = ''
  for (let i = 0; i < 10; i++) {
    const now = JSON.stringify(await measure(page, builder))
    if (now === last) break
    last = now
    await page.waitForTimeout(500)
  }
  return JSON.parse(last) as Awaited<ReturnType<typeof measure>>
}
async function measure(page: Page, builder: boolean) {
  return page.evaluate(builder => {
    const grid = document.querySelector<HTMLElement>(builder ? '.page-sheet > .grid-frame > .grid-surface' : '.rt-main > .rt-grid')!
    const g = grid.getBoundingClientRect()
    const cells = [...grid.querySelectorAll<HTMLElement>(builder ? ':scope > .builder-item' : ':scope > .rt-cell')]
    return Object.fromEntries(cells.map(c => {
      const r = c.getBoundingClientRect()
      return [c.dataset.componentId!, { x: (r.left - g.left) / g.width, w: r.width / g.width, h: Math.round(r.height) }]
    }))
  }, builder)
}

const gridWidth = (page: Page, builder: boolean) =>
  page.evaluate(builder => document.querySelector<HTMLElement>(builder ? '.page-sheet > .grid-frame > .grid-surface' : '.rt-main > .rt-grid')!.getBoundingClientRect().width, builder)

/**
 * Each component's place in the app and on the canvas, with the app's window made as wide as
 * gives its grid the canvas's width (text wraps the same, so heights can be held side by side).
 */
async function both(page: Page, density: string) {
  await open(page, true, density)
  const canvas = await places(page, true)
  const wanted = await gridWidth(page, true)
  await open(page, false, density)
  const width = Math.round(1440 + wanted - await gridWidth(page, false))
  await open(page, false, density, width)
  const app = await places(page, false)
  expect(Object.keys(canvas).sort()).toEqual(Object.keys(app).sort())
  return Object.entries(app).map(([id, a]) => ({ id, a, c: canvas[id]! }))
}

for (const density of ['compact', 'comfortable', 'spacious']) {
  // Its columns, and its height: the canvas's grid is the app's, its rows growing with what's in
  // them (phase 3), so they match to the pixel.
  test(`${density}: each component takes the same place on the canvas as in the app`, async ({ page }) => {
    const differ = (await both(page, density)).flatMap(({ id, a, c }) => [
      ...(Math.abs(a.x - c.x) > 0.005 || Math.abs(a.w - c.w) > 0.005
        ? [`${id}: across ${a.x.toFixed(3)}+${a.w.toFixed(3)} in the app, ${c.x.toFixed(3)}+${c.w.toFixed(3)} on the canvas`] : []),
      ...(Math.abs(a.h - c.h) > 1 ? [`${id}: ${a.h} px high in the app, ${c.h} on the canvas`] : [])
    ])
    expect(differ, differ.join('; ')).toEqual([])
  })
}

test.describe('editing on the canvas', () => {
  test.beforeEach(async ({ page }) => open(page, true))

  test('a click selects a component, and one inside a container', async ({ page }) => {
    const container = page.locator('.page-sheet > .grid-frame > .grid-surface > .builder-item').first()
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

  test("a component dropped low in a container that fits its content goes in it, at the top", async ({ page }) => {
    const stepped = page.locator('.builder-item:has(.step-indicator)').first()
    // Step 2 is empty.
    await stepped.locator('.step-indicator li').nth(1).locator('button').click()
    const body = (await stepped.locator('.grid-frame').boundingBox())!
    const item = page.locator('.page-sheet > .grid-frame > .grid-surface > .builder-item[data-component-id^="button"]').first()
    const id = await item.getAttribute('data-component-id')
    await item.scrollIntoViewIfNeeded()
    const from = (await item.boundingBox())!
    await page.mouse.move(from.x + 10, from.y + 10)
    await page.mouse.down()
    await page.mouse.move(from.x + 40, from.y + 40, { steps: 5 })
    // Near the bottom of the step's body, well below where its (empty) grid's rows end.
    await page.mouse.move(body.x + 20, body.y + body.height - 12, { steps: 12 })
    await page.mouse.up()
    const placed = stepped.locator(`.builder-item[data-component-id="${id}"]`)
    await expect(placed).toHaveCount(1)
    expect(await placed.evaluate(e => (e as HTMLElement).style.gridRow)).toMatch(/^1 /)
  })

  test('a component is dragged to another place', async ({ page }) => {
    const item = page.locator('.page-sheet > .grid-frame > .grid-surface > .builder-item[data-component-id^="button"]').first()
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
    // A canvas some 11,000 px tall takes a while to picture twice over.
    test.setTimeout(240_000)
    await open(page, true, density)
    await expect(page).toHaveScreenshot(`canvas-${density}.png`)
  })
}
