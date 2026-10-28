import { reactive } from 'vue'
import { api, type License, type User } from './api'

/** Who is signed in, and the license (for the nav's warnings). */
export const session = reactive({
  user: null as User | null,
  license: null as License | null,
  setupComplete: null as boolean | null
})

/** Loads the current user; `null` when signed out. */
export async function loadSession(): Promise<User | null> {
  try {
    session.user = await api.me()
  } catch {
    session.user = null
  }
  return session.user
}

export async function loadLicense(): Promise<void> {
  try {
    session.license = await api.license()
  } catch {
    session.license = null
  }
}

export async function signOut(): Promise<void> {
  await api.logout().catch(() => {})
  session.user = null
  session.license = null
}

type Theme = 'system' | 'light' | 'dark'

function readTheme(): Theme {
  try {
    const value = localStorage.getItem('gears.theme')
    return value === 'light' || value === 'dark' ? value : 'system'
  } catch {
    return 'system'
  }
}

export const preferences = reactive({ theme: readTheme(), collapsed: readCollapsed() })

/** Cycles system → light → dark and applies it. */
export function cycleTheme(): void {
  preferences.theme = preferences.theme === 'system' ? 'light' : preferences.theme === 'light' ? 'dark' : 'system'
  if (preferences.theme === 'system') delete document.documentElement.dataset.theme
  else document.documentElement.dataset.theme = preferences.theme
  try { localStorage.setItem('gears.theme', preferences.theme) } catch {}
}

function readCollapsed(): boolean {
  try { return localStorage.getItem('gears.sidebar') === 'collapsed' } catch { return false }
}

export function toggleSidebar(): void {
  preferences.collapsed = !preferences.collapsed
  try { localStorage.setItem('gears.sidebar', preferences.collapsed ? 'collapsed' : 'expanded') } catch {}
}
