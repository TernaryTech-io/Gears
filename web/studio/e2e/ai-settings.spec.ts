import { expect, test, type Route } from '@playwright/test'

// Administration › AI (AI-Studio-Plan step 1): the install's provider. The form is tested as it is
// (saved or not), the key goes once and never comes back (empty keeps it), and this month's use is
// shown against the limit. A small fake Gears server answers here; the provider and the SDKs are
// the server's (GearsAiTests).

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('The AI provider is tested, saved with a key that never comes back, and its use is shown', async ({ page }) => {
  let saved: Record<string, unknown> | null = null
  let tested: Record<string, unknown> | null = null
  let settings = { enabled: false, protocol: 'Messages', baseAddress: null, hasKey: false, model: '', maxOutputTokens: null, access: 'Builders', monthlyTokenLimit: null }
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat Admin', isAdmin: true, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/ai/settings' && request.method() === 'PUT') {
      saved = request.postDataJSON()
      const s = saved as typeof settings & { apiKey: string | null; clearKey: boolean }
      settings = { enabled: s.enabled, protocol: s.protocol, baseAddress: s.baseAddress, hasKey: !!s.apiKey || (settings.hasKey && !s.clearKey), model: s.model, maxOutputTokens: s.maxOutputTokens, access: s.access, monthlyTokenLimit: s.monthlyTokenLimit }
      return json(route, settings)
    }
    if (path === '/api/ai/settings') return json(route, settings)
    if (path === '/api/ai/test') {
      tested = request.postDataJSON().settings
      return json(route, { answered: true, calledTool: true, reply: 'The connection works.', model: 'claude-opus-5-5', inputTokens: 100, outputTokens: 18, milliseconds: 1400, problem: null })
    }
    if (path === '/api/ai/usage')
      return json(route, { from: '2026-11-01T00:00:00Z', requests: 2, inputTokens: 100, outputTokens: 18, limit: 1000000, users: [{ userName: 'Pat Admin', requests: 2, inputTokens: 100, outputTokens: 18 }] })
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1280, height: 900 })
  page.setDefaultTimeout(15_000)
  await page.goto('/ai')

  // Administration lists it.
  await expect(page.getByRole('link', { name: 'AI', exact: true })).toBeVisible()
  await expect(page.getByLabel('Base address', { exact: true })).toHaveAttribute('placeholder', 'https://api.anthropic.com')
  await page.getByText('Offer AI in the Studio').click()
  await page.getByLabel('API key', { exact: true }).fill('sk-ant-test')
  await page.getByLabel('Model', { exact: true }).fill('claude-opus-5-5')
  await page.getByLabel('Monthly limit', { exact: true }).fill('1,000,000')

  // Tested before it's saved: the form as it is.
  await page.getByRole('button', { name: 'Test the connection' }).click()
  await expect(page.getByText('Connected')).toBeVisible()
  await expect(page.getByText('claude-opus-5-5 called the tool and replied: “The connection works.”')).toBeVisible()
  expect(tested).toMatchObject({ protocol: 'Messages', apiKey: 'sk-ant-test', model: 'claude-opus-5-5', monthlyTokenLimit: 1000000, enabled: true })

  await page.getByRole('button', { name: 'Save' }).click()
  expect(saved).toEqual({ enabled: true, protocol: 'Messages', baseAddress: null, apiKey: 'sk-ant-test', model: 'claude-opus-5-5', maxOutputTokens: null, access: 'Builders', monthlyTokenLimit: 1000000, clearKey: false })
  // The key is saved, not shown: empty keeps it.
  await expect(page.getByLabel('API key', { exact: true })).toHaveValue('')
  await expect(page.getByText('Saved: empty keeps it.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled()

  // Chat Completions: its own address, and a key a local endpoint may not need.
  await page.getByLabel('API', { exact: true }).selectOption({ label: 'Chat Completions (OpenAI and compatible)' })
  await expect(page.getByLabel('Base address', { exact: true })).toHaveAttribute('placeholder', 'https://api.openai.com/v1')

  // This month's use, against the limit.
  await expect(page.getByTestId('ai-usage')).toContainText('2 requests, 118 tokens of 1,000,000')
  await expect(page.getByRole('cell', { name: 'Pat Admin' })).toBeVisible()
})
