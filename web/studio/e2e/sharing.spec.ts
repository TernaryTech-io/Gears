import { expect, test, type Page, type Route } from '@playwright/test'

// Project › Settings › File sharing (File-Viewer-Plan step 4): the public links switch (Builders),
// and the project's share links with Revoke. A small fake Gears server answers here; the links
// and their rules are the server's (FileShareServerTests).

const at = '2026-11-28T10:00:00Z'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

function link(id: string, fileName: string, isPublic: boolean, mine: boolean, extra: Record<string, unknown> = {}) {
  return {
    id, environment: 'development', fileId: `f-${id}`, fileName, public: isPublic, created: at, createdBy: mine ? 'Pat' : 'Sam', expires: isPublic ? '2026-12-05T10:00:00Z' : null,
    opens: 2, lastOpened: at, revoked: null, revokedBy: null, state: 'Active', mine, ...extra
  }
}

async function serve(page: Page, role: string) {
  const state = { publicLinks: true, shares: [link('s1', 'receipt.pdf', true, true), link('s2', 'policy.docx', false, false)] }
  const sent: string[] = []
  await page.route(url => url.pathname.startsWith('/api/'), async route => {
    const request = route.request()
    const method = request.method()
    const path = new URL(request.url()).pathname
    if (path === '/api/setup') return json(route, { complete: true, mode: 'Dev' })
    if (path === '/api/auth/me') return json(route, { id: 'u1', email: 'pat@example.com', name: 'Pat', isAdmin: false, disabled: false, mustChangePassword: false, hasPassword: true, externalLogins: [] })
    if (path === '/api/license') return json(route, { state: 'Valid', readOnly: false, growthBlocked: false, edition: 'Team', organization: 'Example', limits: null, usage: { projects: 1, builderSeats: 1, editorSeats: 0, viewers: 0, seats: 1 }, offline: false })
    if (path === '/api/projects/p1') return json(route, { id: 'p1', name: 'Expenses', slug: 'expenses', description: null, rootNamespace: 'Expenses', provider: 'SqlLite', role, created: at })
    if (path === '/api/projects/p1/environments')
      return json(route, [{ slug: 'development', name: 'Development', description: null, order: 0, configured: true, isDefault: true, connectionString: null, appliedCommit: 'abc', appliedAt: at, resultLimit: 2000 }])
    if (path === '/api/projects/p1/sharing') {
      if (method === 'PUT') {
        sent.push(`PUT sharing ${request.postDataJSON().publicLinks}`)
        state.publicLinks = request.postDataJSON().publicLinks
        state.shares = state.shares.map(s => (s.public && s.state !== 'Revoked' ? { ...s, state: state.publicLinks ? 'Active' : 'Off' } : s))
      }
      return json(route, { publicLinks: state.publicLinks })
    }
    if (path === '/api/projects/p1/shares') return json(route, role === 'Viewer' ? state.shares.filter(s => s.mine) : state.shares)
    const revoking = /^\/api\/projects\/p1\/shares\/(\w+)$/.exec(path)
    if (revoking && method === 'DELETE') {
      sent.push(`DELETE ${revoking[1]}`)
      state.shares = state.shares.map(s => (s.id === revoking[1] ? { ...s, state: 'Revoked', revoked: at, revokedBy: 'Pat' } : s))
      return json(route, state.shares.find(s => s.id === revoking[1]))
    }
    return json(route, method === 'GET' ? [] : {}, method === 'GET' ? 200 : 404)
  })
  await page.setViewportSize({ width: 1440, height: 1000 })
  page.setDefaultTimeout(15_000)
  await page.goto('/projects/p1/settings')
  return sent
}

test('Builders switch public links and see, and revoke, every link', async ({ page }) => {
  const sent = await serve(page, 'Owner')
  const card = page.getByTestId('sharing')
  await expect(card.getByText('You see everyone\'s.')).toBeVisible()
  await expect(card.getByRole('row')).toHaveCount(3)
  const receipt = card.getByRole('row').filter({ hasText: 'receipt.pdf' })
  await expect(receipt.getByText('Anyone with the link')).toBeVisible()
  await expect(receipt.getByText('You', { exact: true })).toBeVisible()
  const policy = card.getByRole('row').filter({ hasText: 'policy.docx' })
  await expect(policy.getByText('People signed in')).toBeVisible()
  await expect(policy.getByText('Never')).toBeVisible()
  await expect(policy.getByText('Sam')).toBeVisible()

  // Off: the public link stops, shown as Off; back on, it's Active.
  const publicSwitch = card.getByRole('switch', { name: 'Public links' })
  await expect(publicSwitch).toBeChecked()
  await publicSwitch.click()
  await expect(publicSwitch).not.toBeChecked()
  await expect(receipt.getByText('Off: public links are off')).toBeVisible()
  await publicSwitch.click()
  await expect(receipt.getByText('Active')).toBeVisible()

  // A Builder revokes someone else's link.
  await policy.getByRole('button', { name: 'Revoke the link to policy.docx' }).click()
  await expect(policy.getByText('Revoked')).toBeVisible()
  await expect(policy.getByRole('button', { name: /Revoke/ })).toHaveCount(0)
  expect(sent).toEqual(['PUT sharing false', 'PUT sharing true', 'DELETE s2'])
})

test('Others see their own links and can\'t switch public links', async ({ page }) => {
  await serve(page, 'Viewer')
  const card = page.getByTestId('sharing')
  await expect(card.getByText('Links to files you\'ve shared')).toBeVisible()
  await expect(card.getByRole('switch', { name: 'Public links' })).toBeDisabled()
  await expect(card.getByText('receipt.pdf')).toBeVisible()
  await expect(card.getByText('policy.docx')).toHaveCount(0)
  await expect(card.getByRole('button', { name: 'Revoke the link to receipt.pdf' })).toBeEnabled()
})
