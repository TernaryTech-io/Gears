import { reactive } from 'vue'
import { api, type License, type Project, type User } from './api'

/** Who is signed in, the license (for the nav's warnings), and the project open now (for the nav and switcher). */
export const session = reactive({
  user: null as User | null,
  project: null as Project | null,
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
