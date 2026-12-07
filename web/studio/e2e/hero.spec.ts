import { readFileSync } from 'node:fs'
import { expect, test, type Page, type Route } from '@playwright/test'

// The Hero component: slides one at a time, each a container on its own background, fading from
// one to the next. In the app: Full width out to the page wrapper's edges, dots and arrows, a
// click handler for one slide (and none from a button on it), and Auto play going round. In the
// Page Builder: the slides in the inspector, the dots choosing the slide edited on the canvas, a
// slide's background, and the width fixed at 12. A small fake Gears server answers here.

const at = '2026-12-06T10:00:00Z'
const catalog = readFileSync(new URL('../src/kitchen-sink/catalog.json', import.meta.url), 'utf8')
const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
const text = (id: string, value: string) => ({ id, type: 'text', name: id, layout: { x: 0, y: 0, w: 12, h: 5 }, props: { value } })
const slides = [
  { id: 'welcome', label: 'Welcome', background: 'color', color: '#1d4ed8' },
  { id: 'tour', label: 'Tour', background: 'image', image: { from: 'url', name: null, url: '/pictures/tour.svg' }, fade: 'bottom' }
]
const hero = (props: Record<string, unknown>, events: unknown[] = []) => ({
  id: 'h', type: 'hero', name: 'banner', layout: { x: 0, y: 0, w: 12, h: 40 }, props: { slides, ...props }, events,
  slots: {
    welcome: [text('welcomeText', '# Welcome aboard')],
    tour: [text('tourText', 'Take the tour'), { id: 'b', type: 'button', name: 'tourButton', layout: { x: 0, y: 0, w: 3, h: 5 }, props: { label: 'Not now' } }]
  }
})
const home = {
  name: 'Home', props: { title: 'Home', maxWidth: '900px' },
  components: [
    hero({ fullWidth: true, showArrows: true }, [{ id: 'go', event: 'click', source: 'tour', action: 'goTo', params: { page: 'Tour', values: {} } }]),
    text('shownText', 'Shown: {{ banner.slide }}')
  ]
}
const show = { name: 'Show', props: { title: 'Show', header: false }, components: [hero({ autoPlay: true, interval: 1 })] }
const bare = { name: 'Bare', props: { title: 'Bare', header: false }, components: [hero({ fullWidth: true }), text('afterText', 'After the hero')] }
const tour = { name: 'Tour', props: { title: 'The tour' }, components: [] }

async function serve(page: Page, saved: unknown[] = []) {
  await page.route(url => url.pathname.startsWith('/api/') || url.pathname.startsWith('/pictures/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path.startsWith('/pictures/')) return route.fulfill({ status: 200, contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>' })
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Builder', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Agency', slug: 'agency', description: null, rootNamespace: 'Agency', provider: 'SqlLite', role: 'Owner', created: at, stub: 'agency' })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/page-builder/components') return route.fulfill({ status: 200, contentType: 'application/json', body: catalog })
    if (path === '/api/projects/p1/app-stub') return json(route, { stub: 'agency' })
    if (path === '/api/projects/p1/environments/development/runtime')
      return json(route, {
        environment: 'development', commit: 'abc', role: 'Owner', models: [], pages: [home, show, tour, bare], modules: [], groups: [], footer: null, files: null, resultLimit: 2000,
        app: { kind: 'development', status: 'Running', commit: 'abc', started: at, message: null, wanted: true, address: 'http://localhost', stub: 'agency' },
        builder: { commit: 'abc', hasApplication: true, theme: {}, logo: false, frameDomains: null,
          navigation: { menu: [{ name: 'Home', children: [] }, { name: 'Show', children: [] }, { name: 'Tour', children: [] }], hidden: [], access: {}, files: null } }
      })
    // The Page Builder's.
    if (path === '/api/projects/p1/page-builder/data') return json(route, { sources: [], queries: [] })
    if (path === '/api/projects/p1/pages/Home' && request.method() === 'PUT') {
      const body = request.postDataJSON()
      saved.push(body.page)
      return json(route, { commit: 'def', pages: [body.page], issues: [] })
    }
    if (path === '/api/projects/p1/pages') return json(route, { commit: 'abc', pages: [home], issues: [] })
    if (path === '/api/projects/p1/pages/Home') return json(route, { commit: 'abc', page: home })
    if (path === '/api/projects/p1/modules') return json(route, { commit: 'abc', modules: [], issues: [] })
    if (path === '/api/projects/p1/footer') return json(route, { commit: 'abc', footer: null, issues: [] })
    if (path === '/api/projects/p1/app-builder')
      return json(route, { commit: 'abc', hasApplication: true, theme: {}, navigation: { menu: [], hidden: [], access: {} }, logo: false, frameDomains: null })
    return json(route, request.method() === 'GET' ? [] : {})
  })
  await page.setViewportSize({ width: 1600, height: 1000 })
  page.setDefaultTimeout(15_000)
}

