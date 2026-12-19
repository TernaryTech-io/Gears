import { reactive } from 'vue'
import { api, type EnvironmentInfo, type EnvironmentSlug, type License, type Project, type User } from './api'

/**
 * Who is signed in, the license (for the nav's warnings), and the project open now with its
 * environments and the one selected (for the nav and the top bar's switchers).
 */
export const session = reactive({
  user: null as User | null,
  project: null as Project | null,
  environments: [] as EnvironmentInfo[],
  environment: 'development' as EnvironmentSlug,
  hasApplication: true,
  license: null as License | null,
  setupComplete: null as boolean | null,
  /**
   * Whether the Studio is the signed-in user's (an admin, or on a project), or only apps given
   * them (AU11): then they land on the Apps page and see only it and Account. Null until read.
   */
  studio: null as boolean | null
})

/** Loads the current user; `null` when signed out. */
export async function loadSession(): Promise<User | null> {
  session.studio = null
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

/**
 * Signs out. Through an identity provider set to sign out there too, goes on to its sign-out page,
 * which sends the browser back to the sign-in page; the promise then never settles, so the caller
 * doesn't move on meanwhile.
 */
export async function signOut(): Promise<void> {
  const answer = await api.logout().catch(() => undefined)
  session.user = null
  session.studio = null
  session.license = null
  if (answer?.redirect) {
    window.location.assign(answer.redirect)
    await new Promise<never>(() => {})
  }
}

// The selected environment is remembered per project in this browser.
const stored = (key: string) => { try { return localStorage.getItem(key) } catch { return null } }
const store = (key: string, value: string) => { try { localStorage.setItem(key, value) } catch { /* not kept */ } }

/**
 * Loads the project's environments, and selects the one last used here (else the first); and
 * whether it has an Application (the App Builder's setting, in its repository).
 */
export async function loadEnvironments(projectId: string): Promise<void> {
  const remembered = stored(`gears-studio:environment:${projectId}`)
  api.appBuilder(projectId).then(settings => { session.hasApplication = settings.hasApplication }).catch(() => { session.hasApplication = true })
  try {
    session.environments = await api.environments(projectId)
  } catch {
    session.environments = []
  }
  // Slugs are lower case; one remembered from before environments were named isn't.
  session.environment = session.environments.find(e => e.slug === remembered?.toLowerCase())?.slug ?? session.environments[0]?.slug ?? 'development'
}

/** An environment's icon: the usual ones by their slugs, a server for the rest. */
export function environmentIcon(slug: EnvironmentSlug): string {
  return ({ development: 'code', testing: 'flask', staging: 'flask', production: 'rocket' } as Record<string, string>)[slug] ?? 'server'
}

/** An environment's name, by its slug. */
export function environmentName(slug: EnvironmentSlug): string {
  return session.environments.find(e => e.slug === slug)?.name ?? slug
}

export function selectEnvironment(kind: EnvironmentSlug): void {
  session.environment = kind
  if (session.project) store(`gears-studio:environment:${session.project.id}`, kind)
}

/** Turns the project's Application on or off (Owners; it's committed to Development). */
export async function setHasApplication(value: boolean): Promise<void> {
  if (!session.project) return
  session.hasApplication = (await api.setApplication(session.project.id, value)).hasApplication
}
