import { expect, test, type Page } from '@playwright/test'

// The Page Builder's canvas (App-Design-Plan.md, phases 2 to 5): it draws the page with the app's
// own components, in its stacks and columns, so each component takes the same place as in the app
// (on a desktop, a tablet and a phone), and editing still works on it.

type Device = 'desktop' | 'tablet' | 'phone'

async function open(page: Page, builder: boolean, density = 'comfortable', width = 1440, device: Device = 'desktop') {
  await page.setViewportSize({ width, height: builder ? 9000 : 900 })
  await page.goto(`/kitchen-sink?density=${density}${builder ? `&builder=1&device=${device}` : ''}`)
  await page.waitForLoadState('networkidle')
  await page.locator(builder ? '.page-sheet .builder-item' : '.rt-main .rt-stack-item').first().waitFor()
  await page.waitForTimeout(1000)
  // The canvas scrolls inside its frame: a window as tall as the whole page shows it all.
  if (builder) {
    const tall = await page.evaluate(() => document.querySelector('.canvas-zoom')!.scrollHeight)
    // Drawn again at that size: a table draws the rows it can see.
    await page.setViewportSize({ width, height: Math.ceil(tall) + 400 })
    await page.reload()
    await page.waitForLoadState('networkidle')
    await page.waitForTimeout(1000)
  }
}

/** The page's stack: the app's, or the canvas's. */
const rootOf = (builder: boolean) => (builder ? '.page-sheet > .stack-surface' : '.rt-main > .rt-stack')

/**
 * Each component on the page and in its Columns' columns: its place as a share of the page's
 * width, and its height in px, once they've stopped changing (a slider's plugin, a table's rows,
 * arrive late).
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
  return page.evaluate(([builder, root]) => {
    const stack = document.querySelector<HTMLElement>(root as string)!
    const g = stack.getBoundingClientRect()
    const items = [...stack.querySelectorAll<HTMLElement>(builder
      ? ':scope > .builder-item, .rt-column > .stack-surface > .builder-item'
      : ':scope > .rt-stack-item, .rt-column > .rt-stack > .rt-stack-item')]
    return Object.fromEntries(items.map(c => {
      const r = c.getBoundingClientRect()
      return [c.dataset.componentId!, { x: (r.left - g.left) / g.width, y: Math.round(r.top - g.top), w: r.width / g.width, h: Math.round(r.height), inColumn: !!c.closest('.rt-column') }]
    }))
  }, [builder, rootOf(builder)] as const)
}

const pageWidth = (page: Page, builder: boolean) =>
  page.evaluate(root => document.querySelector<HTMLElement>(root)!.getBoundingClientRect().width, rootOf(builder))

/**
 * Each component's place in the app and on the canvas (at a device's width), with the app's
 * window made as wide as gives its page the canvas's width (text wraps the same, so heights can
 * be held side by side). The window's width is found in two goes: the app's frame changes with it
 * (its menu folds away on a phone).
 */
async function both(page: Page, density: string, device: Device = 'desktop') {
  await open(page, true, density, 1440, device)
  const canvas = await places(page, true)
  const wanted = await pageWidth(page, true)
  let width = 1440
  for (let i = 0; i < 6; i++) {
    await open(page, false, density, width)
    const off = wanted - await pageWidth(page, false)
    if (Math.abs(off) < 1) break
    width = Math.round(width + off)
  }
  const app = await places(page, false)
  expect(Object.keys(canvas).sort()).toEqual(Object.keys(app).sort())
  return Object.entries(app).map(([id, a]) => ({ id, a, c: canvas[id]! }))
}

const differences = (found: Awaited<ReturnType<typeof both>>) => found.flatMap(({ id, a, c }) => [
  ...(Math.abs(a.x - c.x) > 0.005 || Math.abs(a.w - c.w) > 0.005
    ? [`${id}: across ${a.x.toFixed(3)}+${a.w.toFixed(3)} in the app, ${c.x.toFixed(3)}+${c.w.toFixed(3)} on the canvas`] : []),
  ...(Math.abs(a.y - c.y) > 2 ? [`${id}: ${a.y} px down in the app, ${c.y} on the canvas`] : []),
  ...(Math.abs(a.h - c.h) > 1 ? [`${id}: ${a.h} px high in the app, ${c.h} on the canvas`] : [])
])

