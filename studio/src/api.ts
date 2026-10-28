// The Gears server API. Errors arrive as problem details with an `error` code.

export type SeatKind = 'None' | 'Editor' | 'Builder'
export type ProjectRole = 'Viewer' | 'Editor' | 'Builder' | 'Developer' | 'Owner'
export const projectRoles: ProjectRole[] = ['Viewer', 'Editor', 'Builder', 'Developer', 'Owner']
export type Provider = 'PgSql' | 'MsSql' | 'MySql' | 'MongoDb' | 'LiteDb' | 'SqlLite'

export interface User {
  id: string
  email: string
  name: string
  isAdmin: boolean
  disabled: boolean
  mustChangePassword: boolean
  hasPassword: boolean
  externalLogins: string[]
  seat: SeatKind
}

export interface Project {
  id: string
  name: string
  slug: string
  description: string | null
  rootNamespace: string
  provider: Provider
  role: ProjectRole
  created: string
}

export interface Member { userId: string; email: string; name: string; role: ProjectRole }
export interface DirectoryUser { id: string; email: string; name: string }
export interface ProviderInfo { provider: Provider; navigations: boolean; references: boolean; migrations: boolean; isDefault: boolean }
export interface Token { id: string; name: string; prefix: string; created: string; expires: string | null; lastUsed: string | null }
export interface Device { deviceCode: string; userCode: string; verificationUri: string; verificationUriComplete: string | null; expiresIn: number; interval: number }
export interface Poll { status: 'Pending' | 'SlowDown' | 'Expired' | 'Denied' | 'Approved'; user: User | null }

export interface License {
  state: 'Missing' | 'Invalid' | 'Valid' | 'Warning' | 'Expired'
  readOnly: boolean
  growthBlocked: boolean
  edition: string | null
  organization: string | null
  limits: { maxProjects: number; maxSeats: number; maxViewers: number } | null
  usage: { projects: number; builderSeats: number; editorSeats: number; viewers: number; seats: number }
  offline: boolean
  expires: string | null
  lastCheckIn: string | null
  error: string | null
  mode: 'Platform' | 'Dev'
  instanceName: string | null
  instanceId: string | null
}

// The model designer's document (see ModelDocument.cs). OriginalName marks renames; null = new.
export type PropertyType = 'String' | 'Int' | 'Long' | 'Decimal' | 'Double' | 'Bool' | 'DateTime' | 'Date' | 'Time' | 'Guid'
export const propertyTypes: PropertyType[] = ['String', 'Int', 'Long', 'Decimal', 'Double', 'Bool', 'DateTime', 'Date', 'Time', 'Guid']
export const formats = ['Number', 'Currency', 'Decimal', 'Percent', 'FloatingPoint', 'String', 'Bool', 'Date'] as const

export interface PropertyModel {
  name: string
  originalName: string | null
  type: PropertyType
  nullable: boolean
  required: boolean
  maxLength: number | null
  precision: number | null
  scale: number | null
  default: string | null
  label: string | null
  description: string | null
  format: string | null
  indexed: boolean
  unique: boolean
  storedName: string | null
}
export type InverseKind = 'ToMany' | 'ToOne' | 'SingleSided'
export interface RelationModel {
  name: string
  originalName: string | null
  kind: 'HasOne' | 'HasMany'
  target: string
  inverseProperty: string | null
  inverseRelation: InverseKind | null
  storeAsCollection: boolean
}
export interface RecordModel { name: string; originalName: string | null; description: string | null; storedName: string | null; properties: PropertyModel[]; relations: RelationModel[] }
export interface CategoryModel { name: string; originalName: string | null; description: string | null; models: RecordModel[] }
export interface ModelDocument { baseCommit: string | null; categories: CategoryModel[] }
export interface ProjectModel { document: ModelDocument; provider: Provider; navigations: boolean; references: boolean; migrations: boolean; canEdit: boolean }
export interface ModelIssue { path: string; message: string }
export interface ModelChange { risk: 'Safe' | 'Risky' | 'Destructive'; target: string; description: string }
export interface SaveResult { issues: ModelIssue[]; changes: ModelChange[]; needsConfirmation: boolean }
export type BuildStatus = 'Queued' | 'Running' | 'Succeeded' | 'Warning' | 'Failed'
export interface BuildRun { id: string; title: string; status: BuildStatus; commit: string | null; started: string | null; finished: string | null; log: string | null }
export interface Commit { commit: string; author: string; date: string; subject: string }
export interface EnvironmentInfo { kind: string; configured: boolean; isDefault: boolean; connectionString: string | null; appliedCommit: string | null; appliedAt: string | null }

/** A failed API call: the problem's title and error code. */
export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string, public body?: any) {
    super(message)
  }
}

/** Called when a response means the session is gone or setup is needed; the router installs it. */
export const hooks = { onAuthError: (_e: ApiError) => {} }

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`/api${path}`, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  })
  if (response.status === 204) return undefined as T
  const text = await response.text()
  const data = text ? JSON.parse(text) : undefined
  if (!response.ok) {
    const error = new ApiError(response.status, data?.error ?? 'error', data?.title ?? `Request failed (${response.status}).`, data)
    if (['unauthorized', 'setup_required', 'password_change_required'].includes(error.code)) hooks.onAuthError(error)
    throw error
  }
  return data as T
}

