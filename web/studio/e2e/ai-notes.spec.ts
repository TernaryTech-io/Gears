import { expect, test, type Route } from '@playwright/test'

// What the AI remembers (AI-Studio-Plan step 7): your notes on your Account, to add, change and
// delete; the AI's own marked as its. A small fake Gears server answers here; the notes are the
// server's (AiNotesTests, AiNotesServerTests).

const at = '2026-11-27T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('Your notes are yours to add, change and delete', async ({ page }) => {
  let notes = [{ id: 'n1', text: 'Pat likes short page titles.', about: 'me', updated: at, byAi: true, writtenBy: 'Pat' }]
  const sent: { method: string; path: string; body: unknown }[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat', isAdmin: false, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/ai/status') return json(route, { available: true, reason: null, model: 'claude-opus-5-5' })
    if (path.startsWith('/api/ai/notes')) {
      const body = request.postData() ? request.postDataJSON() : null
      sent.push({ method: request.method(), path, body })
      if (request.method() === 'POST') notes = [{ id: 'n2', text: body.text, about: 'me', updated: at, byAi: false, writtenBy: 'Pat' }, ...notes]
      if (request.method() === 'PUT') notes = notes.map(n => n.id === path.split('/').pop() ? { ...n, text: body.text, byAi: false } : n)
      if (request.method() === 'DELETE') { notes = notes.filter(n => n.id !== path.split('/').pop()); return route.fulfill({ status: 204 }) }
      return json(route, request.method() === 'GET' ? notes : notes[0])
    }
    return json(route, request.method() === 'GET' ? [] : {}, request.method() === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1280, height: 900 })
  page.setDefaultTimeout(15_000)
  await page.goto('/account')

  const card = page.getByTestId('ai-notes')
  await expect(card.getByText('What the AI remembers about you')).toBeVisible()
  await expect(card.getByText('Pat likes short page titles.')).toBeVisible()

  await card.getByRole('textbox', { name: 'A note to add' }).fill('Dates as 3 Dec 2026.')
  await card.getByRole('button', { name: 'Add' }).click()
  await expect(card.getByText('Dates as 3 Dec 2026.')).toBeVisible()

  await card.getByRole('button', { name: 'Change “Pat likes short page titles.”' }).click()
  await card.getByRole('textbox', { name: 'Note', exact: true }).fill('Pat likes two-word titles.')
  await card.getByRole('button', { name: 'Save' }).click()
  await expect(card.getByText('Pat likes two-word titles.')).toBeVisible()

  await card.getByRole('button', { name: 'Delete “Dates as 3 Dec 2026.”' }).click()
  await expect(card.getByText('Dates as 3 Dec 2026.')).toHaveCount(0)
  expect(sent.filter(s => s.method !== 'GET').map(s => `${s.method} ${s.path}`)).toEqual(['POST /api/ai/notes', 'PUT /api/ai/notes/n1', 'DELETE /api/ai/notes/n2'])
})