for (const density of ['compact', 'comfortable', 'spacious']) {
  // Its place and height: the canvas draws the app's components in the app's stacks and columns,
  // so they match to the pixel.
  test(`${density}: each component takes the same place on the canvas as in the app`, async ({ page }) => {
    const differ = differences(await both(page, density))
    expect(differ, differ.join('; ')).toEqual([])
  })
}

// On a tablet and a phone, the Columns take those devices' widths, on the canvas (its device
// switch) as in the app (a window that wide).
for (const device of ['tablet', 'phone'] as const) {
  test(`on a ${device}, each component takes the same place on the canvas as in the app`, async ({ page }) => {
    const found = await both(page, 'comfortable', device)
    const differ = differences(found)
    expect(differ, differ.join('; ')).toEqual([])
    // On a phone each column is the full width; on a tablet the narrow ones are two to a row. (One
    // alone on the page keeps its own width.)
    const widths = new Set(found.filter(f => f.a.inColumn).map(f => Math.round(f.a.w * 12)))
    expect([...widths].sort((a, b) => a - b)).toEqual(device === 'phone' ? [12] : [6, 12])
  })
}

test.describe('editing on the canvas', () => {
  test.beforeEach(async ({ page }) => open(page, true))

  test('a click selects a component, and one inside a container', async ({ page }) => {
    const container = page.locator('.builder-item[data-component-id^="container"]')
    // What's inside takes no clicks; the click lands on the component's place.
    await container.click({ position: { x: 40, y: 20 } })
    await expect(container).toHaveClass(/selected/)
    const inner = container.locator('.builder-item').first()
    await inner.click({ position: { x: 20, y: 20 } })
    await expect(inner).toHaveClass(/selected/)
    await expect(container).not.toHaveClass(/selected/)
  })

  test("a stepped container's steps choose the step being edited", async ({ page }) => {
    const stepped = page.locator('.builder-item[data-component-id^="steppedContainer"]')
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(3)
    await stepped.locator('.step-indicator li').nth(1).locator('button').click()
    // Step 2 is empty: its surface invites a drop.
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(0)
    await expect(stepped.locator('.grid-empty')).toBeVisible()
    await stepped.getByRole('button', { name: 'Previous' }).click()
    await expect(stepped.locator('.grid-surface .builder-item')).toHaveCount(3)
  })

  test("a collapsible container's header sets whether it starts folded", async ({ page }) => {
    const collapsible = page.locator('.builder-item[data-component-id^="collapsibleContainer"]')
    await expect(collapsible.locator('.grid-surface')).toHaveCount(1)
    await collapsible.locator('.rt-toggle').click()
    await expect(collapsible.locator('.grid-surface')).toHaveCount(0)
    await collapsible.locator('.rt-toggle').click()
    await expect(collapsible.locator('.grid-surface')).toHaveCount(1)
  })

  test("a component dropped low in a container that fits its content goes in it, at the top", async ({ page }) => {
    const stepped = page.locator('.builder-item[data-component-id^="steppedContainer"]')
    // Step 2 is empty.
    await stepped.locator('.step-indicator li').nth(1).locator('button').click()
    const body = (await stepped.locator('.grid-frame').boundingBox())!
    // The page's own Button, in a column of its last Columns.
    const item = page.locator('.rt-column > .stack-surface > .builder-item[data-component-id^="button"]').first()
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

  test('a component is dragged into the next column', async ({ page }) => {
    const item = page.locator('.rt-column > .stack-surface > .builder-item[data-component-id^="button"]').first()
    const id = await item.getAttribute('data-component-id')
    const column = () => page.locator(`.builder-item[data-component-id="${id}"]`).evaluate(e => e.closest<HTMLElement>('.rt-column')!.dataset.column)
    const was = await column()
    await item.scrollIntoViewIfNeeded()
    const before = (await item.boundingBox())!
    const next = (await item.locator('xpath=ancestor::div[contains(@class, "rt-column")][1]/following-sibling::div[1]').boundingBox())!
    await page.mouse.move(before.x + 20, before.y + 10)
    await page.mouse.down()
    await page.mouse.move(before.x + 60, before.y + 10, { steps: 6 })
    // Into the next column, below what's in it.
    await page.mouse.move(next.x + next.width / 2, next.y + next.height - 4, { steps: 10 })
    await page.mouse.up()
    expect(await column()).not.toBe(was)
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