test('In the app, a hero reaches the edges, moves between its slides, and a slide\'s click goes to a page', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/app/development/Home')
  const banner = page.getByRole('region', { name: 'banner' })
  await expect(banner.getByText('Welcome aboard')).toBeVisible()
  await expect(page.getByText('Shown: welcome')).toBeVisible()
  await expect(page.locator('.page-header')).toHaveCount(1)
  await expect(banner.getByRole('group', { name: 'Welcome (1 of 2)' })).toHaveCSS('background-color', 'rgb(29, 78, 216)')

  // Full width: the page wrapper's edges, though the page is 900px wide in the theme's container.
  const wrapper = (await page.locator('.page-wrapper').boundingBox())!
  const box = (await banner.boundingBox())!
  expect(Math.abs(box.x - wrapper.x)).toBeLessThanOrEqual(1)
  expect(Math.abs(box.width - wrapper.width)).toBeLessThanOrEqual(1)
  // Its content stays where the page's is, as the footer's.
  const content = (await page.getByText('Shown: welcome').boundingBox())!
  expect(Math.abs((await banner.getByText('Welcome aboard').boundingBox())!.x - content.x)).toBeLessThanOrEqual(24)

  // A dot shows its slide: its picture, its fade, its components.
  await banner.getByRole('button', { name: 'Tour' }).click()
  await expect(page.getByText('Shown: tour')).toBeVisible()
  const tour = banner.getByRole('group', { name: 'Tour (2 of 2)' })
  await expect(tour).toHaveCSS('background-image', /pictures\/tour\.svg/)
  await expect(tour.locator('.rt-hero-fade')).toHaveCSS('background-image', /linear-gradient/)
  await expect(banner.getByRole('group', { name: 'Welcome (1 of 2)' })).toHaveCount(0)
  // The arrows go round: after the last, the first.
  await banner.getByRole('button', { name: 'Next slide' }).click()
  await expect(page.getByText('Shown: welcome')).toBeVisible()
  await banner.getByRole('button', { name: 'Previous slide' }).click()
  await expect(page.getByText('Shown: tour')).toBeVisible()

  // A button on the slide isn't the slide's click; the slide itself is, and goes to the Tour page.
  await tour.getByRole('button', { name: 'Not now' }).click()
  await expect(page).toHaveURL(/\/Home$/)
  // The Welcome slide has no handler of its own.
  await tour.getByText('Take the tour').click()
  await expect(page).toHaveURL(/\/Tour$/)
})