export const api = {
  setupState: () => request<{ complete: boolean; mode: 'Platform' | 'Dev' }>('GET', '/setup'),
  startActivation: (setupCode: string, instanceName: string) => request<Device>('POST', '/setup/activate', { setupCode, instanceName }),
  completeActivation: (setupCode: string, deviceCode: string) => request<Poll>('POST', '/setup/activate/complete', { setupCode, deviceCode }),
  offlineSetup: (body: { setupCode: string; license: string; instanceName: string; email: string; name: string; password: string }) =>
    request<User>('POST', '/setup/offline', body),

  login: (email: string, password: string) => request<User>('POST', '/auth/login', { email, password }),
  startTernarySignIn: () => request<Device>('POST', '/auth/ternary/start'),
  completeTernarySignIn: (deviceCode: string) => request<Poll>('POST', '/auth/ternary/complete', { deviceCode }),
  logout: () => request<void>('POST', '/auth/logout'),
  me: () => request<User>('GET', '/auth/me'),
  changePassword: (currentPassword: string | null, newPassword: string) => request<void>('POST', '/auth/password', { currentPassword, newPassword }),
  updateMe: (name: string) => request<User>('PATCH', '/auth/me', { name }),

  users: () => request<User[]>('GET', '/users'),
  directory: () => request<DirectoryUser[]>('GET', '/users/directory'),
  createUser: (body: { email: string; name: string; password: string | null; isAdmin: boolean }) => request<User>('POST', '/users', body),
  updateUser: (id: string, body: { name?: string; isAdmin?: boolean; disabled?: boolean }) => request<User>('PATCH', `/users/${id}`, body),
  resetPassword: (id: string) => request<{ temporaryPassword: string }>('POST', `/users/${id}/reset-password`),

  tokens: () => request<Token[]>('GET', '/tokens'),
  createToken: (name: string, expiresInDays: number | null) => request<{ token: string; record: Token }>('POST', '/tokens', { name, expiresInDays }),
  revokeToken: (id: string) => request<void>('DELETE', `/tokens/${id}`),

  projects: () => request<Project[]>('GET', '/projects'),
  providers: () => request<ProviderInfo[]>('GET', '/projects/providers'),
  project: (id: string) => request<Project>('GET', `/projects/${id}`),
  createProject: (body: { name: string; description: string | null; provider: Provider }) => request<Project>('POST', '/projects', body),
  updateProject: (id: string, body: { name?: string; description?: string }) => request<Project>('PATCH', `/projects/${id}`, body),
  deleteProject: (id: string) => request<void>('DELETE', `/projects/${id}`),
  members: (id: string) => request<Member[]>('GET', `/projects/${id}/members`),
  setMember: (id: string, userId: string, role: ProjectRole) => request<Member>('PUT', `/projects/${id}/members/${userId}`, { role }),
  removeMember: (id: string, userId: string) => request<void>('DELETE', `/projects/${id}/members/${userId}`),

  model: (id: string) => request<ProjectModel>('GET', `/projects/${id}/model`),
  previewModel: (id: string, document: ModelDocument) => request<SaveResult>('POST', `/projects/${id}/model/preview`, document),
  saveModel: (id: string, document: ModelDocument, confirmed: boolean, message: string | null) =>
    request<{ run: BuildRun | null; changes: ModelChange[] }>('PUT', `/projects/${id}/model`, { document, confirmed, message }),
  builds: (id: string) => request<BuildRun[]>('GET', `/projects/${id}/builds`),
  build: (id: string, runId: string) => request<BuildRun>('GET', `/projects/${id}/builds/${runId}`),
  commits: (id: string) => request<Commit[]>('GET', `/projects/${id}/commits`),
  development: (id: string) => request<EnvironmentInfo>('GET', `/projects/${id}/environments/development`),
  setDevelopment: (id: string, connectionString: string | null) =>
    request<EnvironmentInfo>('PUT', `/projects/${id}/environments/development`, { connectionString }),
  updateDevelopment: (id: string) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/development/update`),

  license: () => request<License>('GET', '/license'),
  refreshLicense: () => request<License>('POST', '/license/refresh'),
  uploadLicense: (license: string) => request<License>('POST', '/license/file', { license })
}

/** Polls a device sign-in until it's approved, fails, or `cancelled()` says stop. */
export async function pollDevice(device: Device, poll: () => Promise<Poll>, cancelled: () => boolean): Promise<Poll> {
  let interval = Math.max(device.interval, 1)
  for (;;) {
    if (cancelled()) return { status: 'Expired', user: null }
    const result = await poll()
    if (result.status === 'Approved' || result.status === 'Expired' || result.status === 'Denied') return result
    if (result.status === 'SlowDown') interval += 5
    await new Promise(resolve => setTimeout(resolve, interval * 1000))
  }
}

export function formatDate(value: string | null): string {
  return value ? new Date(value.endsWith('Z') || value.includes('+') ? value : value + 'Z').toLocaleString() : '—'
}

/** The message of a failed call, or `fallback` for anything that isn't an API error. */
export function errorText(error: unknown, fallback: string): string {
  return error instanceof ApiError ? error.message : fallback
}

/** The badge color of a build status. */
export const buildColor = {
  Queued: 'neutral', Running: 'primary', Succeeded: 'success', Warning: 'warning', Failed: 'error'
} as const satisfies Record<BuildStatus, string>