test('First on a page without its header, a full-width hero reaches up to the navigation', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/app/development/Bare')
  const banner = page.getByRole('region', { name: 'banner' })
  await expect(banner.getByText('Welcome aboard')).toBeVisible()
  await expect(page.locator('.page-header')).toHaveCount(0)
  const wrapper = (await page.locator('.page-wrapper').boundingBox())!
  const box = (await banner.boundingBox())!
  expect(Math.abs(box.y - wrapper.y)).toBeLessThanOrEqual(1)
  // Its content and what's under it stay where they were.
  expect((await banner.getByText('Welcome aboard').boundingBox())!.y).toBeGreaterThan(box.y + 20)
  expect((await page.getByText('After the hero').boundingBox())!.y).toBeGreaterThanOrEqual(box.y + box.height)
})

test('Auto play moves on by itself, going round, and waits while the pointer is on the hero', async ({ page }) => {
  await serve(page)
  await page.goto('/projects/p1/app/development/Show')
  const banner = page.getByRole('region', { name: 'banner' })
  await expect(banner.getByText('Welcome aboard')).toBeVisible()
  // The page turns its header off.
  await expect(page.locator('.page-header')).toHaveCount(0)
  // Not full width: in the page.
  expect((await banner.boundingBox())!.x).toBeGreaterThan((await page.locator('.page-wrapper').boundingBox())!.x + 4)
  await expect(banner.getByText('Take the tour')).toBeVisible({ timeout: 4000 })
  await expect(banner.getByText('Welcome aboard')).toBeVisible({ timeout: 4000 })

  // With the pointer on it, it stays on the slide it's on.
  const box = (await banner.boundingBox())!
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
  const dot = banner.locator('.rt-hero-dots button.active')
  const on = await dot.getAttribute('aria-label')
  await page.waitForTimeout(2500)
  await expect(dot).toHaveAttribute('aria-label', on!)
  // Away from it, it moves on again.
  await page.mouse.move(0, 0)
  await expect(dot).not.toHaveAttribute('aria-label', on!, { timeout: 4000 })
})

test('In the Page Builder, the dots choose the slide edited, and a slide takes a background', async ({ page }) => {
  const saved: unknown[] = []
  await serve(page, saved)
  await page.goto('/projects/p1/pages?page=Home')
  const banner = page.locator('.builder-item[data-component-id="h"]')
  await expect(banner.getByText('Welcome aboard')).toBeVisible()

  // Choosing the hero: its slides in the inspector, and its width fixed.
  await page.getByRole('tab', { name: 'Outline' }).click()
  await page.locator('.outline').getByText('banner', { exact: true }).click()
  await page.getByRole('tab', { name: 'Properties' }).click()
  await expect(page.getByRole('textbox', { name: 'Slide 1 label' })).toHaveValue('Welcome')
  await expect(page.locator('#place-width')).toBeDisabled()

  // A dot on the canvas shows the slide there, and opens it in the inspector.
  await banner.getByRole('button', { name: 'Tour' }).click()
  await expect(banner.getByText('Take the tour')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Show Tour on the canvas' })).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByRole('combobox', { name: 'Tour background' }).locator('option:checked')).toHaveText('Picture')

  // A new slide is shown, empty, and given a color.
  await page.getByRole('button', { name: 'Add a slide' }).click()
  await expect(banner.getByRole('group', { name: /^Slide 3 \(3 of 3\)$/ })).toBeVisible()
  await page.getByRole('combobox', { name: 'Slide 3 background' }).selectOption({ label: 'Color' })
  await expect(banner.getByRole('group', { name: /^Slide 3/ })).toHaveCSS('background-color', /^(?!rgba\(0, 0, 0, 0\)).+/)

  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect.poll(() => saved.length).toBe(1)
  const savedHero = (saved[0] as { components: { id: string; layout: { w: number }; props: { slides: Record<string, unknown>[] } }[] }).components.find(c => c.id === 'h')!
  expect(savedHero.layout.w).toBe(12)
  expect(savedHero.props.slides).toHaveLength(3)
  expect(savedHero.props.slides[2]).toMatchObject({ label: 'Slide 3', background: 'color', color: 'primary' })
  expect(savedHero.props.slides[1]).toEqual(slides[1])
})
