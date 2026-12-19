// The Gears server API. Errors arrive as problem details with an `error` code.
import type { ThemeBase, ThemeContainer, ThemeDensity, ThemeFont, ThemeNav, ThemeRadius } from '@ternarytech-io/gears-ui'


export type SeatKind = 'None' | 'Editor' | 'Builder'
export type ProjectRole = 'Viewer' | 'Editor' | 'Builder' | 'Developer' | 'Owner'
export const projectRoles: ProjectRole[] = ['Viewer', 'Editor', 'Builder', 'Developer', 'Owner']
export type Provider = 'PgSql' | 'MsSql' | 'MySql' | 'MongoDb' | 'LiteDb' | 'Sqlite'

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
  /** Always signs in with a password, whatever else is set up; Gears keeps one enabled. */
  breakGlass: boolean
  lastSignIn: string | null
  /** The identity provider whose group mapping made them admin, or null when given by hand. */
  adminSource?: string | null
  /** The identity provider that turned them off over SCIM (and can turn them on), or null when off by hand. */
  disabledBy?: string | null
  /** Signs in with a password and an authenticator's code (AU10). */
  secondFactor?: boolean
  /** A break-glass admin this instance requires a second factor of, without one: they set it up before anything else. */
  mustSetUpSecondFactor?: boolean
}

/** The right password for an account with a second factor: send its code with `challenge` (AU10). */
export interface SecondFactorChallenge { secondFactor: true; challenge: string }
/** Your second factor (AU10): `canUse` when you have a password; `required` when you're a break-glass admin and this instance requires one. */
export interface SecondFactorStatus { enabled: boolean; enabledAt: string | null; recoveryCodesLeft: number; required: boolean; canUse: boolean }
/** A new authenticator's secret, and the otpauth:// address its QR code holds. */
export interface SecondFactorSetup { secret: string; uri: string }

export type SignInOutcome = 'Success' | 'WrongPassword' | 'UnknownEmail' | 'Disabled' | 'NoPassword' | 'LockedOut' | 'SignedOut' | 'PasswordReset' | 'SessionsEnded'
  | 'SsoFailed' | 'NotLinked' | 'EmailTaken' | 'NoEmail' | 'EmailNotVerified' | 'DomainNotAllowed' | 'NoRoom' | 'MfaRequired' | 'PasswordNotAllowed'
  | 'AlreadyLinked' | 'Linked' | 'Unlinked' | 'NoMapping' | 'SignedOutByProvider' | 'CliSignedIn' | 'Provisioned' | 'Deprovisioned'
  | 'WrongCode' | 'SecondFactorChanged'
/** A signed-in browser session; `current` is this one; `provider` names the identity provider of an SSO sign-in. */
export interface Session {
  id: string; created: string; lastSeen: string; absoluteExpiry: string; method: string; ip: string | null; userAgent: string | null; current: boolean
  provider: string | null
}
/** An entry of the sign-in log. */
export interface SignInEvent {
  at: string; userId: string | null; email: string; method: string; outcome: SignInOutcome; ip: string | null; userAgent: string | null
  provider: string | null; detail: string | null
}
/** An identity provider's sign-in button. */
export interface ProviderButton { slug: string; name: string }
/** What the sign-in page offers. */
export interface SignInChoices { providers: ProviderButton[]; passwordsForBreakGlassOnly: boolean }
/** One of your links to an identity provider. */
export interface LinkedLogin { providerId: string; name: string; slug: string | null; enabled: boolean; linked: string }
/** Your ways to sign in. */
export interface SignInMethods { hasPassword: boolean; breakGlass: boolean; links: LinkedLogin[]; available: ProviderButton[] }
/** An identity provider as Settings › Sign-in shows it (never its secret). */
export type IdentityProviderKind = 'Oidc' | 'Saml' | 'GitHub'
/** Whose OpenID Connect provider it is: Google and Entra get their own handling (AU7). */
export type IdentityProviderVendor = 'Generic' | 'Google' | 'Entra'
/** A certificate, as Settings › Sign-in describes it. */
export interface SamlCertificate { subject: string; notAfter: string; thumbprint: string }
/** A SAML provider's own settings, and what to register at it. */
export interface SamlProvider {
  metadataUrl: string | null; ssoUrl: string | null; sloUrl: string | null; certificates: string; certificateDetails: SamlCertificate[]
  subjectAttribute: string | null; trustEmails: boolean; metadataUri: string; singleLogoutUri: string; defaultEntityId: string
}
/** What a provider's SAML metadata says. */
export interface SamlMetadata {
  ok: boolean; entityId: string | null; ssoUrl: string | null; sloUrl: string | null; certificates: string; certificateDetails: SamlCertificate[]
  wantsSignedRequests: boolean; problems: string[]
}
/**
 * Provisioning over SCIM (AU9): whether the provider has a token, when it was made and last used,
 * the address to give the provider, and whether the edition has SCIM.
 */
export interface ScimProvider { on: boolean; created: string | null; lastUsed: string | null; url: string; allowed: boolean }
export interface IdentityProvider {
  id: string; name: string; slug: string; kind: IdentityProviderKind; enabled: boolean; issuer: string; clientId: string; hasSecret: boolean
  scopes: string; emailClaim: string; nameClaim: string; groupsClaim: string; justInTime: boolean; linkByVerifiedEmail: boolean
  allowedDomains: string | null; requiredAmr: string | null; acrValues: string | null; allowUnmapped: boolean; signOutAtProvider: boolean
  redirectUri: string; postLogoutRedirectUri: string; backChannelLogoutUri: string; frontChannelLogoutUri: string
  links: number; mappings: number; updated: string
  /** Whether the license's edition includes its kind (SAML: Department and Enterprise). */
  included: boolean
  saml: SamlProvider | null
  vendor: IdentityProviderVendor
  /** Entra, multi-tenant: the tenant ids that may sign in. */
  allowedTenants: string | null
  scim: ScimProvider
}
/** What a provider's group gives: instance admin, or a place in a Gears group. (ProjectRole and UserGroup are from before AU12.) */
export type GroupMappingTarget = 'Admin' | 'Group' | 'ProjectRole' | 'UserGroup'
/** A row of a provider's mapping table; the names are null when what it points at is gone. */
export interface GroupMapping {
  id: string; group: string; target: GroupMappingTarget; groupId: string | null; groupName: string | null
}
export interface GroupMappingInput { group: string; target: GroupMappingTarget; groupId?: string | null }
/** What Settings › Sign-in sends; an empty secret keeps the saved one. */
export interface IdentityProviderInput {
  name: string; slug: string; enabled: boolean; issuer: string; clientId: string; clientSecret: string | null
  scopes: string | null; emailClaim: string | null; nameClaim: string | null; groupsClaim: string | null; justInTime: boolean; linkByVerifiedEmail: boolean
  allowedDomains: string | null; requiredAmr: string | null; acrValues: string | null; allowUnmapped: boolean; signOutAtProvider: boolean
  kind?: IdentityProviderKind
  samlMetadataUrl?: string | null; samlSsoUrl?: string | null; samlSloUrl?: string | null; samlCertificates?: string | null
  subjectAttribute?: string | null; trustEmails?: boolean
  vendor?: IdentityProviderVendor | null; allowedTenants?: string | null
}
/** What an issuer's discovery document says. */
export interface Discovery {
  ok: boolean; issuer: string | null; issuerMatches: boolean; authorizationEndpoint: string | null; tokenEndpoint: string | null
  userInfoEndpoint: string | null; endSessionEndpoint: string | null; keys: number; algorithms: string[]; responseModes: string[]
  pkce: boolean; backChannelLogout: boolean; frontChannelLogout: boolean; problems: string[]
}
/** The instance's sign-in settings. */
export interface SignInSettings { passwordsForBreakGlassOnly: boolean; redirectBase: string; ssoTokenDays: number; requireSecondFactorForBreakGlass: boolean }
/** What gears login --device is waiting for (AU8). */
export interface CliDeviceRequest { name: string; userCode: string }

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

/** A group that puts someone on a project, with the role it gives. */
export interface MemberVia { groupId: string; name: string; role: ProjectRole }
/**
 * A project member: `role` is the highest they have, `direct` the one given them by hand (null
 * when they're on it only through groups), `via` the groups that give them one.
 */
export interface Member { userId: string; email: string; name: string; role: ProjectRole; direct?: ProjectRole | null; via?: MemberVia[] | null }
/** Someone in a server group; `source` is the identity provider that put them there, or null when put there by hand. */
export interface GroupMember { userId: string; source: string | null }
/** A server group (Administration › Users › Groups): its members, and its roles on projects. */
export interface GroupView {
  id: string; name: string; description: string | null; members: GroupMember[]
  projects: { projectId: string; name: string; role: ProjectRole }[]
}
/** A server group, by id and name. */
export interface GroupRef { id: string; name: string }
/** A group's role on a project, with how many are in it. */
export interface GroupRole { groupId: string; name: string; role: ProjectRole; members: number }
/**
 * A group name in an environment: `mapped` when the environment says which groups it is,
 * else it's the server group of the same name. `used` when the project's pages, models or file
 * categories name it. `members` are user ids.
 */
export interface EnvironmentGroup { name: string; mapped: boolean; groups: GroupRef[]; members: string[]; used: boolean }

/** What a User Group may do with a model's records (.gears/model-access.json). */
export interface ModelGrant { create: boolean; read: boolean; update: boolean; delete: boolean }
/** The models limited to User Groups: model name, then group name. A model not here works by roles alone. */
export interface ModelAccessFile { models: Record<string, Record<string, ModelGrant>> }
/** The grants at Development's head, and the models there are (saved ones). */
export interface ModelAccessState { commit: string | null; access: ModelAccessFile; models: string[] }
export interface DirectoryUser { id: string; email: string; name: string }
export interface ProviderInfo { provider: Provider; navigations: boolean; references: boolean; migrations: boolean; isDefault: boolean }

// Export and import (Project-Export-Plan): a project's design as one JSON document.
/** An export, as read from its file; only what the Studio shows of it is typed. */
export interface GearsExportDocument { format: string; kind: 'Project' | 'Piece'; name: string; exportedAt: string; gearsVersion?: string | null; provider?: string | null; [key: string]: unknown }
/** What an export needs that never travels, by name. */
export interface ExportNeeds {
  credentials: { name: string; shape: string | null; usedBy: string[] }[]
  secrets: { name: string; usedBy: string[] }[]
  storages: { name: string; kind: string; settings: string[] }[]
  mail: boolean
  groups: string[]
  nodePackages: { id: string; version: string; feed: string | null }[]
}
export type ImportItemStatus = 'New' | 'Same' | 'Clash'
export interface ImportPlanItem { kind: string; name: string; status: ImportItemStatus }
/** What importing an export would do: each item, what it needs, and warnings (another provider). */
export interface ImportPlan { name: string; provider: string | null; items: ImportPlanItem[]; needs: ExportNeeds; warnings: string[] }
export type ImportChoice = 'Skip' | 'Replace' | 'KeepBoth'
export interface ImportAnswer { kind: string; name: string; choice: ImportChoice; newName?: string | null }
/** An import started: the project (a new one's id), and the run that commits it (none when nothing changed). */
export interface ImportStarted { project: string; run: BuildRun | null }
export interface ItemRef { kind: string; name: string }
/** A NuGet feed node packages come from: never its password, only whether it has one. */
export interface PackageFeed { name: string; source: string; userName: string | null; hasPassword: boolean }
/** A feed to keep: a password of null keeps the one it has; `clearPassword` takes it off. */
export interface PackageFeedInput { name: string; source: string; userName: string | null; password: string | null; clearPassword?: boolean }
/** The APIs Gears speaks to a model: Anthropic's Messages, or OpenAI's Chat Completions (and the many that speak it). */
export type AiProtocol = 'Messages' | 'ChatCompletions'
/** Who may use AI. */
export type AiAccess = 'Builders' | 'Administrators'
/** The install's AI provider, as Administration shows it: never the key, only whether there is one. */
export interface AiSettings { enabled: boolean; protocol: AiProtocol; baseAddress: string | null; hasKey: boolean; model: string; maxOutputTokens: number | null; access: AiAccess; monthlyTokenLimit: number | null }
/** AI settings to keep or test: a key of null keeps the saved one; `clearKey` takes it off. */
export interface AiSettingsInput { enabled: boolean; protocol: AiProtocol; baseAddress: string | null; apiKey: string | null; model: string; maxOutputTokens: number | null; access: AiAccess; monthlyTokenLimit: number | null; clearKey: boolean }
/** Whether the signed-in person can use AI now, and if not, why. */
export interface AiStatus { available: boolean; reason: string | null; model: string | null }
/** A connection test's outcome. */
export interface AiTestResult { answered: boolean; calledTool: boolean; reply: string | null; model: string | null; inputTokens: number; outputTokens: number; milliseconds: number; problem: string | null }
/** This month's AI use, against the limit, by person. */
/** A turn in the AI turn log (administrators): how it ended, and what it used. */
/** A question the planner asks (AI-Build-Quality-Plan step 5): its choices, one marked as recommended. */
export interface AiQuestion { question: string; header: string | null; multiple: boolean; options: { label: string; description: string | null; recommended: boolean }[] }
/** A step of a staged build (AI-Build-Quality-Plan step 6). */
export interface AiBuildStep {
  id: string; kind: string; title: string; instructions: string; state: 'Pending' | 'Running' | 'Done' | 'Failed' | 'Stopped' | 'Skipped'
  summary: string | null; error: string | null; commit: string | null; turnId: string | null
}
/** A staged build: its steps, and where it is. */
export interface AiBuildView { id: string; projectId: string; name: string; state: 'Running' | 'Paused' | 'Building' | 'Done'; steps: AiBuildStep[]; created: string; buildRun: string | null }
export interface AiTurnSummary {
  id: string; at: string; ended: string | null; userName: string; projectId: string | null; projectName: string | null; where: string; model: string | null
  prompt: string; outcome: 'Running' | 'Done' | 'Unsaved' | 'Failed' | 'Stopped'; toolCalls: number; inputTokens: number; outputTokens: number; error: string | null
}
/** A turn's step: the reply's text, a tool called (its input), what it gave back, an error, or a note. */
export interface AiTurnStep { kind: 'text' | 'tool' | 'result' | 'error' | 'note'; name: string | null; text: string | null; at: string }
export interface AiTurnView { turn: AiTurnSummary; steps: AiTurnStep[]; reply: string | null; commit: string | null }
export interface AiUsage { from: string; requests: number; inputTokens: number; outputTokens: number; limit: number | null; users: { userName: string; requests: number; inputTokens: number; outputTokens: number }[] }
/** Where a chat is: which builder, and so which tools it has. */
export type AiPlace = 'model-builder' | 'app-builder' | 'automations' | 'scaffold'
/** A message of a chat so far. */
export interface AiChatMessage { role: 'user' | 'assistant'; text: string }
/**
 * What a chat's turn says as it goes: more of the reply (text), a tool called and on what (tool),
 * what it did (result, saved or not), the turn's commit (saved), what stopped it (unsaved), a
 * problem (error), and the end (done).
 */
export interface AiEvent { type: 'text' | 'tool' | 'result' | 'saved' | 'unsaved' | 'error' | 'done' | 'plan' | 'questions' | 'project' | 'build' | 'staged' | 'step'; text?: string; tool?: string; saved?: boolean; commit?: string; changes?: string[]; issues?: string[] }
/** A project's sample data (AI-Studio-Plan step 5): each model's sample records, and when they were last loaded into Development. */
export interface SampleState { models: { model: string; records: number }[]; loadedAt: string | null; loadedRecords: number; current: boolean }
/** A part of a new project's plan: a model, a pick list, a page or a workflow, with its details (a model's fields, a list's values). */
export interface AiPlanItem { name: string; description: string | null; details: string[] }
/** A new project's plan (AI-Studio-Plan step 6), as the AI proposes it and the builder edits it. */
export interface AiPlan { name: string; description: string | null; models: AiPlanItem[]; pickLists: AiPlanItem[]; pages: AiPlanItem[]; workflows: AiPlanItem[]; sampleData: boolean }
/** A note the AI keeps (AI-Studio-Plan step 7): about you, or about a project. */
export interface AiNote { id: string; text: string; about: 'me' | 'project'; updated: string; byAi: boolean; writtenBy: string }
/** A share link (File-Viewer-Plan): never its token, which comes back only when it's made. */
export interface FileShare {
  id: string; environment: string; fileId: string; fileName: string; public: boolean; created: string; createdBy: string; expires: string | null
  opens: number; lastOpened: string | null; revoked: string | null; revokedBy: string | null; state: 'Active' | 'Expired' | 'Revoked' | 'Off'; mine: boolean
}
/** A new share link, and the token for its address (/share/{token}). */
export interface FileShareCreated { share: FileShare; token: string }
/** The file a share link opens, for its page. */
export interface SharedFile { name: string; size: number; type: string; public: boolean; expires: string | null }
/** A node package added from a feed, and the commit. */
export interface NodePackageAdded { id: string; version: string; feed: string; commit: string }
export interface ExportDependency { kind: string; name: string; usedBy: string }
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
/** What a long text holds: plain text, Markdown (a rich text editor), code or JSON (a code editor). */
export type TextFormat = 'Plain' | 'Markdown' | 'Code' | 'Json'

export interface PropertyModel {
  /** For a file data source's model: the column it reads, by position (`[DbColumn(n)]`), so renaming it keeps the column. */
  column?: number | null
  /** For a database's model: its place in the table's primary key, from 0; null when it isn't part of it. */
  key?: number | null
  /** For a key property: who makes a new record's value. */
  generated?: 'Database' | 'None' | null
  /** For a database's model: the column's type as the database has it (`nvarchar(100)`). */
  storeType?: string | null
  /** A database's column Check again didn't find: kept for what uses it, not read or written. */
  missing?: boolean
  name: string
  originalName: string | null
  type: PropertyType
  /** A list of values of `type`, stored with the record. */
  array: boolean
  /** Long text, and what it holds; null for short text and other types. */
  textFormat: TextFormat | null
  /** A file kept in File Storage (a String marked [DataType(DataType.Upload)]): its value is the file's id, name, size and type, as JSON. */
  file?: boolean
  /** How forms show and check it (.gears/model-forms.json); null for the defaults. */
  form?: PropertyForm | null
  /** The Converters that turn incoming values into its type, tried in turn (.gears/converters.json); null for none. */
  conversions?: PropertyConversion[] | null
  /** Short text's least length ([MinLength]). */
  minLength?: number | null
  /** What short text must look like: an email address, a phone number, a URL, or `pattern`. */
  check?: TextCheck | null
  /** The regular expression a Pattern check matches (the whole value). */
  pattern?: string | null
  /** What forms say when the pattern doesn't match. */
  patternMessage?: string | null
  /** A number's, date's or time's least and most ([Range]), as invariant text; a date and time in UTC. */
  minimum?: string | null
  maximum?: string | null
  /** Where it's listed among the model's properties and relations; null lists it last. */
  position: number | null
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
export type TextCheck = 'Email' | 'Phone' | 'Url' | 'Pattern'
/**
 * A property's form settings (the Form tab). `accept`: a File's accepted files (images, documents, or
 * extensions); `maxSize`: its largest, in MB; `input`: textArea for short text, or a number's format
 * (stepper, number, currency, percent); `hidden`: left off the forms Gears makes.
 */
export interface PropertyForm {
  accept?: string | null; maxSize?: number | null; input?: string | null
  /** A File's storage (the Storages page); App files when unset. */
  storage?: string | null; placeholder?: string | null; help?: string | null
  mask?: string | null; decimals?: number | null; hidden?: boolean
  /** Shown but not changed on forms: a database's column the app reads but leaves to the other application. */
  readOnly?: boolean
}
/** A File property's value: the File Storage file it names. */
export interface FileValue { id: string; name: string; size: number; type: string }
/** What a model can be made from (Models › New from file). */
export type ImportFormat = 'csv' | 'xlsx' | 'json' | 'yaml' | 'dbml'
/** Models read from a file, with what was changed or left out on the way, or why it couldn't be read. */
export interface ModelParseResult { models: RecordModel[]; warnings: string[]; error?: string | null
  /** Datasets found (a DBML Enum), which the models' dataset fields point to. */
  datasets?: DatasetModel[] | null }
export type InverseKind = 'ToMany' | 'ToOne' | 'SingleSided'
/** How a relation holds its target: records it points to, or (a document database's) embedded models saved inside the record. */
export type RelationKind = 'HasOne' | 'HasMany' | 'EmbedsOne' | 'EmbedsMany'
export interface RelationModel {
  name: string
  originalName: string | null
  kind: RelationKind
  target: string
  inverseProperty: string | null
  inverseRelation: InverseKind | null
  storeAsCollection: boolean
  /** For a database's model: the property holding the target's key, as the table's foreign key has it. */
  foreignKey?: string | null
  /** A database's foreign key Check again didn't find: kept, not read. */
  missing?: boolean
  /** For an embedded relation: the document's field it's saved in (ship_to). */
  storedName?: string | null
  /** Where it's listed among the model's properties and relations; null lists it last. */
  position: number | null
}
export interface RecordModel {
  name: string
  originalName: string | null
  description: string | null
  storedName: string | null
  /** The record interface it implemented when read; read-only (projects from before categories were removed can have several). */
  interface?: string | null
  /** The external data source it reads from (External Data Sources); null or absent for the Project Database. */
  source?: string | null
  /** For a workbook data source's model: the sheet it reads. */
  sheet?: string | null
  /** For a database's model: its table's schema; null for the default (SQLite and MySQL have none). */
  schema?: string | null
  /** For a database's model: it reads a view. */
  view?: boolean
  /** A database's table Check again didn't find: kept for what uses it, not read. */
  missing?: boolean
  /** A document database's (MongoDB, LiteDB, Azure Cosmos DB): part of another model's documents, saved inside them, with no collection or key of its own. */
  embedded?: boolean
  /** A shape (Automation): a structure only, such as a pipeline's target. It has a class but no table, migrations, routes or forms. */
  shape?: boolean
  /** A file type: its records describe files in File Storage, one per file, keyed by the file's id. A file with no type is Unclassified. */
  fileType?: boolean
  /** A file type's File Category, by name (.gears/file-categories.json): every file type needs one of the project's. */
  fileCategory?: string | null
  /** An External Data Source's model: the Project Database model it was added as (with its own class and table), which pipelines store its records in. */
  projectModel?: string | null
  properties: PropertyModel[]
  relations: RelationModel[]
}
/** A project's models; every one implements the project's base interface (`IOnlineShop`), which the server sets. */
/** A list of values properties choose from (Schema > Datasets): a record with Order and Value in the code. */
export interface DatasetModel {
  name: string
  originalName: string | null
  description: string | null
  valueType: PropertyType
  multiple: boolean
  allowNew: boolean
  promoteValues: boolean
  /** How its values are kept in order: as dragged (None), or sorted by the data or display value. */
  sort: DatasetSort
  /** Its values in order; saved with the model and written to the database then. */
  values: DatasetValue[]
}
export type DatasetSort = 'None' | 'ValueAscending' | 'ValueDescending' | 'DisplayAscending' | 'DisplayDescending'
/**
 * A dataset value: its data value as text, and its display value (null or empty for the data
 * value). `originalValue` is the data value when read (null when new), so a change is a rename.
 */
export interface DatasetValue { value: string; display: string | null; originalValue: string | null }
export interface ModelDocument {
  baseCommit: string | null; interface: string | null; models: RecordModel[]; datasets: DatasetModel[]
  /** External data sources: a CSV file has one model among `models` (its `source`), a workbook one per sheet. */
  dataSources: DataSourceModel[]
}
export type DataSourceKind = 'Csv' | 'Xlsx' | 'Database'
/**
 * The providers a Database Data Source can use: SQL databases (DuckDB and Snowflake among them), and the document databases
 * MongoDB, LiteDB and Azure Cosmos DB. DuckDB, Snowflake and Cosmos DB are only for these, never a project's own database (`Provider`).
 */
export type DatabaseProvider = 'MsSql' | 'PgSql' | 'MySql' | 'Sqlite' | 'DuckDb' | 'Snowflake' | 'MongoDb' | 'LiteDb' | 'Cosmos'
/** A Database Data Source's connection: each environment's connection string is in its Vault, under `secret`. */
export interface DatabaseConnection {
  provider: DatabaseProvider
  /** A Read-Only Data Source: no creates, updates or deletes, anywhere. */
  readOnly: boolean
  /** The Vault secret with the connection string, or with the connector's settings: one name, each environment's own value. */
  secret: string
  /** A connector's database kind that resolves the connection from the settings in `secret`; null for a connection string. */
  connector?: string | null
  /** The Vault credential the connector signs in with, the same name in every environment. */
  credential?: string | null
}
/** A connector's database settings in an environment's Vault (empty while they're not set). */
export interface DatabaseLocation { secret: string; connector: string | null; settings: Record<string, unknown> }
/** How a database connects through a connector: its kind, its settings (null for the environment's, in the Vault) and credential. */
export interface DatabaseVia { connector: string | null; settings: Record<string, unknown> | null; credential: string | null }
/** The connector fields of a request about a saved data source: its kind and credential, with the environment's settings. */
function via(database: DatabaseConnection): DatabaseVia {
  return { connector: database.connector ?? null, settings: null, credential: database.credential ?? null }
}
/** A table or view of a database, for picking which become models. */
export interface SchemaTable { schema: string | null; name: string; view: boolean; columns: number; keyed: boolean; comment: string | null }
/** A model already read from a database, which new models' foreign keys can point to. */
export interface SchemaModel { schema: string | null; table: string; model: string }
/** Check again: a database's models as its live schema has them now, and how they changed. */
export interface SchemaCheckResult { models: RecordModel[]; changes: ModelChange[]; warnings: string[] }
/** What a connection test found. */
export interface ConnectionTest { serverVersion: string | null; database: string | null; milliseconds: number }
/** An external data source: a file the app reads as data, or a database it connects to, kept with the schema (`.gears/datasources.json`). */
export interface DataSourceModel {
  name: string
  /** Its name when read; null when new. */
  originalName: string | null
  description: string | null
  kind: DataSourceKind
  csv: CsvSettings | null
  /** The file it was made from; each environment uploads its own. */
  fileName: string | null
  /** A CSV file's columns when it was made, in order. */
  columns: string[]
  xlsx?: XlsxSettings | null
  /** A workbook's sheets when it was made, with their columns: each model reads one (its `sheet`). */
  sheets?: DataSourceSheet[]
  /** How a database is reached; set for `Database`. */
  database?: DatabaseConnection | null
}
/** How a workbook is read, as the Spreadsheet provider reads it. */
export interface XlsxSettings {
  /** The 1-based header row of sheets without an Excel Table (a table uses its own). */
  headerRow: number
}
export interface DataSourceSheet { name: string; columns: string[] }
/** A workbook's sheet as its data source reads it: a blank header is its column's letter; `rows` as Excel shows them. */
export interface XlsxSheetPreview { name: string; columns: string[]; rows: string[][]; rowCount: number; table: string | null }
export interface XlsxPreview { sheets: XlsxSheetPreview[]; error: string | null }
/** The Csv library's `CsvOptions`, one field each, minus `SkipRow` and `Comparer` (Gears keeps their defaults). */
export interface CsvSettings {
  rowsToSkip: number
  /** One character; empty detects it from the header row. */
  separator: string
  trimData: boolean
  headerMode: 'HeaderPresent' | 'HeaderAbsent'
  validateColumnCount: boolean
  returnEmptyForMissingColumn: boolean
  /** Groups of names for one column, such as Qty and Quantity. */
  aliases: string[][]
  allowNewLineInEnclosedFieldValues: boolean
  allowBackSlashToEscapeQuote: boolean
  allowSingleQuoteToEncloseFieldValues: boolean
  allowEnclosedFieldValues: boolean
  autoRenameHeaders: boolean
  /** The new line multiline values are read with; empty is the server's. */
  newLine: '' | '\r\n' | '\n'
}
/** A CSV file's columns and first rows, as its data source reads them; `error` when it can't be read so. */
export interface CsvPreview { columns: string[]; rows: string[][]; error: string | null }
/** A file's status flags, as the server writes them: "None", or e.g. "Orphaned, Deleted". */
export type FileStatus = string

/** A file in an environment's Project Database file store (without its content). */
/** An upload in parts: where it is (`received` is where the next part starts). */
export interface UploadView { id: string; fileName: string; length: number; received: number; minimumPartSize: number; storage: string | null; expiresAt: string }
/** Files up to this go in one request; larger ones in parts of `uploadPartBytes`. */
export const singleUploadBytes = 16 * 1024 * 1024
export const uploadPartBytes = 8 * 1024 * 1024

export interface StoredFile {
  id: string
  fileName: string
  mimeType: string
  size: number
  status: FileStatus
  uploadedAt: string | null
  /** A Gears user's name, or the id the uploader gave. */
  uploadedBy: string | null
  deletedAt: string | null
  deletedBy: string | null
  tags: string[]
  /** The storage its content is in; null for App files, the Project Database's own. */
  storage?: string | null
  /** The external data source it's the file of, when it's one. */
  dataSource: string | null
  /** Gears' own metadata (keys starting `gears.`), read-only. */
  system: Record<string, string>
  /** What a scan read from its storage and content (`source.*`, without the prefix), read-only. */
  source?: Record<string, string> | null
  /** Where it is in its storage (`/Invoices/march.pdf`); null when its storage keeps no paths. */
  path?: string | null
  /** Its file type (a file type model's name); null when it's Unclassified. */
  fileType?: string | null
}

/** A secret in an environment's vault, as the Studio lists it: never its value. */
export interface VaultSecret {
  name: string
  description: string | null
  /** Whether it has a value; promotion adds names without one. */
  hasValue: boolean
  updatedAt: string | null
  updatedBy: string | null
  /** The key of its credential shape when it's a credential (its fields as one secret); null for a plain secret. */
  shape?: string | null
}

/** A field of a credential shape, for its form. */
export interface CredentialField {
  name: string; label: string; type: 'text' | 'number' | 'boolean' | 'choice' | 'date' | 'json'
  /** Hidden as it's typed, and never shown once saved. */
  secret: boolean
  required: boolean; help: string | null; options: string[] | null; default?: unknown
}
/** A credential shape: what a credential of it holds, and whether it has a Test. */
export interface CredentialShape {
  key: string; name: string; kind: 'ApiKey' | 'Basic' | 'Bearer' | 'Custom' | 'OAuth2ClientCredentials' | 'OAuth2AuthorizationCode'; description: string | null
  fields: CredentialField[]; connector: string | null; testable: boolean
}
/** A kind of storage an environment can connect. */
/** The shape keys a kind's or a setting's `credentials` names: one, or several separated by commas (Google Drive takes a service account or a sign-in). */
export function shapeKeys(credentials: string | null | undefined): string[] {
  return (credentials ?? '').split(',').map(k => k.trim()).filter(Boolean)
}

export interface StorageKind {
  kind: string; name: string; description: string | null; credentials: string | null; settings: NodeSettingField[]; connector: string | null
  /** Whether Gears can make its locations (a managed storage's folder or bucket). */
  creatable?: boolean
}
/** A storage as `.gears/storage.json` keeps it. Its name and kind don't change once it's added. */
export interface StorageDefinition {
  name: string; description?: string | null; kind: string
  /** Managed by the app (Gears can make it), or connected (managed elsewhere). */
  managed: boolean
  /** Gears only reads it; only a connected storage can be. */
  readOnly: boolean
  /** The largest upload, in MB; null for no limit of its own. */
  maxUploadMb?: number | null
  /** The Vault name of the credential it signs in with, the same in every environment. */
  credential?: string | null
  scan?: Record<string, unknown> | null
  rules?: unknown[] | null
}
/** A storage in an environment: its kind as the environment knows it (null when it doesn't), and whether its location is set there. */
/** A storage in an environment; `indexPipeline` is the pipeline in Development that scans it (null when none does). */
export interface StorageView { storage: StorageDefinition; kind: StorageKind | null; locationSet: boolean; indexPipeline?: string | null }
/** The Index pipeline a connected storage gets when it's saved and nothing scans it yet: how often it scans, or none. */
export type IndexSchedule = 'hourly' | 'daily' | 'manual' | 'none'
const indexQuery = (index?: { schedule: IndexSchedule; at?: string | null }) =>
  index ? `?index=${index.schedule}${index.schedule === 'daily' && index.at ? `&at=${encodeURIComponent(index.at)}` : ''}` : ''
export interface StorageList { commit: string | null; storages: StorageView[]; kinds: StorageKind[] }
/** A file linked to a record: by a File property (its name), or without one (a name of its own, or none). */
export interface LinkedFile { file: StoredFile; property: string | null; linkedAt: string | null; linkedBy: string | null }
/** A file's type: a file type model's name (or Unclassified), and its record's fields. */
export interface FileClassification { fileId: string; type: string; values: Record<string, unknown> | null }
/** A connected storage's last scan in an environment, and the pipeline that scans it (its Index pipeline). */
export interface StorageScanView {
  storage: string; pipeline: string | null; startedAt: string | null; finishedAt: string | null; lastFinishedAt: string | null
  seen: number; added: number; changed: number; removed: number; error: string | null
  /** Why its scans can't be read here (no location yet); null when they can. */
  unavailable: string | null
}
/** Where a storage is in an environment: its kind's settings (the defaults while it isn't set). */
export interface StorageLocation { storage: string; kind: string; settings: Record<string, unknown>; set: boolean }
/** A connector's database kind: a connection to one of Gears' providers, which the connector resolves from its settings and credential. */
export interface DatabaseKind {
  kind: string; name: string; description: string | null; provider: DatabaseProvider; credentials: string | null; settings: NodeSettingField[]
  connector: string | null
}
/** A connector: an outside system's credentials, storages, databases, options and nodes. `shipped` ones come with Gears. */
export interface ConnectorInfo {
  key: string; name: string; description: string | null; icon: string | null; docsUrl: string | null; version: string | null; assembly: string
  credentials: CredentialShape[]; storages: StorageKind[]; options: string[]; nodeTypes: string[]; shipped: boolean
  databases?: DatabaseKind[] | null
  /** Installed for the install (Administration › Connectors) and used by this environment: the server runs it. */
  installed?: boolean
}
/** A connector package an administrator installed for the install (Connectors C5). */
export interface InstalledConnector {
  id: string; version: string; feed: string; authors: string | null; description: string | null; sha256: string
  assembly: string; key: string; name: string; installed: string; installedBy: string
}
/** An installed version: the package, what it provides (null when it couldn't be loaded, with the problem), and the projects using it (Administrators only). */
export interface InstalledConnectorView { package: InstalledConnector; connector: ConnectorInfo | null; problem: string | null; projects: string[] }
/** What an environment can use: Gears' own shapes and storages, and its connectors. */
export interface EnvironmentConnectors { shapes: CredentialShape[]; storages: StorageKind[]; connectors: ConnectorInfo[] }
/** A credential as the Studio edits it: its fields, never its secrets' values (`secretsSet` says which have one). */
export interface CredentialView {
  name: string; description: string | null; shape: string; values: Record<string, unknown>; secretsSet: string[]
  /** For an OAuth 2 sign-in credential: whether it's connected, and until when. */
  signIn?: OAuth2Status | null
  /** For an OAuth 2 sign-in credential: the address to register with the provider. */
  redirectUri?: string | null
}
/** Where an OAuth 2 sign-in credential stands: the server keeps its token fresh while it `canRefresh`. */
export interface OAuth2Status {
  connected: boolean; expiresAt: string | null; canRefresh: boolean; connectedAt: string | null; connectedBy: string | null
  refreshedAt: string | null; error: string | null
}
/** What the sign-in window posts back to the Studio when it ends. */
export interface OAuth2Message { type: 'gears-oauth'; succeeded: boolean; message: string; name: string | null }
/** Whether a credential signed in. */
export interface CredentialTestResult {
  succeeded: boolean; message: string
  /** What the test learned for fields left empty (an SFTP server's host key): put in the form, kept on Save. */
  fill?: Record<string, string> | null
}
/** A page of values an options source gives a picker. */
export interface OptionsPage { items: { value: string; label: string; description: string | null }[]; cursor: string | null }

/** An environment's vault. `available` is false before its database exists. */
export interface VaultListing { available: boolean; message: string | null; secrets: VaultSecret[] }

/** How the connection to a mail server is secured. */
export type MailSecurity = 'Auto' | 'StartTls' | 'Tls' | 'None'

/** An environment's mail server, which its workflows' Email nodes send through. The password is a Vault secret's name. */
export interface MailServerSettings {
  host: string
  port: number
  security: MailSecurity
  user: string | null
  passwordSecret: string | null
  fromAddress: string
  fromName: string | null
}

/** An environment's mail server: no settings until it's set up, and why it can't send yet. */
export interface MailServerInfo { settings: MailServerSettings | null; updatedAt: string | null; updatedBy: string | null; problem: string | null }

// ---- Page Builder ----
// The component types (ComponentCatalog on the server) and pages as saved in .gears/pages/.
export type ComponentPlacement = 'Content' | 'Frame' | 'Page'
export type SlotLayout = 'Grid' | 'Stack'
export type PropertyKind = 'Text' | 'Markdown' | 'Number' | 'Boolean' | 'Choice' | 'Size' | 'Color' | 'Icon' | 'Buttons' | 'Steps' | 'ColumnSpans' | 'Slides' | 'Rules' | 'Options' | 'TreeOptions' | 'Tags' | 'Date' | 'Dates' | 'Time' | 'DateTime' | 'Html' | 'Css' | 'Fields' | 'FormField' | 'ModuleInputs' | 'ModuleDataInputs' | 'ContainerFilters'
  | 'Data' | 'Columns' | 'Chart' | 'Json' | 'Image' | 'Pdf' | 'Total' | 'Images' | 'Gallery' | 'ButtonItems' | 'MenuItems' | 'Link'
export type JsonValue = string | number | boolean | null | JsonValue[] | { [key: string]: JsonValue }
/** A choice; with an icon (a Tabler icon), the inspector shows the icon with the label as its tooltip. */
export interface PropertyOption { value: string; label: string; hint: string | null; icon?: string | null }
export interface PropertyDefinition {
  key: string; label: string; section: string; kind: PropertyKind; default: JsonValue | null
  options: PropertyOption[] | null; units: string[] | null; min: number | null; max: number | null
  maxLength: number | null; bindable: boolean; help: string | null
  /** Shown only while another property has one of these values (booleans as "true"/"false"). */
  showWhen: { key: string; values: string[] } | null
  unit: string | null
  /** For options: each can have an icon. */
  optionIcons?: boolean
  /** For text: what it's picked from (a storage, a file type, several file types); the value stays text. */
  picker?: 'storage' | 'fileType' | 'fileTypes' | null
}
export interface EventDefinition { name: string; label: string; description: string; source: string | null }
export interface MethodParameter { name: string; label: string; kind: PropertyKind; required: boolean }
export interface MethodDefinition { name: string; label: string; description: string; parameters: MethodParameter[] }
/** A container's slot; `layoutProperty` (display) sets grid or stack, and `listProperty` (steps) makes one slot per item, by its id. */
export interface SlotDefinition { name: string; label: string; layout: SlotLayout; layoutProperty: string | null; listProperty: string | null }
/**
 * How a component's height is decided (ComponentCatalog.cs): Hug, as tall as its content, at least
 * its place; Fixed, its place's height; Container, grows with what it holds unless its Height is
 * Fixed, when it scrolls inside its place.
 */
export type ComponentSizing = 'Hug' | 'Fixed' | 'Container'
export interface ComponentType {
  type: string; label: string; icon: string; group: string; description: string; placement: ComponentPlacement
  namePrefix: string; width: number; height: number; sizing: ComponentSizing
  properties: PropertyDefinition[]; events: EventDefinition[]; methods: MethodDefinition[]; slots: SlotDefinition[]
  /** The values others can read of it (expressions: ticketsTable.selectedRow). */
  state: StateDefinition[]
  /** Always as wide as where it is (12 columns): a hero. */
  wholeWidth?: boolean
}
/** A value others can read of a component; its type is text, number, boolean, date, list or object. */
export interface StateDefinition { name: string; type: string; description: string }
/** Something an event handler does; `target` says what its target names (a component, a data item, a variable), or null for none. */
export interface ActionDefinition { name: string; label: string; description: string; target: 'component' | 'dataItem' | 'variable' | null; parameters: MethodParameter[]; canFail: boolean }
/** A page variable: a value kept while the page is open, set by event handlers. */
export interface PageVariable {
  id: string; name: string; type: string; /** A JSON value (unknown here, so the builder's reactive page type stays shallow enough). */ default?: unknown
  /** In a module: an input, set by the page on each Module component; `required` when the page must set it. */
  input?: boolean; required?: boolean
}
/** A module (ModuleService.cs): components on its own grid, its data items, its variables and inputs, and the size it's placed at. */
export interface ModuleDocument {
  version?: number; name: string; description?: string | null; width: number; height: number
  components: PageComponent[]; data?: DataItem[]; variables?: PageVariable[]
  /** Made by Gears from a model (a form or details): which, and whether it's been edited (no longer following it) or its model is gone. */
  generated?: { model: string; kind: string; edited?: boolean; gone?: boolean } | null
}
export interface ModuleSet { commit: string | null; modules: ModuleDocument[]; issues: PageIssue[] }
/** A value the page's address can carry (?ticket=42). */
export interface PageParam { name: string; type: string; default?: string | null }
/** A ready-made version of a component in the Components tab: a type with some properties set (an Email input). */
export interface ComponentPreset {
  id: string; type: string; label: string; icon: string; group: string; description: string; namePrefix: string; props: Record<string, JsonValue>
}
export interface ComponentCatalog {
  columns: number; rowHeight: number; groups: string[]; sections: string[]; actions: ActionDefinition[]; types: ComponentType[]; presets: ComponentPreset[]
  variableTypes: string[]; paramTypes: string[]
  /** A data item's events and methods (it isn't placed, so it has no properties). */
  dataItem: ComponentType
  /** What the Application's footer holds: these component types, and of the page's properties only these. */
  footer: { types: string[]; props: string[] }
}
export interface GridLayout { x: number; y: number; w: number; h: number }
export interface ComponentEventHandler {
  id: string; event: string; source?: string | null; action: string
  target?: string | null; method?: string | null; params?: Record<string, JsonValue>
  /** Turned off: kept, but it doesn't run. */
  disabled?: boolean
  /** Only when: until expressions, one value read ({{ name.value }} or {{ !name.value }}). */
  when?: string | null
  /** For an event's handler: the milliseconds of quiet it waits for. */
  debounce?: number | null
  /** Handlers run after its action (Then; Confirm's OK), and when it fails (Confirm's Cancel). They have no event. */
  onSuccess?: ComponentEventHandler[]; onFailure?: ComponentEventHandler[]
}
export interface PageComponent {
  id: string; type: string; name: string; layout?: GridLayout | null
  props?: Record<string, JsonValue>; slots?: Record<string, PageComponent[]>; events?: ComponentEventHandler[]
}
export interface PageDocument {
  version?: number; name: string; props?: Record<string, JsonValue>
  components?: PageComponent[]; frames?: PageComponent[]; events?: ComponentEventHandler[]
  /** The page's data items, which its components choose from. */
  data?: DataItem[]
  /** Values kept while the page is open, set by event handlers. */
  variables?: PageVariable[]
  /** The values its address can carry, read as page.params. */
  params?: PageParam[]
}
export interface FooterButton { id: string; label: string; variant: 'solid' | 'outline' | 'ghost'; color: string }
export interface ContainerStep { id: string; label: string }
/**
 * A hero's slide: its components are in the hero's slot named by its id, over its background (none,
 * a color, or a picture fitted to it), with an optional fade from a color at one edge to transparent.
 */
export interface HeroSlide {
  id: string; label: string; background: 'none' | 'color' | 'image'
  color?: string | null; image?: MediaSource | null; fit?: 'cover' | 'contain' | null
  fade?: 'none' | 'bottom' | 'top' | 'left' | 'right' | null; fadeColor?: string | null
}
/** An option: its value and label; an icon (a segment control's); in a checkbox tree, the value of the option it sits under. */
export interface SelectOption { value: string; label: string; icon?: string | null; parent?: string | null }
/** A rule an input's value must meet (see pages/validation.ts). */
export interface ValidationRule {
  id: string; rule: 'required' | 'minLength' | 'maxLength' | 'pattern'
  length?: number | null; pattern?: 'email' | 'url' | 'custom' | null; regex?: string | null; message?: string | null
}
export interface PageIssue { page: string; path: string; message: string }
export interface PageSet { commit: string | null; pages: PageDocument[]; issues: PageIssue[] }
/** The Application's footer (.gears/footer.json), a page that holds components only; null until it's built. */
export interface FooterState { commit: string | null; footer: PageDocument | null; issues: PageIssue[] }

/** Files and bytes for one kind of file, or one month (`yyyy-MM`). */
export interface FileTotal { label: string; files: number; bytes: number }

/** How much an environment's file store holds. `available` is false before its database exists. */
export interface FileStorageTotals {
  available: boolean
  message: string | null
  files: number
  bytes: number
  dataSourceFiles: number
  dataSourceBytes: number
  orphanedFiles: number
  orphanedBytes: number
  deletedFiles: number
  deletedBytes: number
  byType: FileTotal[]
  byMonth: FileTotal[]
  largest: StoredFile[]
}

/** Whether a file's status has `flag` ("Attached", "Orphaned", "Deleted" or "Missing"). */
export const hasFileStatus = (file: StoredFile, flag: 'Attached' | 'Orphaned' | 'Deleted' | 'Missing') =>
  file.status.split(',').map(s => s.trim()).includes(flag)

/** An environment's file for a data source, in its Project Database file store; `id` is the file's there. */
export interface DataSourceFile { source: string; fileName: string; size: number; uploadedAt: string; id: string }
/** A property as a load read it; `converters`: the Converters its values went through, in the order tried (none: read plainly). */
export interface DataSourceLoadProperty { name: string; type: PropertyType; column: number; required: boolean; converters?: string[] | null }
export interface DataSourceLoadProblem { line: number; column: number; property: string; value: string; message: string }
/** A builder's own load of one of a data source's models (a workbook's sheet) into memory on the Gears server. */
export interface DataSourceLoad {
  source: string; model: string; sheet: string | null; fileName: string; fileUploadedAt: string; fileChanged: boolean; take: number | null; rows: number
  complete: boolean; milliseconds: number; bytes: number; loadedAt: string; csv: CsvSettings | null; xlsx: XlsxSettings | null; properties: DataSourceLoadProperty[]
  problemCount: number; problems: DataSourceLoadProblem[]
}
export interface DataSourceLoadRows { columns: string[]; rows: unknown[][]; total: number }
export interface ProjectModel {
  document: ModelDocument; provider: Provider; navigations: boolean; references: boolean; migrations: boolean; canEdit: boolean
  /** What's saved and not built yet (Project-Build-Plan step 1). */
  build: BuildPreview
}
/** Development's built commit, and the model saves since that a build would build (risky ones need confirming). */
export interface BuildPreview {
  builtCommit: string | null; saves: number; since: string | null; changes: ModelChange[]; needsConfirmation: boolean
  /** The running parts a build restarts: they read files changed since they started (GET /build only). */
  parts?: { part: 'Api' | 'Worker'; commit: string | null; running: boolean }[]
  /** Whether a build has anything to do. */
  needed?: boolean
}
export interface ModelIssue { path: string; message: string }
export interface ModelChange { risk: 'Safe' | 'Risky' | 'Destructive'; target: string; description: string }
export interface SaveResult { issues: ModelIssue[]; changes: ModelChange[]; needsConfirmation: boolean }
export type BuildStatus = 'Queued' | 'Running' | 'Succeeded' | 'Warning' | 'Failed'
/** The project's Worker: whether it can run one (Gears makes it), whether one is still in its code, and where moving that one puts its node types. */
/** A group of pipelines or workflows (.gears/groups.json): System is Gears' own. */
export interface AutomationGroup { name: string; items: string[]; system: boolean }
export interface ProjectWorkerInfo { hasWorker: boolean; folder: string; nodeProjects: string[]; packages: string[] }
export interface BuildRun { id: string; title: string; status: BuildStatus; commit: string | null; started: string | null; finished: string | null; log: string | null }
export interface Commit { commit: string; author: string; date: string; subject: string }
/** An environment's slug, as addresses name it: `development`, `staging`. */
export type EnvironmentSlug = string
/** A project's environment: up to five, in promote order, Development (order 0) first. */
export interface EnvironmentInfo {
  slug: EnvironmentSlug; name: string; description: string | null; order: number
  configured: boolean; isDefault: boolean; connectionString: string | null; appliedCommit: string | null; appliedAt: string | null
  /** The most rows a page's component reads at once (a table without pages, a CSV download). */
  resultLimit: number
}
export type AppStatus = 'Stopped' | 'Starting' | 'Running' | 'Failed'
/** An environment's app; `address` is the proxy's base path (`/apps/{project}/{environment}/`). */
/** An environment's app: its status, and its address (/apps/{environment}/{stub}/). */
export interface AppInfo { kind: EnvironmentSlug; status: AppStatus; commit: string | null; started: string | null; message: string | null; wanted: boolean; address: string; stub: string }
/** The app's name in its address, whether it's the default (the project's name in kebab case), and the default. */
export interface AppStub { stub: string; isDefault: boolean; default: string }
/** An environment's release: each time its database was brought to a commit, numbered from 1. The newest is its version. */
export interface ReleaseInfo { number: number; commit: string; what: string; by: string; at: string }
export interface AppLogLine { id: number; time: string; error: boolean; text: string }
/** One of an environment's workers (a pool its pipelines' nodes name), and how it runs there. */
export interface EnvironmentWorker { name: string; enabled: boolean; concurrency: number; batchSize: number; nodes: string[] }
export type WorkerChange = Omit<EnvironmentWorker, 'nodes'>
/** How a Worker runs one pool. */
export interface PoolSettings { enabled: boolean; concurrency: number; batchSize: number }
export type WorkerRunBy = 'Gears' | 'Elsewhere'
/** A Worker process that reported in. */
export interface WorkerReport { machine: string; processId: number; pools: string[]; lastSeen: string; started: string }
/** One of an environment's Workers: what it runs, its process when Gears runs it, and what reported in under its id. */
export interface WorkerInstance {
  id: string; runBy: WorkerRunBy; enabled: boolean; pools: string[]; settings: Record<string, PoolSettings>
  status: AppStatus; commit: string | null; started: string | null; message: string | null; wanted: boolean; reports: WorkerReport[]
}
export interface WorkerRequest { runBy: WorkerRunBy; enabled: boolean; pools: string[]; settings: Record<string, PoolSettings> }
/** An environment's Worker: its process (like an app's), the pipelines at its commit and its workers. */
export interface WorkerInfo {
  kind: EnvironmentSlug; status: AppStatus; commit: string | null; started: string | null; message: string | null; wanted: boolean
  hasWorker: boolean; environmentCommit: string | null; pipelines: string[]; unreadable: string[]; workers: EnvironmentWorker[]
  /** The environment's Workers (Project-Build-Plan step 5); saved false while it has only the main one it starts with. */
  instances: WorkerInstance[]; saved: boolean
}
/** A lane of a pipeline, such as Extract & Analyze. */
export interface PipelineStage { id: string; name: string }
/** How often a node tries an item again when it throws, and the wait in between (doubling). */
export interface RetryPolicy { attempts: number; delaySeconds: number; whenQuiet: boolean }
/** A node type placed on a pipeline's canvas, with its settings. */
export interface PipelineNode {
  id: string; type: string; name?: string | null; stage?: string | null; worker: string
  settings: Record<string, unknown>; retry: RetryPolicy; position?: { x: number; y: number } | null
  /** A first step's test data (Trigger-Models-Plan step 4): an object or a list of them, saved with the flow; real runs never read it. */
  testData?: Record<string, unknown> | Record<string, unknown>[] | null
}
/** What a trigger with a model sends (Trigger-Models-Plan step 3): test records put as it puts real ones; `sends` is the first. */
export interface TriggerItemsResult { model: string | null; sends: Record<string, JsonValue> | null; items: Record<string, JsonValue>[]; note: string | null }
/** A node's output connected to another node. */
export interface PipelineConnection { from: string; output: string; to: string }
/** A pipeline as it's saved in .gears/pipelines/{name}.json. */
export interface PipelineDefinition {
  name: string; description?: string | null; stages: PipelineStage[]; nodes: PipelineNode[]; connections: PipelineConnection[]
  /** Days a run's states are kept once it's over; kept for good when empty. */
  keepStatesDays?: number | null
  /** Groups drawn around nodes, only for looks. */
  groups?: CanvasGroup[] | null
}
/** A labelled rectangle on the canvas; `color` is a Tabler color name. */
export interface CanvasGroup { id: string; label?: string | null; x: number; y: number; width: number; height: number; color?: string | null }
/** A problem with a pipeline and where it is (nodes[read], connections[2]); a `code` marks one that depends on the Worker's node types. */
/** A template a pipeline or workflow starts from (File-Storage-Plan S8 step 6), and the values it asks for. */
export interface AutomationTemplateView {
  id: string; kind: 'pipeline' | 'workflow'; title: string; description: string
  parameters: {
    name: string; label: string; description: string | null
    type: 'Text' | 'Number' | 'Storage' | 'FileType' | 'Model' | 'Email' | 'Time' | 'Boolean' | 'Choice'; required: boolean; default: string | null
    /** A Choice's values. */
    choices?: { value: string; label: string }[] | null
  }[]
}
export interface PipelineIssue { severity: 'Error' | 'Warning'; path: string; message: string; code?: 'node-type' | 'output' | null }
export interface PipelineSummary { name: string; description: string | null; nodes: number; connections: number; workers: string[] }
export interface PipelineSet { commit: string | null; pipelines: PipelineSummary[]; unreadable: { file: string; error: string }[] }
export interface PipelineState { commit: string | null; pipeline: PipelineDefinition; issues: PipelineIssue[] }
/** A field of a node type's settings, for the inspector's form. */
export interface NodeSettingField {
  name: string; type: 'text' | 'boolean' | 'choice' | 'number' | 'date' | 'json'; label: string; description: string | null; required: boolean
  /** What it picks, so the inspector offers a picker: a model, a shape, a property (of the model the `of` setting names), a data source, a file or an expression. */
  picks?: 'model' | 'shape' | 'modelOrShape' | 'property' | 'dataSource' | 'file' | 'expression' | 'sourceModels' | 'filters' | 'anyModel' | 'conversions' | 'mappings'
    | 'assignments' | 'cases' | 'script' | 'pairs' | 'secret' | 'names' | 'template' | 'message' | 'pipeline' | 'code' | 'credential' | 'option' | 'storage' | 'fileType' | null
  of?: string | null
  /** For a data source: the kinds it takes (`Csv,Xlsx`); any when unset. For a credential: the shapes' keys. */
  kinds?: string | null
  /** For an option: the connector's options source (`s3.buckets`). */
  source?: string | null
  /** Its value when it isn't set: the settings class's initial value. */
  default?: unknown
  /** For a choice: the values it takes. */
  options?: string[] | null
  /** When it shows: while `setting` has one of `values` (any set value when empty). Always when unset. */
  when?: { setting: string; values: string[] } | null
}
/** What a pipeline's settings can pick from: the project's models and shapes, its data sources, and Development's files. */
/** Where a kind of automation's files are. */
export type AutomationFolder = 'pipelines' | 'workflows'
/** One step of a workflow run: what came in (the first items), how each went, what it sent on. */
export interface WorkflowStepTrace {
  node: string; type: string; started: string; milliseconds: number; input: StepItem[]; inputTotal: number
  outcomes: StepResult['outcomes']; items: StepItem[]; total: number
}
/** A workflow's run on the Gears server; `trace` only when one run is read. */
/** A pipeline's run in an environment, read from its database (A5). */
export interface PipelineRunSummary {
  runId: string; pipeline: string; status: 'Running' | 'Completed' | 'Cancelled'; started: string; startedBy: string | null; commit: string | null
}
export type WorkItemStatus = 'Queued' | 'Running' | 'Done' | 'Failed' | 'Skipped' | 'Review' | 'Cancelled' | 'Delayed' | 'Replaced' | 'RolledBack'
/** A run's counts: items by node and status, by node and output (the canvas), and field results. */
export interface PipelineRunDetail extends PipelineRunSummary {
  nodes: { nodeId: string; status: WorkItemStatus; count: number }[]
  outputs: { nodeId: string; output: string; count: number }[]
  fields: { nodeId: string; field: string; status: string; count: number }[]
  /** When its states were deleted, after the time its pipeline keeps them: it can't be rerun or rolled back. */
  statesDeleted: string | null
}
/** An item at a node: how it went, the state it arrived with (input) and left with (result). */
export interface PipelineRunItem {
  id: string; nodeId: string; status: WorkItemStatus; output: string | null; message: string | null; attempt: number
  source: { type: string; id: string } | null; created: string; started: string | null; finished: string | null
  input: StepState; result: StepState | null
}
/** A record's way through a run, first node first, and where its source record went (in every run). */
export interface PipelineItemPath {
  runId: string; pipeline: string; source: { type: string; id: string } | null; path: PipelineRunItem[]
  lineage: { runId: string; pipeline: string; nodeId: string; kind: string; targetType: string | null; targetId: string | null; created: string }[]
}

/** Items held for a person at a node of a run (decision 35). */
export interface HeldCount { runId: string; pipeline: string; nodeId: string; count: number }
/** A decision on held items: the chosen ones, or every one held at a node. */
export interface HeldRequest {
  decision: 'Approve' | 'Reject' | 'Retry'; items?: string[]; node?: string; corrections?: Record<string, unknown>; reason?: string; output?: string
}
/** Who did what to a run. */
export interface RunEventInfo { action: string; nodeId: string | null; count: number; details: string | null; by: string; at: string }
/** Who did what to one of an environment's runs: the History section's Automation list. */
export interface EnvironmentRunEventInfo extends RunEventInfo { runId: string; pipeline: string }
/** A property's profile (Analyze's, decision 38): presence, values, formats, range and what won't fit the target. */
export interface PropertyProfile {
  property: string; seen: number; null: number; empty: number
  /** The most common values listed, and how many distinct ones were listed; `others` counts the values past the list's limit. */
  common: { value: string; count: number }[]; distinct: number; others: number
  formats: { value: string; count: number }[]; min: string | null; max: string | null; minLength: number | null; maxLength: number | null
  misfits: { value: string; count: number }[]; attention: string[]
}
/** An automation a page can run (decision 42), and the least role that may (decision 43). */
export interface PageActionInfo { kind: 'pipeline' | 'workflow'; automation: string; nodeId: string; role: string }
/** What a page action started: a workflow's run and result, or a pipeline's run with an item per row. */
export interface PageActionResult { kind: string; runId: string | null; status: string; result: unknown; error: string | null; items: number }
/** A Schedule trigger in an environment: what it says, its next times, and how it went last. */
export interface ScheduleInfo {
  kind: 'pipeline' | 'workflow'; automation: string; nodeId: string; nodeName: string | null; description: string; problem: string | null
  next: string[]; lastFired: string | null; lastResult: string | null; missed: boolean
}
export interface ScheduleSet { on: boolean; schedules: ScheduleInfo[] }
/** An Analyze node's profile in a run. */
export interface RunNodeProfile { nodeId: string; target: string | null; items: number; properties: PropertyProfile[] }
/** A model's table, profiled on demand (its first rows, up to a limit). */
export interface ModelProfile { model: string; target: string | null; rows: number; partial: boolean; properties: PropertyProfile[] }
/** What a rerun or a rollback did (A5 step 3). */
export interface ReplayResult { items: number; after: number; skipped: number; deleted: number; restored: number; left: string[] | null }

export interface WorkflowRunInfo {
  id: string; workflow: string; environment: string; trigger: string; status: 'Running' | 'Completed' | 'Failed'; startedBy: string | null
  started: string; finished: string | null; milliseconds: number | null; error: string | null; trace: WorkflowStepTrace[] | null
}
/** An item's state as a step gets and gives it: its values, its shape, and its fields' results. */
export interface StepState {
  values: Record<string, unknown>; shape?: string | null
  fields?: Record<string, { status: 'ok' | 'ignored' | 'needsReview'; source?: string | null; message?: string | null }> | null
}
/** An item a step sent on: out of which output, from which input (or emitted), its state and source record. */
export interface StepItem { input: number | null; output: string | null; state: StepState; source: { type: string; id: string } | null; emitted: boolean }
/** What Execute step did: each input's outcome, the items sent on (at most 200; `total` counts them), what it would have written. */
export interface StepResult {
  outcomes: { input: number; outcome: 'Success' | 'Failure' | 'Skipped' | 'Review' | 'Waiting'; output: string | null; message: string | null }[]
  items: StepItem[]; total: number; writes: { model: string; inserted: number; updated: number }[]; log: string[]; milliseconds: number
}
export interface PipelineChoices {
  models: RecordModel[]; dataSources: { name: string; kind: DataSourceKind }[]; files: string[]
  /** Development's Vault secrets, by name. */
  secrets?: string[]
  /** Development's credentials, by name, with their shapes' keys. */
  credentials?: { name: string; shape: string }[]
  /** The project's Converters: what each gives. */
  converters: { name: string; output: PropertyType }[]
  /** Development's pipelines, by name (Add to pipeline). */
  pipelines?: string[]
  /** Development's storages (`.gears/storage.json`), with whether each is connected (the Storage nodes). */
  storages?: { name: string; kind: string; managed: boolean }[]
}
/** A node type in the Worker's build: what the canvas's palette shows. */
export interface NodeTypeInfo {
  key: string; name: string; category: string | null; description: string | null; gather: 'Item' | 'Batch' | 'Run'; changesShape: boolean
  outputs: string[]; settings: NodeSettingField[]; assembly: string | null
  /** The setting whose values are outputs too: an Extract node's output per model. */
  outputsFrom?: string | null
  /** Its "Add a next step" list; null from a Worker built before kinds. */
  kind?: NodeKind | null
  /** One of Gears' own (Ternary.Gears.Core): offered without a Worker build. */
  standard?: boolean
  /** For a trigger: an example of the item it starts a run with (its fields, and Starting values' Example). */
  sends?: Record<string, JsonValue> | null
  /** The node package it's from. */
  package?: string | null
  /** It runs only in the Worker (the Code node): not in workflows, nor with Execute step. */
  workerOnly?: boolean
  /** The key of the connector it's part of. */
  connector?: string | null
}
export type NodeKind = 'Ai' | 'App' | 'Transform' | 'Flow' | 'Core' | 'HumanReview' | 'Trigger'
/** A node package at the commit: its node types, and whether a Worker has been built with it to list them. */
export interface PalettePackage { id: string; version: string | null; nodeTypes: string[]; read: boolean }
/**
 * The node types at an environment's commit, with no build: Gears' own and the node packages'
 * (`complete` when none waits for a build). `described`: a Worker was built, and the pipelines' checks are from it.
 */
export interface NodeCatalogInfo {
  commit: string | null; described: boolean; since: string | null; builtAt: string | null; nodeTypes: NodeTypeInfo[]
  pipelines: { name: string; issues: PipelineIssue[] }[]; unreadable: { file: string; error: string }[]
  packages?: PalettePackage[]; complete?: boolean
}
export interface MigrationStep { category: string; operation: string; succeeded: boolean; changed: boolean; pending: string[] | null; script: string | null }
/** What runs where in an environment (Project-Dashboard-Plan step 4): Gears' version, the project's
 * Ternary.Data pin beside the one this Gears ships, and the parts wanted running that are behind its commit. */
export interface EnvironmentVersions {
  gears: string
  ternaryData: { pinned: string | null; shipped: string | null }
  parts: { part: 'Api' | 'Worker'; commit: string | null; running: boolean; workerId: string }[]
}
export interface PromotionPlan {
  target: EnvironmentSlug
  source: EnvironmentSlug
  commit: string | null
  current: string | null
  commits: Commit[]
  migrations: MigrationStep[] | null
  configured: boolean
  upToDate: boolean
  changesDatabase: boolean
}

// Queries (see Ternary.Data.Query): a neutral query the server translates for the provider.
export type FieldType = 'Key' | 'Text' | 'Integer' | 'Decimal' | 'Double' | 'Boolean' | 'DateTime' | 'Date' | 'Time' | 'Guid'
export type FilterOperator = 'Equals' | 'NotEquals' | 'Contains' | 'NotContains' | 'StartsWith' | 'EndsWith' | 'GreaterThan'
  | 'GreaterThanOrEqual' | 'LessThan' | 'LessThanOrEqual' | 'Between' | 'In' | 'NotIn' | 'IsEmpty' | 'IsNotEmpty'
export interface FilterCondition { kind: 'condition'; field: string; operator: FilterOperator; value?: string | null; values?: string[] | null }
export interface FilterGroup { kind: 'group'; logic: 'And' | 'Or'; children: (FilterGroup | FilterCondition)[] }
export type DateBucket = 'Year' | 'Month' | 'Day'
export type AggregateFunction = 'Count' | 'Sum' | 'Average' | 'Minimum' | 'Maximum'
/** A field to group by; dates by year, month or day. */
export interface QueryGroup { field: string; bucket?: DateBucket | null }
/** A total; `field` null counts rows, `name` null gets "Count" or "Sum of Total". */
export interface QueryAggregate { function: AggregateFunction; field?: string | null; name?: string | null }
/** Which rows a join keeps: only those with a match, or every row (its fields empty without one). */
export type JoinKind = 'Inner' | 'Left'
/** A pair of fields a join matches: one of what it's joined to, then one of the joined model. */
export interface JoinMatch { from: string; to: string }
/**
 * Another model joined to the rows. Its fields are named `{name}.{field}` everywhere a field is
 * named. `relation`: the relationship it follows (Gears works out `on` from it); otherwise `on`
 * matches the fields. `from`: an earlier join's name, or empty for the main model.
 */
export interface QueryJoin { name: string; source: string; from?: string | null; kind: JoinKind; relation?: string | null; on: JoinMatch[] }
/** A many-to-many's join table. */
export interface QueryLink { table: string; schema?: string | null; from: JoinMatch; to: JoinMatch }
/**
 * A relationship a model's queries can join along: its own name, or `{Model}.{Relation}` for the
 * other side of one another model holds; `many` when a row can match several.
 */
export interface QueryRelation { name: string; target: string; many: boolean; on: JoinMatch[]; link?: QueryLink | null }
export interface QueryModel {
  source: string
  joins?: QueryJoin[]
  columns: string[]
  /** With groups or aggregates the query summarizes: a row per group, its columns the groups then the totals. */
  groupBy?: QueryGroup[]
  aggregates?: QueryAggregate[]
  filter: FilterGroup | null
  sort: { field: string; descending: boolean }[]
  skip: number
  take: number | null
}
/** `group`: the Studio's own, for listing a query's fields under their model or join. */
export interface QueryField { name: string; type: FieldType; nullable: boolean; operators: FilterOperator[]; group?: string }
export interface QuerySource { name: string; fields: QueryField[]; relations?: QueryRelation[] }
/**
 * canRaw: whether the caller may write queries by hand (a database's are read-only, for Builders).
 * datasets: the Project Database's datasets, which queries join (a dataset property's values) but don't query on their own.
 */
export interface QuerySchema {
  provider: Provider; dialect: string; language: string; canWrite: boolean; canRaw?: boolean; sources: QuerySource[]; datasets?: QuerySource[]
}
export interface Translation { dialect: string; text: string; language: string; warnings: string[]; columns: { name: string; type: FieldType }[] }
export interface QueryResult {
  columns: { name: string; type: FieldType | null }[]
  rows: unknown[][]
  total: number | null
  affected: number | null
  truncated: boolean
  milliseconds: number
}

export interface SavedQueryInput { name: string; shared: boolean; mode: 'Builder' | 'Editor'; definition: string }
export interface SavedQuery extends SavedQueryInput { id: string; ownerName: string; mine: boolean; canEdit: boolean; updated: string }

export interface QuerySort { field: string; descending: boolean }

// The App Builder's settings (see AppBuilderEndpoints.cs), in git beside the pages: whether the
// project has an Application, its theme (look and layout), logo and menu.
export interface AppTheme {
  accent?: string | null; font?: ThemeFont | null; base?: ThemeBase | null; radius?: ThemeRadius | null; density?: ThemeDensity | null
  nav?: ThemeNav | null; navFoldable?: boolean | null; navSticky?: boolean | null; navFloating?: boolean | null; container?: ThemeContainer | null
  /** Colors as #rrggbb; empty or unset for the theme's own. */
  navColor?: string | null; navText?: string | null
  footer?: boolean | null; footerColor?: string | null; footerText?: string | null
}
export interface AppMenuItem { name: string; children: AppMenuItem[] }
export interface AppNavigation {
  menu: AppMenuItem[]; hidden: string[]; access: Record<string, string[]>; files?: AppFilesPage | null
  /** Pages anyone signed in to Gears can open, to view (AU11): a shared dashboard, a landing page, a contact form. */
  signedIn?: string[]
  /** Each page's header is a breadcrumb trail by its place in the menu, ending in its title. */
  breadcrumbs?: boolean
}
/** The app's built-in Files page (File-Storage-Plan S7 step 6): in the menu as the page named `$files`; null title and icon for "Files" and "folders". */
export interface AppFilesPage { title: string | null; icon: string | null }
/** The Files page's name in the menu, the hidden pages and the groups' limits. */
export const filesPageName = '$files'

/** `logo`: whether there is one, fetched from `logoUrl`. */
/** `frameDomains`: the sites a page's iframes may show (null: any). */
/** What a model in the API Builder is: the Project Database's, a dataset, or an External Data Source's (read only). */
export type ApiModelKind = 'Model' | 'Dataset' | 'External' | 'Database'
/** A model as the API Builder lists it, with what service and user keys may do with it; `changed` when it isn't the default. */
export interface ApiEndpoint { model: string; kind: ApiModelKind; source: string | null; include: boolean; create: boolean; read: boolean; update: boolean; delete: boolean; changed: boolean; writable?: boolean }
export interface ApiEndpointSetting { model: string; include: boolean; create: boolean; read: boolean; update: boolean; delete: boolean }
/** `documentation`: whether the API documentation is published, once an environment has this commit. */
export interface ApiBuilderState { commit: string | null; endpoints: ApiEndpoint[]; documentation: boolean }
/**
 * An environment's API documentation: its OpenAPI document (`spec`, null while the environment has no
 * commit), whether anyone with `address` (`/docs/{environment}/{stub}`) reads it, and when it last changed.
 */
export interface ApiDocs {
  published: boolean; address: string; commit: string | null; release: string | null
  builtAt: string | null; reason: 'applied' | 'requested' | null; hash: string | null; spec: Record<string, unknown> | null
}

// ---- File Categories (Schema › File Categories, File-Storage-Plan S6b): every file type is in one ----
/** One of the project's categories. `fileTypes` are the Model Builder's (each file type model names its category). */
export interface FileCategory { name: string; description?: string | null; fileTypes: string[]; originalName?: string | null }
/** A reserved category: built in, with the system's own file types (Unclassified; DataSourceFile). */
export interface ReservedFileCategory { name: string; description: string; fileTypes: string[] }
/** The categories at the head of Development; `unplaced`: file type models in no category yet. */
export interface FileCategoriesState { commit: string | null; categories: FileCategory[]; reserved: ReservedFileCategory[]; unplaced: string[] }
/** What a category grant allows: see, add, change, move, delete, and manage holds (enforced from S9). */
export interface FilePermissions { see: boolean; add: boolean; change: boolean; move: boolean; delete: boolean; manageHolds: boolean }
/** A grant to a User Group (by name) or a role below Builder (Viewer, Editor). */
export interface FileGrant { grantee: string; kind: 'Group' | 'Role'; permissions: FilePermissions; updatedAt?: string | null; updatedBy?: string | null }
/** A category's grants in an environment; `known`: false for a category the environment doesn't have (its grants do nothing). */
export interface CategoryGrants { category: string; reserved: boolean; known: boolean; grants: FileGrant[] }
// ---- The File Explorer (File-Storage-Plan S7): the Gears server's explorer routes ----
/** A drive: App files (id "") or a storage, read-only or unavailable here. */
export interface ExplorerDriveView { id: string; name: string; kind: string | null; readOnly: boolean; unavailable: string | null }
/** A file or folder as the explorer lists it, with what the caller may do with it. */
export interface ExplorerEntryView {
  id: string; name: string; folder: boolean; size: number | null; modifiedAt: string | null; mimeType: string | null; fileType: string | null
  can: { rename: boolean; move: boolean; delete: boolean }
}
export interface ExplorerPageView { items: ExplorerEntryView[]; cursor: string | null }
/** A file's link to a record. */
export interface ExplorerLinkView { model: string; record: string; property: string | null; linkedAt: string | null; linkedBy: string | null }
/** A file's or folder's details, for the info panel. */
export interface ExplorerDetailsView {
  entry: ExplorerEntryView; drive: string; path: string | null; status: string; uploadedAt: string | null; uploadedBy: string | null
  tags: string[]; metadata: Record<string, string>; links: ExplorerLinkView[]
}
/** An automation the File Explorer's Run workflow… can run (an Explorer action trigger), and what it takes. */
export interface ExplorerActionView {
  kind: 'pipeline' | 'workflow'; automation: string; nodeId: string; label: string; role: ProjectRole; takes: 'Files' | 'Folders'; fileTypes: string[]
}
/** What an Explorer action started: a workflow's run per item, or a pipeline's one run. */
export interface ExplorerActionResultView {
  kind: 'pipeline' | 'workflow'; automation: string
  runs: { runId: string | null; status: string; error: string | null; items: number; item: string | null }[]
}
/** Something that happened to a file or folder. */
export interface ExplorerEventView { action: string; at: string; by: string | null; detail: string | null }

/** A file type someone may give files they add (classifying at upload), with its category and fields. */
export interface AddableFileType { name: string; category: string | null; description: string | null; properties: PropertyModel[] }
/** A file type, and its fields' values, to upload files with. */
export interface FileAnswer { type: string; values: Record<string, unknown> }
/** An environment's grants, kept in its Project Database; unavailable before it has one. */
export interface FileGrantsState { available: boolean; message: string | null; categories: CategoryGrants[] }

// ---- Converters (Schema › Converters): turn an incoming value into a property's type ----
/** A text Converter's casing (Ternary.Data's CasingOption). */
export type ConverterCasing = 'PascalCase' | 'CamelCase' | 'UnderScoreCamelCase' | 'KebabCase' | 'SnakeCase' | 'MacroCase' | 'TrainCase'
  | 'TitleCase' | 'LowerCase' | 'UpperCase'
/** One preparing step: `find` removed (`with` null), or replaced with `with`. */
export interface ConverterReplace { find: string; with: string | null }
/** One of a property's Converters (by name), for values from `source` (an External Data Source) or, when null, any source. */
export interface PropertyConversion { converter: string; source: string | null }
/** A property's Converters, in the order they're tried. */
export interface ConverterUse { model: string; property: string; converters: PropertyConversion[] }
export interface ConverterDefinition {
  name: string
  /** On a save: its name when read (null when new), so a rename keeps the properties' uses. Never saved. */
  originalName?: string | null
  description: string | null
  output: PropertyType
  replace: ConverterReplace[]
  trim: boolean
  /** The incoming value's culture; null for Invariant. */
  culture: string | null
  numberStyles: string[]
  dateStyles: string[]
  dateFormats: string[]
  datePattern: string | null
  extract: string | null
  casing: ConverterCasing | null
}
export interface ConvertersState { commit: string | null; converters: ConverterDefinition[]; uses: ConverterUse[] }
export interface ConverterIssue { path: string; message: string }
export interface ConverterOptions { cultures: { name: string; label: string }[]; numberStyles: string[]; dateStyles: string[] }
/** What a Converter made of a sample value: its value as text (the same in every culture), or why it failed, and each step. */
export interface ConverterTestResult { input: string | null; success: boolean; value: string | null; problem: string | null; steps: { step: string; value: string }[] }
/** Who an Api Key acts for: a service (made by a Builder), or the user who made it. */
export type ApiKeyKind = 'Service' | 'User'
/** An Api Key as listed: never the key itself, only its first characters. */
export interface ApiKey { id: string; kind: ApiKeyKind; name: string; prefix: string; createdAt: string; createdBy: string; lastUsed: string | null; mine: boolean }

export interface AppBuilderSettings {
  commit: string | null; hasApplication: boolean; theme: AppTheme; navigation: AppNavigation; logo: boolean; frameDomains: string[] | null
  /** Whether Gears makes a form and a details module for each model. */
  makeForms: boolean
  /** Whether pages' Run script handlers run, and how long one may, in seconds. */
  scripts: boolean; scriptSeconds: number
}

// What the app runtime renders for an environment (see RuntimeEndpoints.cs).
export interface RuntimeRelation { name: string; kind: 'HasOne' | 'HasMany'; target: string; inverseProperty: string | null; foreignKey: string | null; inverseKey: string | null }
/** A key a model's records hold: a has-one's (`CustomerId`), or one another model's single-sided has many keeps on it (`OrderId`). */
export interface RuntimeKey { name: string; target: string }
export interface RuntimeModel { name: string; route: string; display: string; properties: PropertyModel[]; relations: RuntimeRelation[]
  keys?: RuntimeKey[] | null
  /** When it's a dataset: whether properties hold several of its values, and whether users can add values. */
  dataset?: { multiple: boolean; allowNew: boolean; sort: DatasetSort } | null }
export interface Runtime {
  environment: EnvironmentSlug; commit: string | null; role: ProjectRole; app: AppInfo; builder: AppBuilderSettings | null
  models: RuntimeModel[]; pages?: PageDocument[] | null; modules?: ModuleDocument[] | null
  /** The footer at that commit (shown while the theme turns it on); null when none is built. */
  footer?: PageDocument | null
  /** The most rows a page's component reads at once (a table without pages, a CSV download). */
  resultLimit?: number
  /** The caller's User Groups in the environment, by name (`{{ user.groups }}`). */
  groups?: string[] | null
  /** The built-in Files page, when the app has one and the caller may open it; `api` is the app's routes under its address (`api/{interface}`). */
  files?: { title: string; icon: string; api: string } | null
  /** The project's name. */
  project?: string | null
  /** The environments whose apps the caller can open, to switch between (AU11: someone given apps, only theirs). */
  environments?: RuntimeEnvironment[] | null
  /** How the caller, who isn't on the project, opens the app (AU11); null for a member. */
  audience?: AppAudience | null
}

/** An environment whose app the caller can open. */
export interface RuntimeEnvironment { slug: EnvironmentSlug; name: string }
/** How someone who isn't on a project opens its app (AU11): given it, or only signed in (the pages open to everyone). */
export type AppAudience = 'Granted' | 'SignedIn'
/** An app someone can open (AU11): `member` when they're on the project too. */
export interface AppListItem { projectId: string; name: string; description: string | null; member: boolean; environments: RuntimeEnvironment[] }
/** An environment's app given to a user or a server group (AU11). */
export interface AppGrant { id: string; environment: EnvironmentSlug; userId: string | null; groupId: string | null; name: string; email: string | null; members: number }

// Data components (see PageDataService.cs): the page's data items, what a component reads of one, and its rows.
/**
 * One of a component's filters: a field compared with a fixed value (or values), another
 * component's value, or an expression's, worked out where the component is.
 */
export interface DataFilter {
  field: string; operator: FilterOperator; value?: string | null; values?: string[] | null; component?: string | null
  /** An expression whose value is the filter's ({{ project.record.Id }}). */
  expression?: string | null
  /** When a component's or an expression's value is empty: skip the condition (the default), match no row, or match rows whose field is empty. */
  whenEmpty?: FilterWhenEmpty | null
}
export type FilterWhenEmpty = 'Skip' | 'None' | 'Empty'
/**
 * A container's filter: a model's (of the Project Database, or an External Data Source's), which every
 * component inside the container reading a Model item of that model adds to its own.
 */
export interface ContainerFilter extends DataFilter { model: string; source?: string | null }
export interface DataSort { field: string; descending: boolean }
/** What a data item is: a model's rows, one record, or a shared saved query's rows. */
export type DataItemKind = 'model' | 'record' | 'query'
/**
 * A data item (page format 4): named data on a page, which its components read, each filtering and
 * sorting its own rows. `source` null for the Project Database. A child item (`parent`) follows a
 * relation of its parent Record item: a has-one is a Record item, a has-many a Model item.
 */
export interface DataItem {
  id: string; name: string
  /** model when none. */
  kind?: DataItemKind
  source: string | null; model: string | null
  /** A Query item's saved query, by id. */
  query: string | null
  /** A Record item that isn't a child: which record, an expression such as {{ page.params.id }}. */
  recordId?: string | null
  /** A Record item that isn't a child: the field it's found by; none for Id. */
  recordField?: string | null
  /** A child item: its parent Record item, by id, and the relation of the parent's model it follows. */
  parent?: string | null
  relation?: string | null
  /** A Model item: the has-one relations whose records each row carries (row.Client). */
  include?: string[] | null
  /** How often it's read again, in seconds (5 to 86,400); none for never. Its children are read with it. */
  refreshSeconds?: number | null
  /** What happens on its events (the catalog's dataItem type: load, error, a record's notFound). */
  events?: ComponentEventHandler[]
  /**
   * A module's data input: a Record or Model item the page gives it, mapped in its Module component's
   * dataInputs to one of the page's items, which it reads as. Unmapped, it reads nothing.
   */
  input?: boolean
}
/** A data item's kind (model when it has none). */
export const kindOf = (item: Pick<DataItem, 'kind'>): DataItemKind => item.kind ?? 'model'
/**
 * A component's data: the data item it reads, rows per page (0: none), and its own filters (all of
 * which hold), sort, and transformer (JavaScript, in the sandbox, given `rows`, returning the rows it shows).
 */
export interface DataBinding { item: string | null; pageSize: number; filters: DataFilter[]; sort: DataSort | null; transform?: string | null }
export type ColumnFormat = 'auto' | 'text' | 'number' | 'currency' | 'percent' | 'date' | 'dateTime' | 'time' | 'boolean' | 'tag' | 'link' | 'email' | 'relation'
/**
 * A table's column: a field, its heading, whether it's hidden, and how it looks: its format (auto
 * goes by the field's type), width in px (none: auto), alignment, and the format's options.
 */
export interface DataColumn {
  field: string; label?: string | null; hidden?: boolean
  format?: ColumnFormat; width?: number | null; align?: 'auto' | 'left' | 'center' | 'right'
  decimals?: number | null; currency?: string | null; dateFormat?: string | null
  /** An Editable table's column: whether its cells can be edited (on unless switched off). */
  editable?: boolean
  /** A tag column's colors, by value (or, for a relation, by the related record's name). */
  tagColors?: Record<string, string> | null
}
/** A chart series' total: an aggregate, or `None` for a summarizing query's own column. */
export type ChartAggregate = AggregateFunction | 'None'
/** A chart's series: a field (none to count rows), its total, label, how it's drawn and its color. */
export interface ChartSeriesMapping { field?: string | null; aggregate: ChartAggregate; label?: string | null; type?: 'bar' | 'line' | 'area' | null; color?: string | null }
/**
 * A chart's fields (see PageDataService.cs, ChartMapping): its X axis (a date by year, month or
 * day), a second field (a heat map's Y, a sankey's targets, sub-groups, a scatter's Y), a bubble's
 * size, a split into a series per value, and its series; the most groups, and their order.
 */
export interface ChartMapping {
  x?: { field: string; bucket?: DateBucket | null } | null
  y?: string | null; size?: string | null; splitBy?: string | null
  series: ChartSeriesMapping[]
  limit: number; order: 'x' | 'value'; descending: boolean
}
/** What a relation's key points to: a model or a dataset, and the property that names its records. */
/** What a relation's key points to; a dataset's values (key: its data value, name: its display), which its filters name. */
export interface PageDataRelation { target: string; display: string; dataset: boolean; values?: { key: string; name: string | null }[] | null }
export interface PageDataField { name: string; type: FieldType; nullable: boolean; operators: FilterOperator[]; relation?: PageDataRelation | null
  /** A database's key that the database makes, which forms and tables don't edit. */
  generated?: boolean
  /** A File property: its value is a FileValue, as JSON. */
  file?: boolean
  /** A Files property: a list of File values. It isn't filtered or sorted on. */
  multiple?: boolean
  /** Its Form tab: how an input for it starts. */
  form?: PropertyForm | null }
/**
 * A relation of a model that a child item can follow, and a Model item include (a has-one): the
 * model's field it starts from (`key`) and the target's it matches (`targetKey`). A has-many
 * (`many`) is the other side of a key the target holds (Task.Project from a Project).
 */
export interface PageDataRelated { name: string; target: string; many: boolean; key: string; targetKey: string }
/** `related`: its relations; none for a file's model. */
export interface PageDataModel { name: string; fields: PageDataField[]; related?: PageDataRelated[] | null }
/** A data source: the Project Database (`name` null) or an External Data Source. */
/** `writable`: a database on a read-write connection, whose records forms and Editable tables save through the app. */
export interface PageDataSource { name: string | null; label: string; kind: 'Database' | 'Csv' | 'Xlsx'; models: PageDataModel[]; writable?: boolean }
/** A shared saved query made in the Query Builder; `columns` empty for all the model's fields. */
/** A card's total of its data's rows; `trend` the same total over recent periods by a date field (a sparkline's). */
export interface CardTotal {
  aggregate: AggregateFunction; field?: string | null
  trend?: { field: string; bucket: DateBucket; periods?: number } | null
}
/** Where an image or PDF comes from: a file kept with the pages, File Storage (by name), or a URL. */
export interface MediaSource { from: 'page' | 'storage' | 'url'; name?: string | null; url?: string | null }
/** An image grid's own picture. */
export interface GridImage { src: MediaSource; alt?: string | null; caption?: string | null }
/** An image grid's fields, when its pictures are a model's rows: the image field, what it holds, and the caption and alt fields. */
export interface GalleryFields { image?: string | null; from: 'url' | 'storage' | 'page'; caption?: string | null; alt?: string | null }
/** A file kept with the pages: an image or PDF a Builder placed on them (see PageFileService.cs). */
export interface PageFile { name: string; size: number; contentType: string; updated: string }
/** `fields`: a joined query's fields (the joined ones named by their join, Customer.Name); null for one that doesn't join. */
export interface PageDataQuery { id: string; name: string; source: string | null; model: string; columns: string[]; summarizes: boolean; fields?: PageDataField[] | null }
/** The records a relation's key can point to, by name (an Editable table's editor); `more` when there were more than given. */
/** A relation key's choices: each record's key and name; a dataset's, its data value too. */
export interface PageDataChoices { choices: { key: string; name: string | null; value?: string | null }[]; more: boolean }
export interface PageDataSchema { sources: PageDataSource[]; queries: PageDataQuery[] }
/**
 * A page of a data item's rows: the saved page's item by name (`page`, `item`), or on the builder's
 * canvas the unsaved item itself (`definition`); `values` are the components' values its filters take.
 */
export interface PageDataRequest {
  page?: string | null; item?: string | null; component?: string | null; definition?: DataItem | null; values?: Record<string, JsonValue>
  /** On the canvas, a child item's parent's unsaved item. */
  parentDefinition?: DataItem | null
  /** A module's data item: by the module's name (and `item`, `component`) rather than a page's. */
  module?: string | null
  /** A module's data input: the page and Module component that place the module, whose mapping it reads by. */
  placement?: { page: string; component: string } | null
  filter: FilterGroup | null; sort: QuerySort[]; skip: number; take: number
  /** A chart's groups and totals: the rows come back one per group, the groups' columns then the totals'. */
  groupBy?: QueryGroup[]; aggregates?: QueryAggregate[]
  /** Relations' key columns to name. */
  related?: string[]
}
export interface PageDataResult {
  /** `included`: a column the page adds for an included relation (see withIncluded); tables show it only when it's chosen. */
  columns: { name: string; type: FieldType | null; included?: boolean }[]; rows: unknown[][]; total: number | null
  /** For each key column asked for: its keys and the names of the records they point to. */
  related?: Record<string, Record<string, string | null>> | null
  /** For each has-one a Model item includes: the field its records are found by (`key`), and by that field's value, the record. */
  included?: Record<string, PageDataIncluded> | null
  /** A child item's: what keeps a record under its parent's. */
  child?: PageDataChild | null
}
export interface PageDataIncluded { key: string; values: Record<string, Record<string, unknown>> }
/**
 * What a child item's records are kept to its parent's by. A has-many's (`many`): a new record's
 * `targetKey` is `value`, the parent's `key`. A has-one's: the parent's `key` holds the record's
 * `targetKey`. `value` null without a parent record: nothing can be added then.
 */
export interface PageDataChild { relation: string; many: boolean; key: string; targetKey: string; value: string | null }

/**
 * A page of rows with each included has-one as a column of its own: the related record, or null
 * when its key has none. Rows are then read as any column is: row.Client.Name.
 */
export function withIncluded(result: PageDataResult): PageDataResult {
  const included = Object.entries(result.included ?? {})
  if (!included.length) return result
  const columns = [...result.columns]
  const added: { at: number; included: PageDataIncluded }[] = []
  for (const [name, relation] of included) {
    const at = result.columns.findIndex(c => c.name === relation.key)
    if (at < 0 || columns.some(c => c.name === name)) continue
    columns.push({ name, type: null, included: true })
    added.push({ at, included: relation })
  }
  const keyText = (v: unknown) => (v === null || v === undefined ? '' : String(v))
  const rows = result.rows.map(row => [...row, ...added.map(a => a.included.values[keyText(row[a.at])] ?? null)])
  return { ...result, columns, rows }
}
/** A record as the app's API returns it: camelCase properties, plus id. */
export type AppRecord = Record<string, unknown> & { id: string }
export interface RecordQuery { filter: FilterGroup | null; sort: QuerySort[]; skip: number; take: number }

/** A failed API call: the problem's title and error code. */
export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string, public body?: any) {
    super(message)
  }
}

/** Called when a response means the session is gone or setup is needed; the router installs it. */
export const hooks = { onAuthError: (_e: ApiError) => {} }

// A file (Blob) is sent as the body itself, with its type; anything else as JSON.
/** This browser's time zone (IANA), for placeholders' dates read where the reader is. */
export const localZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'

async function request<T>(method: string, path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const file = body instanceof Blob ? body : null
  const response = await fetch(`/api${path}`, {
    method,
    signal,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': file ? file.type || 'application/octet-stream' : 'application/json' },
    body: body === undefined ? undefined : file ?? JSON.stringify(body)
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

/**
 * Posts `body` and reads the answer as it streams: one JSON event a line, each given to `onEvent`
 * (AI-Studio-Plan step 3). A problem before it starts (no access, AI off) is thrown as other calls' are.
 */
async function streamEvents(path: string, body: unknown, onEvent: (event: AiEvent) => void, signal?: AbortSignal): Promise<void> {
  const response = await fetch(`/api${path}`, {
    method: 'POST', signal, credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  })
  if (!response.ok || !response.body) {
    const text = await response.text()
    const data = text ? JSON.parse(text) : undefined
    throw new ApiError(response.status, data?.error ?? 'error', data?.title ?? `Request failed (${response.status}).`, data)
  }
  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  for (;;) {
    const { value, done } = await reader.read()
    buffer += decoder.decode(value ?? new Uint8Array(), { stream: !done })
    let at: number
    while ((at = buffer.indexOf('\n')) >= 0) {
      const line = buffer.slice(0, at).trim()
      buffer = buffer.slice(at + 1)
      if (line) onEvent(JSON.parse(line) as AiEvent)
    }
    if (done) break
  }
  if (buffer.trim()) onEvent(JSON.parse(buffer) as AiEvent)
}

/** Each project's app stub, once read: the app's name in its address. */
const appStubs = new Map<string, Promise<string>>()
/** A project's app stub, read once (and again after it changes); the project's id, which Gears redirects, if it can't be read. */
export function appStubOf(projectId: string): Promise<string> {
  let stub = appStubs.get(projectId)
  if (!stub) {
    stub = request<AppStub>('GET', `/projects/${projectId}/app-stub`).then(s => s.stub).catch(() => {
      appStubs.delete(projectId)
      return projectId
    })
    appStubs.set(projectId, stub)
  }
  return stub
}

/**
 * A call to an environment's app through the Gears proxy (/apps/{environment}/{stub}/…). Its
 * errors are Gears problems (no access, not running) or the app's own `{ detail }`.
 */
async function appRequest<T>(projectId: string, environment: EnvironmentSlug, path: string, method = 'GET', body?: unknown, signal?: AbortSignal,
  extra?: Record<string, string>): Promise<T> {
  const address = await appAddress(projectId, environment)
  // A file's content (a Blob) or a form goes as it is; anything else as JSON.
  const raw = body instanceof Blob || body instanceof FormData
  const response = await fetch(`${address}${path}`, {
    method,
    signal,
    credentials: 'same-origin',
    headers: { ...(body === undefined || raw ? {} : { 'Content-Type': 'application/json' }), ...extra },
    body: body === undefined ? undefined : raw ? body as BodyInit : JSON.stringify(body)
  })
  if (response.status === 204) return undefined as T
  const text = await response.text()
  let data: any
  try { data = text ? JSON.parse(text) : undefined } catch { data = undefined }
  if (!response.ok) {
    const message = response.status === 405 && path.endsWith('/query')
      ? "This app's Ternary.Data is older than the app runtime. A Builder can update it with Update database on the Environment Overview page."
      : data?.title ?? data?.detail ?? `The app answered ${response.status}.`
    const error = new ApiError(response.status, data?.error ?? 'error', message, data)
    if (['unauthorized', 'password_change_required'].includes(error.code)) hooks.onAuthError(error)
    throw error
  }
  return data as T
}

/** An environment's app's address through the Gears proxy: /apps/{environment}/{stub}/. */
export async function appAddress(projectId: string, environment: EnvironmentSlug): Promise<string> {
  const stub = await appStubOf(projectId)
  // Before stubs the address was /apps/{project}/{environment}/, which Gears still redirects.
  return stub === projectId ? `/apps/${projectId}/${environment.toLowerCase()}/` : `/apps/${environment.toLowerCase()}/${stub}/`
}

/** A file as the app stored it (its descriptor). */
export interface AppStoredFile { id: string; fileName: string; size: number; mimeType: string | null }

/**
 * The app's own File Explorer routes (Ternary.Data.Api's `storage/...` and `files`, under `api`, the
 * runtime's `files.api`), through the proxy with the caller's rules: the app's built-in Files page.
 */
export const appStorage = {
  drives: (projectId: string, environment: EnvironmentSlug, api: string) => appRequest<ExplorerDriveView[]>(projectId, environment, `${api}/storage/drives`),
  list: (projectId: string, environment: EnvironmentSlug, api: string, drive: string, folder: string | null, cursor?: string | null) =>
    appRequest<ExplorerPageView>(projectId, environment, `${api}/storage/list?drive=${encodeURIComponent(drive)}${folder ? `&folder=${encodeURIComponent(folder)}` : ''}${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''}`),
  createFolder: (projectId: string, environment: EnvironmentSlug, api: string, drive: string, parent: string | null, name: string) =>
    appRequest<ExplorerEntryView>(projectId, environment, `${api}/storage/folders`, 'POST', { drive, parent, name }),
  rename: (projectId: string, environment: EnvironmentSlug, api: string, item: string, name: string) =>
    appRequest<ExplorerEntryView>(projectId, environment, `${api}/storage/items/${encodeURIComponent(item)}/name`, 'PUT', { name }),
  move: (projectId: string, environment: EnvironmentSlug, api: string, items: string[], folder: string | null) =>
    appRequest<void>(projectId, environment, `${api}/storage/move`, 'POST', { items, folder }),
  remove: (projectId: string, environment: EnvironmentSlug, api: string, items: string[]) =>
    appRequest<void>(projectId, environment, `${api}/storage/delete`, 'POST', { items }),
  copy: (projectId: string, environment: EnvironmentSlug, api: string, item: string, drive: string, folder: string | null, signal?: AbortSignal) =>
    appRequest<ExplorerEntryView>(projectId, environment, `${api}/storage/copy`, 'POST', { item, drive, folder }, signal),
  transfer: (projectId: string, environment: EnvironmentSlug, api: string, item: string, drive: string, folder: string | null, signal?: AbortSignal) =>
    appRequest<ExplorerEntryView>(projectId, environment, `${api}/storage/transfer`, 'POST', { item, drive, folder }, signal),
  /**
   * Uploads a file into a folder of a drive: in one request up to singleUploadBytes, else in parts
   * (an upload session; a storage's minimum part size is kept). `progress` hears the bytes sent.
   */
  upload: async (projectId: string, environment: EnvironmentSlug, api: string, drive: string, folder: string | null, file: File,
    progress?: (sent: number) => void, signal?: AbortSignal) => {
    const files = `${api}/files`
    if (file.size <= singleUploadBytes) {
      const form = new FormData()
      form.append('file', file, file.name)
      const query = [drive ? `storage=${encodeURIComponent(drive)}` : '', folder ? `folder=${encodeURIComponent(folder)}` : ''].filter(Boolean).join('&')
      const stored = await appRequest<AppStoredFile>(projectId, environment, query ? `${files}?${query}` : files, 'POST', form, signal)
      progress?.(file.size)
      return stored
    }
    let session = await appRequest<UploadView>(projectId, environment, `${files}/uploads`, 'POST',
      { fileName: file.name, length: file.size, storage: drive || null, mimeType: file.type || null, folder: folder || null }, signal)
    try {
      const part = Math.max(uploadPartBytes, session.minimumPartSize)
      while (session.received < file.size) {
        if (signal?.aborted) throw new Error('Canceled')
        const end = Math.min(session.received + part, file.size)
        session = await appRequest<UploadView>(projectId, environment, `${files}/uploads/${session.id}?offset=${session.received}`, 'PUT', file.slice(session.received, end), signal)
        progress?.(session.received)
      }
      return await appRequest<AppStoredFile>(projectId, environment, `${files}/uploads/${session.id}/finish`, 'POST')
    } catch (e) {
      await appRequest<void>(projectId, environment, `${files}/uploads/${session.id}`, 'DELETE').catch(() => undefined)
      throw e
    }
  }
}

/** The records of one model in an environment's app. */
export const appData = {
  query: (projectId: string, environment: EnvironmentSlug, route: string, query: RecordQuery) =>
    appRequest<{ items: AppRecord[]; total: number }>(projectId, environment, `${route}/query`, 'POST', query),
  fetch: (projectId: string, environment: EnvironmentSlug, route: string, id: string) =>
    appRequest<AppRecord>(projectId, environment, `${route}/${id}`),
  fetchMany: (projectId: string, environment: EnvironmentSlug, route: string, ids: string[]) =>
    ids.length ? appRequest<AppRecord[]>(projectId, environment, `${route}?${ids.map(i => `id=${encodeURIComponent(i)}`).join('&')}`) : Promise.resolve([]),
  /** Creates a record; `form` names a form people who only view may submit (AU11), as `page=…&component=…`. */
  insert: (projectId: string, environment: EnvironmentSlug, route: string, record: Record<string, unknown>, form?: string | null) =>
    appRequest<AppRecord>(projectId, environment, route, 'POST', record, undefined, form ? { 'X-Gears-Form': form } : undefined),
  update: (projectId: string, environment: EnvironmentSlug, route: string, id: string, record: Record<string, unknown>) =>
    appRequest<AppRecord>(projectId, environment, `${route}/${id}`, 'PUT', record),
  /** Inserts several records at once. */
  insertMany: (projectId: string, environment: EnvironmentSlug, route: string, records: Record<string, unknown>[]) =>
    appRequest<AppRecord[]>(projectId, environment, route, 'POST', records),
  /** Updates several whole records at once, each by its own id. */
  updateMany: (projectId: string, environment: EnvironmentSlug, route: string, records: Record<string, unknown>[]) =>
    appRequest<AppRecord[]>(projectId, environment, route, 'PUT', records),
  /** Deletes several records by their keys. */
  removeMany: (projectId: string, environment: EnvironmentSlug, route: string, ids: string[]) =>
    appRequest<void>(projectId, environment, `${route}?${ids.map(i => `id=${encodeURIComponent(i)}`).join('&')}`, 'DELETE'),
  remove: (projectId: string, environment: EnvironmentSlug, route: string, id: string) =>
    appRequest<void>(projectId, environment, `${route}/${id}`, 'DELETE'),
  /** The records a has-many relation holds, such as a multi-select's values. */
  related: (projectId: string, environment: EnvironmentSlug, route: string, id: string, relation: string) =>
    appRequest<AppRecord[]>(projectId, environment, `${route}/${id}/${relation}`),
  /** The records a has-many relation holds, for several records at once, by key. */
  relatedOfMany: (projectId: string, environment: EnvironmentSlug, route: string, relation: string, ids: string[]) =>
    ids.length ? appRequest<Record<string, AppRecord[]>>(projectId, environment, `${route}/related/${relation}`, 'POST', ids) : Promise.resolve({}),
  /** Replaces the records a has-many relation holds (a many-to-many's join rows). */
  setRelated: (projectId: string, environment: EnvironmentSlug, route: string, id: string, relation: string, ids: string[]) =>
    appRequest<AppRecord[]>(projectId, environment, `${route}/${id}/${relation}`, 'PUT', ids)
}

/** A builder's load of a data source's file. */
const loadPath = (id: string, kind: EnvironmentSlug, source: string) =>
  `/projects/${id}/environments/${kind}/data-source-loads/${encodeURIComponent(source)}`

/** A query string's data source part, for the query endpoints. */
function onSource(dataSource?: string) {
  return dataSource ? `&dataSource=${encodeURIComponent(dataSource)}` : ''
}

export const api = {
  setupState: () => request<{ complete: boolean; mode: 'Platform' | 'Dev'; recovery: boolean }>('GET', '/setup'),
  startActivation: (body: { setupCode: string; instanceName: string; email: string; name: string; password: string }) =>
    request<Device>('POST', '/setup/activate', body),
  completeActivation: (setupCode: string, deviceCode: string) => request<Poll>('POST', '/setup/activate/complete', { setupCode, deviceCode }),
  offlineSetup: (body: { setupCode: string; license: string; instanceName: string; email: string; name: string; password: string }) =>
    request<User>('POST', '/setup/offline', body),

  /** A user, or with a second factor a challenge for its code. */
  login: (email: string, password: string) => request<User | SecondFactorChallenge>('POST', '/auth/login', { email, password }),
  loginWithCode: (challenge: string, code: string) => request<User>('POST', '/auth/login/second-factor', { challenge, code }),
  secondFactor: () => request<SecondFactorStatus>('GET', '/auth/second-factor'),
  startSecondFactor: () => request<SecondFactorSetup>('POST', '/auth/second-factor/start'),
  confirmSecondFactor: (code: string) => request<{ recoveryCodes: string[] }>('POST', '/auth/second-factor/confirm', { code }),
  renewRecoveryCodes: (code: string) => request<{ recoveryCodes: string[] }>('POST', '/auth/second-factor/recovery-codes', { code }),
  disableSecondFactor: (password: string) => request<SecondFactorStatus>('POST', '/auth/second-factor/disable', { password }),
  recover: (body: { recoveryCode: string; email: string; password: string }) => request<User>('POST', '/setup/recover', body),
  /** Signs out; through an identity provider set to sign out there too, `redirect` is its sign-out page. */
  logout: () => request<{ redirect: string } | undefined>('POST', '/auth/logout'),
  me: () => request<User>('GET', '/auth/me'),
  changePassword: (currentPassword: string | null, newPassword: string) => request<void>('POST', '/auth/password', { currentPassword, newPassword }),
  updateMe: (name: string) => request<User>('PATCH', '/auth/me', { name }),

  users: () => request<User[]>('GET', '/users'),
  directory: () => request<DirectoryUser[]>('GET', '/users/directory'),
  createUser: (body: { email: string; name: string; password: string | null; isAdmin: boolean }) => request<User>('POST', '/users', body),
  updateUser: (id: string, body: { name?: string; isAdmin?: boolean; disabled?: boolean; breakGlass?: boolean }) => request<User>('PATCH', `/users/${id}`, body),
  sessions: () => request<Session[]>('GET', '/auth/sessions'),
  endSession: (id: string) => request<void>('DELETE', `/auth/sessions/${id}`),
  endOtherSessions: () => request<{ ended: number }>('POST', '/auth/sessions/end-others'),
  userSessions: (userId: string) => request<Session[]>('GET', `/users/${userId}/sessions`),
  endUserSessions: (userId: string) => request<{ ended: number }>('DELETE', `/users/${userId}/sessions`),
  signIns: (userId?: string) => request<SignInEvent[]>('GET', `/users/sign-ins${userId ? `?user=${encodeURIComponent(userId)}` : ''}`),

  // Identity providers (Authentication plan, AU3).
  signInChoices: () => request<SignInChoices>('GET', '/auth/providers'),
  /** The address a browser goes to, to sign in through a provider. */
  ssoStartUrl: (slug: string, next?: string) => `/api/auth/sso/${encodeURIComponent(slug)}/start${next ? `?next=${encodeURIComponent(next)}` : ''}`,
  /** The address to go to, to link a provider to your account (good for a few minutes). */
  startLink: (slug: string) => request<{ url: string }>('POST', `/auth/sso/${encodeURIComponent(slug)}/link`),
  signInMethods: () => request<SignInMethods>('GET', '/auth/logins'),
  unlink: (providerId: string) => request<SignInMethods>('DELETE', `/auth/logins/${encodeURIComponent(providerId)}`),
  identityProviders: () => request<IdentityProvider[]>('GET', '/identity-providers'),
  createIdentityProvider: (input: IdentityProviderInput) => request<IdentityProvider>('POST', '/identity-providers', input),
  updateIdentityProvider: (id: string, input: IdentityProviderInput) => request<IdentityProvider>('PUT', `/identity-providers/${id}`, input),
  deleteIdentityProvider: (id: string) => request<void>('DELETE', `/identity-providers/${id}`),
  /** The server's groups, with members and project roles. Admins. */
  serverGroups: () => request<GroupView[]>('GET', '/groups'),
  /** Every server group's id and name: anyone signed in. */
  groupNames: () => request<GroupRef[]>('GET', '/groups/names'),
  /** Makes a server group. Admins. */
  addServerGroup: (name: string, description: string | null) => request<GroupView>('POST', '/groups', { name, description }),
  /** Renames a server group, or changes what it's for. Admins. */
  saveServerGroup: (groupId: string, name: string, description: string | null) => request<GroupView>('PUT', `/groups/${groupId}`, { name, description }),
  /** Deletes a server group, with its roles, maps and provider mappings. Admins. */
  deleteServerGroup: (groupId: string) => request<void>('DELETE', `/groups/${groupId}`),
  /** Puts a user in a server group (by hand, from then on). Admins. */
  addServerGroupMember: (groupId: string, userId: string) => request<GroupView>('PUT', `/groups/${groupId}/members/${userId}`),
  /** Takes a user out of a server group. Admins. */
  removeServerGroupMember: (groupId: string, userId: string) => request<GroupView>('DELETE', `/groups/${groupId}/members/${userId}`),
  /** A new SCIM token for the provider, shown this once; it replaces any it had. Admins. */
  createScimToken: (providerId: string) => request<{ token: string; url: string; provider: IdentityProvider }>('POST', `/identity-providers/${providerId}/scim-token`),
  /** Stops the provider provisioning over SCIM. Admins. */
  removeScimToken: (providerId: string) => request<IdentityProvider>('DELETE', `/identity-providers/${providerId}/scim-token`),
  groupMappings: (providerId: string) => request<GroupMapping[]>('GET', `/identity-providers/${providerId}/mappings`),
  addGroupMapping: (providerId: string, input: GroupMappingInput) => request<GroupMapping[]>('POST', `/identity-providers/${providerId}/mappings`, input),
  deleteGroupMapping: (providerId: string, id: string) => request<GroupMapping[]>('DELETE', `/identity-providers/${providerId}/mappings/${id}`),
  discover: (issuer: string) => request<Discovery>('POST', '/identity-providers/discover', { issuer }),
  /** Reads a SAML provider's metadata, from its address or as pasted. */
  samlMetadata: (source: { url?: string; xml?: string }) => request<SamlMetadata>('POST', '/identity-providers/saml-metadata', source),
  signInSettings: () => request<SignInSettings>('GET', '/sign-in-settings'),
  saveSignInSettings: (settings: { passwordsForBreakGlassOnly?: boolean; ssoTokenDays?: number; requireSecondFactorForBreakGlass?: boolean }) =>
    request<SignInSettings>('PUT', '/sign-in-settings', settings),
  // gears login (AU8): approve the CLI in the browser, or a device code.
  authorizeCli: (body: { redirectUri: string; codeChallenge: string; codeChallengeMethod: string; state: string | null; name: string | null; deny: boolean }) =>
    request<{ redirect: string }>('POST', '/cli/authorize', body),
  cliDevice: (code: string) => request<CliDeviceRequest>('GET', `/cli/device?code=${encodeURIComponent(code)}`),
  decideCliDevice: (userCode: string, deny: boolean) => request<{ name: string; approved: boolean }>('POST', '/cli/device/approve', { userCode, deny }),
  resetPassword: (id: string) => request<{ temporaryPassword: string }>('POST', `/users/${id}/reset-password`),
  resetSecondFactor: (id: string) => request<User>('POST', `/users/${id}/reset-second-factor`),

  tokens: () => request<Token[]>('GET', '/tokens'),
  createToken: (name: string, expiresInDays: number | null) => request<{ token: string; record: Token }>('POST', '/tokens', { name, expiresInDays }),
  revokeToken: (id: string) => request<void>('DELETE', `/tokens/${id}`),

  projects: () => request<Project[]>('GET', '/projects'),
  providers: () => request<ProviderInfo[]>('GET', '/projects/providers'),
  project: (id: string) => request<Project>('GET', `/projects/${id}`),
  createProject: (body: { name: string; description: string | null; provider: Provider; connectionString: string | null }) => request<Project>('POST', '/projects', body),
  /** The whole project's export, to download (Administrators). */
  exportUrl: (id: string) => `/api/projects/${id}/export`,
  /** What chosen items of a project use, all the way down. */
  exportDependencies: (id: string, items: ItemRef[]) => request<ExportDependency[]>('POST', `/projects/${id}/export/dependencies`, { items }),
  /** A piece of a project: the chosen items only. */
  exportPiece: (id: string, items: ItemRef[], name?: string | null) => request<GearsExportDocument>('POST', `/projects/${id}/export/piece`, { items, name: name ?? null }),
  /** What importing an export into a project would do. */
  planImport: (id: string, document: GearsExportDocument) => request<ImportPlan>('POST', `/projects/${id}/import/plan`, { export: document }),
  /** Imports an export into a project, as one commit, by the answer for each clash. */
  importInto: (id: string, document: GearsExportDocument, answers: ImportAnswer[], build = false, confirmed = false) =>
    request<ImportStarted>('POST', `/projects/${id}/import`, { export: document, answers, build, confirmed }),
  /** What making a new project from an export would do, on a provider (Administrators). */
  planNewImport: (document: GearsExportDocument, provider: Provider) => request<ImportPlan>('POST', '/imports/plan', { export: document, provider }),
  /** Whether the signed-in person can use AI now. */
  aiStatus: () => request<AiStatus>('GET', '/ai/status'),
  /**
   * A turn of a chat in a project (Builders): streamed back as it goes, one event a line, each given
   * to `onEvent`. A problem before it starts (no access, AI off) is thrown as other calls' are.
   */
  aiChat: (projectId: string, turn: { place: AiPlace; history: AiChatMessage[]; message: string; context: string | null }, onEvent: (event: AiEvent) => void,
    signal?: AbortSignal) => streamEvents(`/projects/${projectId}/ai/chat`, turn, onEvent, signal),
  /** A turn of planning a new project by chat: the reply, and a `plan` event (its JSON in `text`) when the AI proposes one. */
  aiPlan: (turn: { history: AiChatMessage[]; message: string; provider?: Provider | null }, onEvent: (event: AiEvent) => void, signal?: AbortSignal) =>
    streamEvents('/ai/plan', turn, onEvent, signal),
  /**
   * Makes a project from a plan and builds it with the AI: a `project` event (its id in `text`) first,
   * then the turn's, then a `build` event (the build's id) when it's built as asked.
   */
  aiScaffold: (request: { name: string; description: string | null; provider: Provider; connectionString: string | null; plan: AiPlan; build: boolean },
    onEvent: (event: AiEvent) => void, signal?: AbortSignal) => streamEvents('/ai/scaffold', request, onEvent, signal),
  /** A project's latest staged build (AI-Build-Quality-Plan step 6); null when it has none. */
  aiLatestBuild: async (id: string) => (await request<AiBuildView | undefined>('GET', `/projects/${id}/ai/builds/latest`)) ?? null,
  /** Carries a staged build on: continue, or a step retried, skipped or changed. */
  aiBuildRun: (id: string, build: string, action: { action: 'continue' | 'retry' | 'skip' | 'change'; step?: string; instructions?: string; build?: boolean },
    onEvent: (event: AiEvent) => void, signal?: AbortSignal) => streamEvents(`/projects/${id}/ai/builds/${build}/run`, action, onEvent, signal),
  /** The install's AI provider (Administrators). */
  /** The project's sample data, and when it was last loaded into Development. */
  samples: (id: string) => request<SampleState>('GET', `/projects/${id}/samples`),
  /** Loads the sample data into Development again, in place of the samples loaded before (Builders). */
  loadSamples: (id: string) => request<{ summary: string }>('POST', `/projects/${id}/samples/load`),
  /** The install's AI provider (Administrators). */
  /** The AI's notes about you. */
  aiNotes: () => request<AiNote[]>('GET', '/ai/notes'),
  addAiNote: (text: string) => request<AiNote>('POST', '/ai/notes', { text }),
  updateAiNote: (noteId: string, text: string) => request<AiNote>('PUT', `/ai/notes/${noteId}`, { text }),
  deleteAiNote: (noteId: string) => request<void>('DELETE', `/ai/notes/${noteId}`),
  /** The AI's notes about a project (Builders). */
  projectAiNotes: (id: string) => request<AiNote[]>('GET', `/projects/${id}/ai/notes`),
  // ---- Share links (File-Viewer-Plan) ----
  sharing: (id: string) => request<{ publicLinks: boolean }>('GET', `/projects/${id}/sharing`),
  setSharing: (id: string, publicLinks: boolean) => request<{ publicLinks: boolean }>('PUT', `/projects/${id}/sharing`, { publicLinks }),
  projectShares: (id: string) => request<FileShare[]>('GET', `/projects/${id}/shares`),
  fileShares: (id: string, kind: EnvironmentSlug, file: string) =>
    request<FileShare[]>('GET', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/shares`),
  shareFile: (id: string, kind: EnvironmentSlug, file: string, isPublic: boolean, expiresInDays: number | null) =>
    request<FileShareCreated>('POST', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/shares`, { public: isPublic, expiresInDays }),
  revokeShare: (id: string, share: string) => request<FileShare>('DELETE', `/projects/${id}/shares/${share}`),
  sharedFile: (token: string) => request<SharedFile>('GET', `/shares/${encodeURIComponent(token)}`),
  sharedFileUrl: (token: string, download = false) => `/api/shares/${encodeURIComponent(token)}/content${download ? '?download=true' : ''}`,
  addProjectAiNote: (id: string, text: string) => request<AiNote>('POST', `/projects/${id}/ai/notes`, { text }),
  updateProjectAiNote: (id: string, noteId: string, text: string) => request<AiNote>('PUT', `/projects/${id}/ai/notes/${noteId}`, { text }),
  deleteProjectAiNote: (id: string, noteId: string) => request<void>('DELETE', `/projects/${id}/ai/notes/${noteId}`),
  aiSettings: () => request<AiSettings>('GET', '/ai/settings'),
  /** Keeps the AI provider (Administrators). */
  saveAiSettings: (settings: AiSettingsInput) => request<AiSettings>('PUT', '/ai/settings', settings),
  /** Tests a provider: the form as it is, or the saved settings (Administrators). */
  testAi: (settings: AiSettingsInput | null) => request<AiTestResult>('POST', '/ai/test', { settings }),
  /** This month's AI use (Administrators). */
  aiUsage: () => request<AiUsage>('GET', '/ai/usage'),
  aiTurns: (outcome?: string | null) => request<AiTurnSummary[]>('GET', `/ai/turns${outcome ? `?outcome=${encodeURIComponent(outcome)}` : ''}`),
  aiTurn: (id: string) => request<AiTurnView>('GET', `/ai/turns/${encodeURIComponent(id)}`),
  /** The install's NuGet feeds, in the order they're tried. */
  packageFeeds: () => request<PackageFeed[]>('GET', '/package-feeds'),
  /** Keeps the feeds, in order, in place of those there were (Administrators). */
  savePackageFeeds: (feeds: PackageFeedInput[]) => request<PackageFeed[]>('PUT', '/package-feeds', { feeds }),
  /** The connectors installed for the install, each version with what it provides (Connectors C5). */
  installedConnectors: () => request<InstalledConnectorView[]>('GET', '/installed-connectors'),
  /** Installs a connector package from a feed (Administrators): the newest stable when no version is given. */
  installConnector: (id: string, version: string | null, feed: string | null) =>
    request<InstalledConnectorView>('POST', '/installed-connectors', { id, version, feed }),
  /** Removes an installed version no project uses (Administrators). */
  removeInstalledConnector: (id: string, version: string) =>
    request<void>('DELETE', `/installed-connectors/${encodeURIComponent(id)}/${encodeURIComponent(version)}`),
  /** Adds an installed connector to a project, as one commit (Builders): the newest installed when no version is given. */
  addInstalledConnector: (projectId: string, id: string, version: string | null) =>
    request<{ id: string; version: string; feed: string; commit: string }>('POST', `/projects/${projectId}/installed-connectors`, { id, version }),
  /** Adds a node package from a feed: the newest stable when no version is given, from the first feed that has it when none is named. */
  addNodePackage: (id: string, packageId: string, version: string | null, feed: string | null) =>
    request<NodePackageAdded>('POST', `/projects/${id}/node-packages`, { id: packageId, version, feed }),
  /** Makes a new project from an export (Administrators). */
  importProject: (document: GearsExportDocument, name: string, provider: Provider, connectionString: string | null, build = false) =>
    request<ImportStarted>('POST', '/imports', { export: document, name, provider, connectionString, build }),
  updateProject: (id: string, body: { name?: string; description?: string }) => request<Project>('PATCH', `/projects/${id}`, body),
  deleteProject: (id: string) => request<void>('DELETE', `/projects/${id}`),
  members: (id: string) => request<Member[]>('GET', `/projects/${id}/members`),
  setMember: (id: string, userId: string, role: ProjectRole) => request<Member>('PUT', `/projects/${id}/members/${userId}`, { role }),
  removeMember: (id: string, userId: string) => request<void>('DELETE', `/projects/${id}/members/${userId}`),
  /** The group names an environment knows: its maps, the server's groups, and the names the project uses. */
  groups: (id: string, kind: EnvironmentSlug) => request<EnvironmentGroup[]>('GET', `/projects/${id}/environments/${kind}/groups`),
  /** Says which server groups a name is in an environment (none: nobody). Owners. */
  mapGroup: (id: string, kind: EnvironmentSlug, name: string, groupIds: string[]) =>
    request<EnvironmentGroup>('PUT', `/projects/${id}/environments/${kind}/groups/${encodeURIComponent(name)}`, { groupIds }),
  /** Forgets a name's map: it's the server group of the same name again. Owners. */
  unmapGroup: (id: string, kind: EnvironmentSlug, name: string) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/groups/${encodeURIComponent(name)}`),
  /** The server groups' roles on a project. */
  groupRoles: (id: string) => request<GroupRole[]>('GET', `/projects/${id}/groups`),
  // Apps given to people who aren't on the project (AU11): anyone on it reads them, Owners give them.
  appGrants: (id: string) => request<AppGrant[]>('GET', `/projects/${id}/app-grants`),
  addAppGrant: (id: string, grant: { environment: EnvironmentSlug; userId?: string | null; groupId?: string | null }) =>
    request<AppGrant>('POST', `/projects/${id}/app-grants`, grant),
  removeAppGrant: (id: string, grantId: string) => request<void>('DELETE', `/projects/${id}/app-grants/${grantId}`),
  /** The apps the caller can open (AU11); `studio` when the Studio is theirs too (an admin, or on a project). */
  apps: () => request<{ studio: boolean; apps: AppListItem[] }>('GET', '/apps'),
  /** Gives a server group a role on a project. Owners. */
  setGroupRole: (id: string, groupId: string, role: ProjectRole) => request<GroupRole>('PUT', `/projects/${id}/groups/${groupId}`, { role }),
  /** Takes a server group's role on a project away. Owners. */
  removeGroupRole: (id: string, groupId: string) => request<void>('DELETE', `/projects/${id}/groups/${groupId}`),

  model: (id: string) => request<ProjectModel>('GET', `/projects/${id}/model`),
  previewModel: (id: string, document: ModelDocument) => request<SaveResult>('POST', `/projects/${id}/model/preview`, document),
  /** Saves the model; with `build` false it's written and committed, and built later (Build). */
  saveModel: (id: string, document: ModelDocument, confirmed: boolean, message: string | null, build = true) =>
    request<{ run: BuildRun | null; changes: ModelChange[] }>('PUT', `/projects/${id}/model`, { document, confirmed, message, build }),
  buildPreview: (id: string) => request<BuildPreview>('GET', `/projects/${id}/build`),
  /** Builds Development: the saves not built yet, confirmed when risky (409 confirmation_required otherwise). */
  buildProject: (id: string, confirmed: boolean) =>
    request<{ run: BuildRun; changes: ModelChange[] }>('POST', `/projects/${id}/build`, { confirmed }),
  builds: (id: string) => request<BuildRun[]>('GET', `/projects/${id}/builds`),
  build: (id: string, runId: string) => request<BuildRun>('GET', `/projects/${id}/builds/${runId}`),
  commits: (id: string) => request<Commit[]>('GET', `/projects/${id}/commits`),
  environments: (id: string) => request<EnvironmentInfo[]>('GET', `/projects/${id}/environments`),
  environment: (id: string, kind: EnvironmentSlug) => request<EnvironmentInfo>('GET', `/projects/${id}/environments/${kind}`),
  createEnvironment: (id: string, name: string, description: string | null) =>
    request<EnvironmentInfo>('POST', `/projects/${id}/environments`, { name, description }),
  setConnection: (id: string, kind: EnvironmentSlug, connectionString: string | null) =>
    request<EnvironmentInfo>('PUT', `/projects/${id}/environments/${kind}`, { connectionString }),
  setResultLimit: (id: string, kind: EnvironmentSlug, resultLimit: number) =>
    request<EnvironmentInfo>('PUT', `/projects/${id}/environments/${kind}/result-limit`, { resultLimit }),
  promotion: (id: string, kind: EnvironmentSlug) => request<PromotionPlan>('GET', `/projects/${id}/environments/${kind}/promotion`),
  previewPromotion: (id: string, kind: EnvironmentSlug) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/promotion/preview`),
  promote: (id: string, kind: EnvironmentSlug, commit: string, confirmed: boolean) =>
    request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/promotion`, { commit, confirmed }),
  /** Reads `text` (a CSV file, or its start when `truncated`) as a data source with `csv` would. */
  previewCsv: (id: string, text: string, truncated: boolean, csv: CsvSettings) =>
    request<CsvPreview>('POST', `/projects/${id}/data-sources/preview`, { text, truncated, csv }),
  /** Reads a workbook's sheets as a data source with `xlsx` would. */
  previewXlsx: (id: string, file: File, xlsx: XlsxSettings) =>
    request<XlsxPreview>('POST', `/projects/${id}/data-sources/preview-xlsx?headerRow=${xlsx.headerRow}`, file),
  /**
   * Models made from a file, for the Model Builder's review (nothing is saved): CSV (`separator`
   * worked out unless given; "tab" for a tab) or a workbook's sheets (`headerRow`).
   */
  parseModels: (id: string, format: ImportFormat, body: Blob, options: { fileName?: string; separator?: string; header?: boolean; headerRow?: number } = {}) => {
    const query = new URLSearchParams({ format })
    if (options.fileName) query.set('fileName', options.fileName)
    if (options.separator) query.set('separator', options.separator)
    if (options.header !== undefined) query.set('header', String(options.header))
    if (options.headerRow) query.set('headerRow', String(options.headerRow))
    return request<ModelParseResult>('POST', `/projects/${id}/models/parse?${query}`, body)
  },
  /** An environment's files: the deleted ones (kept until they're purged) with `deleted`. */
  files: (id: string, kind: EnvironmentSlug, deleted = false) =>
    request<StoredFile[]>('GET', `/projects/${id}/environments/${kind}/files${deleted ? '?deleted=true' : ''}`),
  fileTotals: (id: string, kind: EnvironmentSlug) =>
    request<FileStorageTotals>('GET', `/projects/${id}/environments/${kind}/files/totals`),
  /** The file types the caller may give the files they add here, with their fields (classifying at upload). */
  addableFileTypes: (id: string, kind: EnvironmentSlug) => request<AddableFileType[]>('GET', `/projects/${id}/environments/${kind}/files/types`),
  explorerDrives: (id: string, kind: EnvironmentSlug) => request<ExplorerDriveView[]>('GET', `/projects/${id}/environments/${kind}/explorer/drives`),
  explorerList: (id: string, kind: EnvironmentSlug, drive: string, folder: string | null, cursor?: string | null) =>
    request<ExplorerPageView>('GET', `/projects/${id}/environments/${kind}/explorer/list?drive=${encodeURIComponent(drive)}${folder ? `&folder=${encodeURIComponent(folder)}` : ''}${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''}`),
  explorerCreateFolder: (id: string, kind: EnvironmentSlug, drive: string, parent: string | null, name: string) =>
    request<ExplorerEntryView>('POST', `/projects/${id}/environments/${kind}/explorer/folders`, { drive, parent, name }),
  explorerRename: (id: string, kind: EnvironmentSlug, item: string, name: string) =>
    request<ExplorerEntryView>('PUT', `/projects/${id}/environments/${kind}/explorer/items/${encodeURIComponent(item)}/name`, { name }),
  explorerMove: (id: string, kind: EnvironmentSlug, items: string[], folder: string | null) =>
    request<void>('POST', `/projects/${id}/environments/${kind}/explorer/move`, { items, folder }),
  /** Copy to…: a file into a folder of any drive (App files is ""), as a new file with its type, fields and tags (File-Storage-Plan S8 step 4). */
  explorerCopy: (id: string, kind: EnvironmentSlug, item: string, drive: string, folder: string | null, signal?: AbortSignal) =>
    request<ExplorerEntryView>('POST', `/projects/${id}/environments/${kind}/explorer/copy`, { item, drive, folder }, signal),
  /** Move to…: a file into a folder of another drive, keeping its id, links and details. */
  explorerTransfer: (id: string, kind: EnvironmentSlug, item: string, drive: string, folder: string | null, signal?: AbortSignal) =>
    request<ExplorerEntryView>('POST', `/projects/${id}/environments/${kind}/explorer/transfer`, { item, drive, folder }, signal),
  /** Run workflow…: the automations with an Explorer action trigger the caller may run. */
  explorerActions: (id: string, kind: EnvironmentSlug) => request<ExplorerActionView[]>('GET', `/projects/${id}/environments/${kind}/explorer/actions`),
  runExplorerAction: (id: string, kind: EnvironmentSlug, action: { kind: string; name: string; items: string[] }) =>
    request<ExplorerActionResultView>('POST', `/projects/${id}/environments/${kind}/explorer/actions/run`, action),
  explorerDelete: (id: string, kind: EnvironmentSlug, items: string[]) =>
    request<void>('POST', `/projects/${id}/environments/${kind}/explorer/delete`, { items }),
  explorerDetails: (id: string, kind: EnvironmentSlug, item: string) =>
    request<ExplorerDetailsView>('GET', `/projects/${id}/environments/${kind}/explorer/items/${encodeURIComponent(item)}`),
  explorerHistory: (id: string, kind: EnvironmentSlug, item: string) =>
    request<ExplorerEventView[]>('GET', `/projects/${id}/environments/${kind}/explorer/items/${encodeURIComponent(item)}/history`),
  fileTags: (id: string, kind: EnvironmentSlug) =>
    request<string[]>('GET', `/projects/${id}/environments/${kind}/files/tags`),
  /**
   * Uploads a file: to App files, or to a storage. One request for a small file; a large one goes in
   * parts (an upload session), so it isn't held whole and a storage's minimum part size is kept.
   * `progress` hears the bytes sent so far.
   */
  /** `form` names a form people who only view may submit (AU11), as `page=…&component=…`: they upload into its file inputs, up to {@link singleUploadBytes}. */
  uploadFile: async (id: string, kind: EnvironmentSlug, file: File, tags: string[], storage?: string | null, progress?: (sent: number) => void, answer?: FileAnswer | null,
    folder?: string | null, signal?: AbortSignal, form?: string | null) => {
    const files = `/projects/${id}/environments/${kind}/files`
    if (file.size <= singleUploadBytes) {
      const typed = answer ? `&fileType=${encodeURIComponent(answer.type)}&values=${encodeURIComponent(JSON.stringify(answer.values))}` : ''
      const into = folder ? `&folder=${encodeURIComponent(folder)}` : ''
      const stored = await request<StoredFile>('POST', `${files}?fileName=${encodeURIComponent(file.name)}${tags.length ? `&tags=${encodeURIComponent(tags.join(','))}` : ''}${storage ? `&storage=${encodeURIComponent(storage)}` : ''}${typed}${into}${form ? `&${form}` : ''}`, file, signal)
      progress?.(file.size)
      return stored
    }
    let session = await request<UploadView>('POST', `${files}/uploads`, {
      fileName: file.name, length: file.size, storage: storage || null, sha256: null, tags, fileType: answer?.type ?? null, folder: folder || null
    })
    try {
      const part = Math.max(uploadPartBytes, session.minimumPartSize)
      while (session.received < file.size) {
        if (signal?.aborted) throw new Error('Canceled')
        const end = Math.min(session.received + part, file.size)
        session = await request<UploadView>('PUT', `${files}/uploads/${session.id}?offset=${session.received}`, file.slice(session.received, end))
        progress?.(session.received)
      }
      return await request<StoredFile>('POST', `${files}/uploads/${session.id}/finish`, { values: answer?.values ?? null })
    } catch (e) {
      await request<void>('DELETE', `${files}/uploads/${session.id}`).catch(() => undefined)
      throw e
    }
  },
  /** Where a page shows File Storage's newest file by a name (images and PDFs in place). */
  namedFileUrl: (id: string, kind: EnvironmentSlug, name: string) =>
    `/api/projects/${id}/environments/${kind}/files/named/${encodeURIComponent(name)}`,
  /** Files kept with the pages (.gears/assets/pages): images and PDFs a Builder places on them. */
  pageFiles: (id: string) => request<PageFile[]>('GET', `/projects/${id}/page-files`),
  savePageFile: (id: string, file: File, name = file.name) => request<PageFile>('PUT', `/projects/${id}/page-files/${encodeURIComponent(name)}`, file),
  deletePageFile: (id: string, name: string) => request<void>('DELETE', `/projects/${id}/page-files/${encodeURIComponent(name)}`),
  /** Where a page file is read from, as an environment has it. */
  pageFileUrl: (id: string, kind: EnvironmentSlug, name: string) =>
    `/api/projects/${id}/environments/${kind}/page-files/${encodeURIComponent(name)}`,
  /** Where a file's content downloads from (a link, so the browser saves it). */
  fileContentUrl: (id: string, kind: EnvironmentSlug, file: string) =>
    `/api/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/content`,
  /** Deletes a file: hidden, and kept until it's purged. */
  deleteFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<StoredFile>('DELETE', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}`),
  restoreFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<StoredFile>('POST', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/restore`),
  /** Removes a deleted file for good. */
  purgeFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<void>('POST', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/purge`),
  setFileTags: (id: string, kind: EnvironmentSlug, file: string, tags: string[]) =>
    request<StoredFile>('PUT', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/tags`, { tags }),
  /** An environment's vault: the secrets' names, never their values. */
  vault: (id: string, kind: EnvironmentSlug) =>
    request<VaultListing>('GET', `/projects/${id}/environments/${kind}/vault`),
  /** Adds or changes a secret: `value` undefined keeps its value, an empty one clears it. Builders and up. */
  setSecret: (id: string, kind: EnvironmentSlug, name: string, description: string | null, value?: string) =>
    request<VaultSecret>('PUT', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}`, { description, value: value ?? null }),
  /** A secret's value. Builders and up. */
  revealSecret: (id: string, kind: EnvironmentSlug, name: string) =>
    request<{ name: string; value: string | null }>('GET', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/value`),
  deleteSecret: (id: string, kind: EnvironmentSlug, name: string) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}`),
  /** What an environment can use: credential shapes, storage kinds and connectors. */
  connectors: (id: string, kind: EnvironmentSlug) =>
    request<EnvironmentConnectors>('GET', `/projects/${id}/environments/${kind}/connectors`),
  /** A credential's fields, without its secrets. Builders and up. */
  credential: (id: string, kind: EnvironmentSlug, name: string) =>
    request<CredentialView>('GET', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential`),
  /** Saves a credential as its shape says; a secret field left empty keeps its value. Builders and up. */
  saveCredential: (id: string, kind: EnvironmentSlug, name: string, description: string | null, shape: string, fields: Record<string, unknown>) =>
    request<CredentialView>('PUT', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential`, { description, shape, fields }),
  /** Tests a credential against its outside system. Builders and up. */
  testCredential: (id: string, kind: EnvironmentSlug, name: string) =>
    request<CredentialTestResult>('POST', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential/test`),
  /** Starts an OAuth 2 sign-in: the provider's address to open, and where it sends people back. Builders and up. */
  connectCredential: (id: string, kind: EnvironmentSlug, name: string) =>
    request<{ url: string; redirectUri: string }>('POST', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential/connect`),
  /** Forgets an OAuth 2 sign-in's token. Builders and up. */
  disconnectCredential: (id: string, kind: EnvironmentSlug, name: string) =>
    request<CredentialView>('POST', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential/disconnect`),
  /** Refreshes an OAuth 2 sign-in's token now. Builders and up. */
  refreshCredential: (id: string, kind: EnvironmentSlug, name: string) =>
    request<OAuth2Status>('POST', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/credential/refresh`),
  /** A page of a connector's options for a picker (the form's settings so far, what's typed). */
  connectorOptions: (id: string, kind: EnvironmentSlug, source: string, settings: Record<string, unknown>, filter?: string, cursor?: string) =>
    request<OptionsPage>('POST', `/projects/${id}/environments/${kind}/connectors/options/${encodeURIComponent(source)}`, { settings, filter: filter ?? null, cursor: cursor ?? null }),
  /** An environment's storages (`.gears/storage.json` at its commit), with the kinds it knows. */
  /** Gears' templates for a kind, and one built into a definition (unsaved) from its values. */
  automationTemplates: (id: string, kind: 'pipeline' | 'workflow') => request<AutomationTemplateView[]>('GET', `/projects/${id}/automation-templates?kind=${kind}`),
  buildAutomationTemplate: (id: string, template: string, name: string, values: Record<string, string>) =>
    request<{ pipeline: PipelineDefinition; issues: PipelineIssue[] }>('POST', `/projects/${id}/automation-templates/${encodeURIComponent(template)}`, { name, values }),
  storages: (id: string, kind: EnvironmentSlug) =>
    request<StorageList>('GET', `/projects/${id}/environments/${kind}/storages`),
  /** A record's files: by its File properties, and linked without one. */
  recordFiles: (id: string, kind: EnvironmentSlug, model: string, record: string) =>
    request<LinkedFile[]>('GET', `/projects/${id}/environments/${kind}/files/linked?model=${encodeURIComponent(model)}&record=${encodeURIComponent(record)}`),
  /** Links a file to a record, as `property` (none for a plain link). Editors and up. */
  linkFile: (id: string, kind: EnvironmentSlug, fileId: string, model: string, record: string, property: string | null) =>
    request<LinkedFile>('POST', `/projects/${id}/environments/${kind}/files/${fileId}/links`, { model, record, property }),
  /** Takes a file's link to a record off. Editors and up. */
  unlinkFile: (id: string, kind: EnvironmentSlug, fileId: string, model: string, record: string, property: string | null) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/files/${fileId}/links?model=${encodeURIComponent(model)}&record=${encodeURIComponent(record)}${property ? `&property=${encodeURIComponent(property)}` : ''}`),
  /** A file's type and its fields. */
  fileType: (id: string, kind: EnvironmentSlug, fileId: string) =>
    request<FileClassification>('GET', `/projects/${id}/environments/${kind}/files/${fileId}/type`),
  /** Sets a file's type (a file type model, or Unclassified) and fills in its fields. Editors and up. */
  setFileType: (id: string, kind: EnvironmentSlug, fileId: string, type: string | null, values: Record<string, unknown> | null) =>
    request<FileClassification>('PUT', `/projects/${id}/environments/${kind}/files/${fileId}/type`, { type, values }),
  /** Each connected storage's last scan in an environment. */
  storageScans: (id: string, kind: EnvironmentSlug) =>
    request<StorageScanView[]>('GET', `/projects/${id}/environments/${kind}/storages/scans`),
  /** Scan now: starts the storage's Index pipeline in the environment's Worker. Builders and up. */
  scanStorage: (id: string, kind: EnvironmentSlug, name: string) =>
    request<{ pipeline: string; runId: string }>('POST', `/projects/${id}/environments/${kind}/storages/${encodeURIComponent(name)}/scan`),
  /** Adds a storage to Development, with the Index pipeline a connected one gets (hourly when it isn't said). Builders and up. */
  addStorage: (id: string, storage: StorageDefinition, index?: { schedule: IndexSchedule; at?: string | null }) =>
    request<StorageView>('POST', `/projects/${id}/storages${indexQuery(index)}`, storage),
  /** Saves a storage on Development (its name and kind stay), adding the Index pipeline asked for when nothing scans it. Builders and up. */
  saveStorage: (id: string, storage: StorageDefinition, index?: { schedule: IndexSchedule; at?: string | null }) =>
    request<StorageView>('PUT', `/projects/${id}/storages/${encodeURIComponent(storage.name)}${indexQuery(index)}`, storage),
  deleteStorage: (id: string, name: string) =>
    request<void>('DELETE', `/projects/${id}/storages/${encodeURIComponent(name)}`),
  /** Where a storage is in an environment. Builders and up. */
  storageLocation: (id: string, kind: EnvironmentSlug, name: string) =>
    request<StorageLocation>('GET', `/projects/${id}/environments/${kind}/storages/${encodeURIComponent(name)}/location`),
  saveStorageLocation: (id: string, kind: EnvironmentSlug, name: string, settings: Record<string, unknown>) =>
    request<StorageLocation>('PUT', `/projects/${id}/environments/${kind}/storages/${encodeURIComponent(name)}/location`, { settings }),
  /** Opens a storage and lists its top. Builders and up. */
  testStorage: (id: string, kind: EnvironmentSlug, name: string) =>
    request<CredentialTestResult>('POST', `/projects/${id}/environments/${kind}/storages/${encodeURIComponent(name)}/test`),
  /** Makes a managed storage's folder or bucket when it isn't there. Builders and up. */
  createStorage: (id: string, kind: EnvironmentSlug, name: string) =>
    request<{ created: boolean; message: string }>('POST', `/projects/${id}/environments/${kind}/storages/${encodeURIComponent(name)}/create`),
  /** An environment's mail server. */
  mailServer: (id: string, kind: EnvironmentSlug) =>
    request<MailServerInfo>('GET', `/projects/${id}/environments/${kind}/mail`),
  saveMailServer: (id: string, kind: EnvironmentSlug, settings: MailServerSettings) =>
    request<MailServerInfo>('PUT', `/projects/${id}/environments/${kind}/mail`, settings),
  deleteMailServer: (id: string, kind: EnvironmentSlug) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/mail`),
  /** Sends a test email to the signed-in user through the environment's mail server. */
  testMailServer: (id: string, kind: EnvironmentSlug) =>
    request<{ to: string; server: string }>('POST', `/projects/${id}/environments/${kind}/mail/test`),
  componentCatalog: () => request<ComponentCatalog>('GET', '/page-builder/components'),
  /** What tables can be bound to: the data sources and their models, and the shared saved queries. */
  pageDataSchema: (id: string) => request<PageDataSchema>('GET', `/projects/${id}/page-builder/data`),
  /** A page of a table's rows, from an environment's data. */
  // The reader's time zone goes with each read, for a saved query's date placeholders (Page-Records-Plan step 4).
  // Included relations come back as columns of their own (withIncluded).
  pageData: async (id: string, kind: EnvironmentSlug, body: PageDataRequest) =>
    withIncluded(await request<PageDataResult>('POST', `/projects/${id}/environments/${kind}/page-data`, { ...body, timeZone: localZone() })),
  /**
   * Records of a model by key, for record('Model', key) (Related-Records-Plan step 5): of the saved
   * page, module or footer that names the model, or (none of them) on the builder's canvas.
   */
  pageRecords: (id: string, kind: EnvironmentSlug, body: { page?: string | null; module?: string | null; footer?: boolean; model: string; source: string | null; keys: string[] }) =>
    request<{ records: Record<string, Record<string, unknown>> }>('POST', `/projects/${id}/environments/${kind}/page-data/record`, body),
  pageDataChoices: (id: string, kind: EnvironmentSlug, model: string, field: string) =>
    request<PageDataChoices>('POST', `/projects/${id}/environments/${kind}/page-data/choices`, { model, field }),
  pages: (id: string, environment?: EnvironmentSlug) =>
    request<PageSet>('GET', `/projects/${id}/pages${environment ? `?environment=${environment}` : ''}`),
  page: (id: string, name: string) =>
    request<{ commit: string; page: PageDocument }>('GET', `/projects/${id}/pages/${encodeURIComponent(name)}`),
  // A new page without originalName; otherwise that one, renamed when page.name differs.
  savePage: (id: string, page: PageDocument, originalName?: string) =>
    request<PageSet>('PUT', `/projects/${id}/pages/${encodeURIComponent(originalName ?? page.name)}`, { page, originalName: originalName ?? null }),
  deletePage: (id: string, name: string) =>
    request<PageSet>('DELETE', `/projects/${id}/pages/${encodeURIComponent(name)}`),
  footer: (id: string) => request<FooterState>('GET', `/projects/${id}/footer`),
  saveFooter: (id: string, footer: PageDocument) => request<FooterState>('PUT', `/projects/${id}/footer`, { footer }),
  deleteFooter: (id: string) => request<FooterState>('DELETE', `/projects/${id}/footer`),
  modules: (id: string, environment?: EnvironmentSlug) =>
    request<ModuleSet>('GET', `/projects/${id}/modules${environment ? `?environment=${environment}` : ''}`),
  // A new module without originalName; otherwise that one, renamed (with the pages placing it) when module.name differs.
  saveModule: (id: string, module: ModuleDocument, originalName?: string) =>
    request<ModuleSet>('PUT', `/projects/${id}/modules/${encodeURIComponent(originalName ?? module.name)}`, { module, originalName: originalName ?? null }),
  deleteModule: (id: string, name: string) =>
    request<ModuleSet>('DELETE', `/projects/${id}/modules/${encodeURIComponent(name)}`),
  /**
   * Tries a Database Data Source's connection from Gears' server: `connectionString`, or the environment's value of `secret`; or
   * through a connector's database kind (`through`), with its settings (or the environment's, in `secret`). Builders.
   */
  testConnection: (id: string, kind: EnvironmentSlug, provider: DatabaseProvider, connectionString: string | null, secret: string | null = null,
    through: DatabaseVia | null = null) =>
    request<ConnectionTest>('POST', `/projects/${id}/environments/${kind}/data-sources/test-connection`, { provider, connectionString, secret, ...through }),
  /** A saved Database Data Source's connection test, as the environment has it. */
  testDatabase: (id: string, kind: EnvironmentSlug, database: DatabaseConnection) =>
    request<ConnectionTest>('POST', `/projects/${id}/environments/${kind}/data-sources/test-connection`,
      { provider: database.provider, connectionString: null, secret: database.secret, ...via(database) }),
  /** A database's tables and views, read live with the environment's connection (Builders). */
  schemaTables: (id: string, kind: EnvironmentSlug, database: DatabaseConnection) =>
    request<SchemaTable[]>('POST', `/projects/${id}/environments/${kind}/data-sources/schema`,
      { provider: database.provider, connectionString: null, secret: database.secret, ...via(database) }),
  /** Models for a database's tables and views, named apart from `taken`; nothing is saved (Builders). */
  schemaModels: (id: string, kind: EnvironmentSlug, database: DatabaseConnection,
    tables: { schema: string | null; name: string }[], taken: string[], existing: SchemaModel[]) =>
    request<ModelParseResult>('POST', `/projects/${id}/environments/${kind}/data-sources/schema/models`,
      { provider: database.provider, connectionString: null, secret: database.secret, ...via(database), tables, taken, existing }),
  /** Check again: a database's models (the draft's) compared with its live schema; nothing is saved (Builders). */
  schemaCheck: (id: string, kind: EnvironmentSlug, database: DatabaseConnection, models: RecordModel[]) =>
    request<SchemaCheckResult>('POST', `/projects/${id}/environments/${kind}/data-sources/schema/check`,
      { provider: database.provider, connectionString: null, secret: database.secret, ...via(database), models }),
  /** A connector database's settings in an environment's Vault secret (Builders). */
  databaseLocation: (id: string, kind: EnvironmentSlug, secret: string) =>
    request<DatabaseLocation>('GET', `/projects/${id}/environments/${kind}/data-sources/connection/${encodeURIComponent(secret)}`),
  /** Keeps a connector database's settings in an environment's Vault secret (Builders). */
  saveDatabaseLocation: (id: string, kind: EnvironmentSlug, secret: string, connector: string, settings: Record<string, unknown>, description: string | null) =>
    request<DatabaseLocation>('PUT', `/projects/${id}/environments/${kind}/data-sources/connection/${encodeURIComponent(secret)}`,
      { connector, settings, description }),
  dataSourceFiles: (id: string, kind: EnvironmentSlug) =>
    request<DataSourceFile[]>('GET', `/projects/${id}/environments/${kind}/data-source-files`),
  /** Uploads a data source's file straight into an environment's file store; the file it replaces is deleted (kept until it's purged). `run` is always null now. */
  uploadDataSourceFile: (id: string, kind: EnvironmentSlug, source: string, file: File) =>
    request<{ file: DataSourceFile; run: BuildRun | null }>('PUT',
      `/projects/${id}/environments/${kind}/data-source-files/${encodeURIComponent(source)}?fileName=${encodeURIComponent(file.name)}`, file),
  dataSourceLoads: (id: string, kind: EnvironmentSlug) =>
    request<DataSourceLoad[]>('GET', `/projects/${id}/environments/${kind}/data-source-loads`),
  /** Loads the environment's file for `source` into memory, typed by its `models` (the draft's, saved or not); `take` rows (of each sheet), or all. */
  loadDataSource: (id: string, kind: EnvironmentSlug, source: DataSourceModel, models: RecordModel[], take: number | null) =>
    request<DataSourceLoad[]>('POST', `/projects/${id}/environments/${kind}/data-source-loads`, { source, models, take }),
  dataSourceLoadRows: (id: string, kind: EnvironmentSlug, source: string, model: string, skip: number, take: number) =>
    request<DataSourceLoadRows>('GET', `${loadPath(id, kind, source)}/rows?model=${encodeURIComponent(model)}&skip=${skip}&take=${take}`),
  /** A model's load as a query source: the model and its fields. */
  dataSourceSchema: (id: string, kind: EnvironmentSlug, source: string, model: string) =>
    request<QuerySource>('GET', `${loadPath(id, kind, source)}/schema?model=${encodeURIComponent(model)}`),
  /** Runs a builder query on the caller's load of `source`'s model (the query's source), in memory. */
  queryDataSource: (id: string, kind: EnvironmentSlug, source: string, query: QueryModel) =>
    request<QueryResult>('POST', `${loadPath(id, kind, source)}/query?model=${encodeURIComponent(query.source)}`, query),
  unloadDataSource: (id: string, kind: EnvironmentSlug, source: string) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/data-source-loads/${encodeURIComponent(source)}`),
  recreateDatabase: (id: string, kind: EnvironmentSlug) =>
    request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/database/recreate`, { confirmed: true }),
  updateDevelopment: (id: string) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/development/update`),
  app: (id: string, kind: EnvironmentSlug) => request<AppInfo>('GET', `/projects/${id}/environments/${kind}/app`),
  appStub: (id: string) => request<AppStub>('GET', `/projects/${id}/app-stub`),
  /** Sets the app's name in its address (Owners); empty goes back to the default. */
  setAppStub: async (id: string, stub: string) => {
    const saved = await request<AppStub>('PUT', `/projects/${id}/app-stub`, { stub })
    appStubs.set(id, Promise.resolve(saved.stub))
    return saved
  },
  versions: (id: string, kind: EnvironmentSlug) => request<EnvironmentVersions>('GET', `/projects/${id}/environments/${kind}/versions`),
  releases: (id: string, kind: EnvironmentSlug) => request<ReleaseInfo[]>('GET', `/projects/${id}/environments/${kind}/releases`),
  startApp: (id: string, kind: EnvironmentSlug) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/app/start`),
  stopApp: (id: string, kind: EnvironmentSlug) => request<AppInfo>('POST', `/projects/${id}/environments/${kind}/app/stop`),
  appLogs: (id: string, kind: EnvironmentSlug, after: number) =>
    request<{ lines: AppLogLine[] }>('GET', `/projects/${id}/environments/${kind}/app/logs?after=${after}`),

  /** Whether the project can run a Worker (Gears makes it), and whether one is still in its code. */
  projectWorker: (id: string) => request<ProjectWorkerInfo>('GET', `/projects/${id}/worker`),
  /** An environment's Worker: its process, the pipelines at its commit, and its workers' settings there. */
  worker: (id: string, kind: EnvironmentSlug) => request<WorkerInfo>('GET', `/projects/${id}/environments/${kind}/worker`),
  startWorker: (id: string, kind: EnvironmentSlug) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/worker/start`),
  stopWorker: (id: string, kind: EnvironmentSlug) => request<WorkerInfo>('POST', `/projects/${id}/environments/${kind}/worker/stop`),
  workerLogs: (id: string, kind: EnvironmentSlug, after: number) =>
    request<{ lines: AppLogLine[] }>('GET', `/projects/${id}/environments/${kind}/worker/logs?after=${after}`),
  /** Saves workers' settings in an environment; they apply when its Worker next starts. */
  saveWorkerSettings: (id: string, kind: EnvironmentSlug, workers: WorkerChange[]) =>
    request<WorkerInfo>('PUT', `/projects/${id}/environments/${kind}/worker/settings`, { workers }),
  /** Adds or changes one of an environment's Workers. */
  saveWorker: (id: string, kind: EnvironmentSlug, workerId: string, worker: WorkerRequest) =>
    request<WorkerInfo>('PUT', `/projects/${id}/environments/${kind}/workers/${encodeURIComponent(workerId)}`, worker),
  deleteWorker: (id: string, kind: EnvironmentSlug, workerId: string) =>
    request<WorkerInfo>('DELETE', `/projects/${id}/environments/${kind}/workers/${encodeURIComponent(workerId)}`),
  startWorkerInstance: (id: string, kind: EnvironmentSlug, workerId: string) =>
    request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/workers/${encodeURIComponent(workerId)}/start`),
  stopWorkerInstance: (id: string, kind: EnvironmentSlug, workerId: string) =>
    request<WorkerInfo>('POST', `/projects/${id}/environments/${kind}/workers/${encodeURIComponent(workerId)}/stop`),
  workerInstanceLogs: (id: string, kind: EnvironmentSlug, workerId: string, after: number) =>
    request<{ lines: AppLogLine[] }>('GET', `/projects/${id}/environments/${kind}/workers/${encodeURIComponent(workerId)}/logs?after=${after}`),
  /** The node types the Worker was built with: the canvas's palette. */
  nodes: (id: string, kind?: EnvironmentSlug) => request<NodeCatalogInfo>('GET', `/projects/${id}/nodes` + (kind && kind !== 'development' ? `?environment=${encodeURIComponent(kind)}` : '')),
  /** Builds the Worker at the head of Development and reads its node types again (Builders). */
  refreshNodes: (id: string) => request<{ run: BuildRun }>('POST', `/projects/${id}/nodes/refresh`),
  /** The pipelines in .gears/pipelines, at the head of Development or another environment's commit. */
  pipelines: (id: string, kind?: EnvironmentSlug) => request<PipelineSet>('GET', `/projects/${id}/pipelines` + (kind && kind !== 'development' ? `?environment=${encodeURIComponent(kind)}` : '')),
  pipeline: (id: string, name: string, kind?: EnvironmentSlug) =>
    request<PipelineState>('GET', `/projects/${id}/pipelines/${encodeURIComponent(name)}` + (kind && kind !== 'development' ? `?environment=${encodeURIComponent(kind)}` : '')),
  /** The checks of a pipeline being drawn, without saving it. */
  checkPipeline: (id: string, pipeline: PipelineDefinition) => request<PipelineIssue[]>('POST', `/projects/${id}/pipelines/check`, { pipeline }),
  /** Execute step: one standard node over the input states, on the server, as a dry run on Development. */
  executeStep: (id: string, pipeline: PipelineDefinition, node: string, inputs: StepState[]) =>
    request<StepResult>('POST', `/projects/${id}/pipelines/step`, { pipeline, node, inputs }),
  /** Adds a pipeline (Builders): a commit to Development. */
  createPipeline: (id: string, pipeline: PipelineDefinition) => request<PipelineState>('POST', `/projects/${id}/pipelines`, { pipeline }),
  /** Saves a pipeline, renaming it when its name changed (Builders): a commit to Development. */
  savePipeline: (id: string, name: string, pipeline: PipelineDefinition) =>
    request<PipelineState>('PUT', `/projects/${id}/pipelines/${encodeURIComponent(name)}`, { pipeline }),
  deletePipeline: (id: string, name: string) => request<{ commit: string }>('DELETE', `/projects/${id}/pipelines/${encodeURIComponent(name)}`),
  /** Pipelines' or workflows' files: the same calls, in .gears/pipelines or .gears/workflows. */
  automation: (folder: AutomationFolder) => {
    const key = folder === 'pipelines' ? 'pipeline' : 'workflow'
    const env = (kind?: EnvironmentSlug) => kind && kind !== 'development' ? `?environment=${encodeURIComponent(kind)}` : ''
    return {
      list: (id: string, kind?: EnvironmentSlug) => request<PipelineSet>('GET', `/projects/${id}/${folder}${env(kind)}`),
      get: (id: string, name: string, kind?: EnvironmentSlug) => request<PipelineState>('GET', `/projects/${id}/${folder}/${encodeURIComponent(name)}${env(kind)}`),
      check: (id: string, definition: PipelineDefinition) => request<PipelineIssue[]>('POST', `/projects/${id}/${folder}/check`, { [key]: definition }),
      create: (id: string, definition: PipelineDefinition) => request<PipelineState>('POST', `/projects/${id}/${folder}`, { [key]: definition }),
      save: (id: string, name: string, definition: PipelineDefinition) =>
        request<PipelineState>('PUT', `/projects/${id}/${folder}/${encodeURIComponent(name)}`, { [key]: definition }),
      remove: (id: string, name: string) => request<{ commit: string }>('DELETE', `/projects/${id}/${folder}/${encodeURIComponent(name)}`),
      /** Their groups in an environment (System first). */
      groups: (id: string, kind?: EnvironmentSlug) => request<{ groups: AutomationGroup[] }>('GET', `/projects/${id}/automation-groups/${folder}${env(kind)}`),
      /** Saves their groups as arranged, committed to Development at once. */
      saveGroups: (id: string, groups: { name: string; items: string[] }[]) =>
        request<{ groups: AutomationGroup[] }>('PUT', `/projects/${id}/automation-groups/${folder}`, { groups })
    }
  },
  /** Runs a workflow as drawn on Development, by hand (Builders): it writes for real, and returns the run with its trace. */
  /** What a trigger with a model sends, and test data for it, from Development's models; nothing is saved. */
  triggerItems: (id: string, ask: { type: string; settings: Record<string, unknown>; count?: number; seed?: number; kind?: 'pipeline' | 'workflow' }) =>
    request<TriggerItemsResult>('POST', `/projects/${id}/automation/trigger-items`, ask),
  runWorkflow: (id: string, workflow: PipelineDefinition, values?: Record<string, unknown>) =>
    request<WorkflowRunInfo>('POST', `/projects/${id}/workflows/run`, { workflow, values }),
  /** A project's workflow runs, newest first, without their traces. */
  workflowRuns: (id: string, workflow?: string) =>
    request<WorkflowRunInfo[]>('GET', `/projects/${id}/workflows/runs` + (workflow ? `?workflow=${encodeURIComponent(workflow)}` : '')),
  workflowRun: (id: string, runId: string) => request<WorkflowRunInfo>('GET', `/projects/${id}/workflows/runs/${encodeURIComponent(runId)}`),
  /** Starts a pipeline run in the environment's running Worker. */
  startPipelineRun: (id: string, kind: EnvironmentSlug, pipeline: string, values?: Record<string, unknown>) =>
    request<{ runId: string; pipeline: string }>('POST', `/projects/${id}/environments/${kind}/runs`, { pipeline, values }),
  pipelineRuns: (id: string, kind: EnvironmentSlug, pipeline?: string) =>
    request<PipelineRunSummary[]>('GET', `/projects/${id}/environments/${kind}/runs` + (pipeline ? `?pipeline=${encodeURIComponent(pipeline)}` : '')),
  pipelineRun: (id: string, kind: EnvironmentSlug, runId: string) =>
    request<PipelineRunDetail>('GET', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}`),
  pipelineRunItems: (id: string, kind: EnvironmentSlug, runId: string, node: string, status: string | null, skip: number, take: number) =>
    request<{ items: PipelineRunItem[]; total: number }>('GET', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/items?node=${encodeURIComponent(node)}`
      + (status ? `&status=${encodeURIComponent(status)}` : '') + `&skip=${skip}&take=${take}`),
  pipelineItemPath: (id: string, kind: EnvironmentSlug, itemId: string) =>
    request<PipelineItemPath>('GET', `/projects/${id}/environments/${kind}/runs/items/${encodeURIComponent(itemId)}`),
  heldItems: (id: string, kind: EnvironmentSlug, pipeline?: string) =>
    request<HeldCount[]>('GET', `/projects/${id}/environments/${kind}/held` + (pipeline ? `?pipeline=${encodeURIComponent(pipeline)}` : '')),
  decideHeld: (id: string, kind: EnvironmentSlug, runId: string, decision: HeldRequest) =>
    request<{ decided: number; skipped: number }>('POST', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/held`, decision),
  runHistory: (id: string, kind: EnvironmentSlug, runId: string) =>
    request<RunEventInfo[]>('GET', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/history`),
  /** The environment's automations a page can run (with a Page action trigger), and who may. */
  pageActions: (id: string, kind: EnvironmentSlug) =>
    request<PageActionInfo[]>('GET', `/projects/${id}/environments/${kind}/page-actions`),
  /** Runs an automation from a page, on rows, as the signed-in person. */
  runPageAction: (id: string, kind: EnvironmentSlug, action: { kind: string; name: string; rows?: unknown[] | null; values?: Record<string, unknown> | null; model?: string | null }) =>
    request<PageActionResult>('POST', `/projects/${id}/environments/${kind}/page-actions/run`, action),
  /** The environment's schedules, and whether they fire there. */
  schedules: (id: string, kind: EnvironmentSlug) => request<ScheduleSet>('GET', `/projects/${id}/environments/${kind}/schedules`),
  setSchedules: (id: string, kind: EnvironmentSlug, on: boolean) => request<ScheduleSet>('PUT', `/projects/${id}/environments/${kind}/schedules`, { on }),
  runSchedule: (id: string, kind: EnvironmentSlug, automationKind: string, automation: string, node: string) =>
    request<{ result: string }>('POST', `/projects/${id}/environments/${kind}/schedules/run`, { kind: automationKind, automation, node }),
  /** A run's profiles: each Analyze node's, or one node's. */
  runProfile: (id: string, kind: EnvironmentSlug, runId: string, node?: string) =>
    request<RunNodeProfile[]>('GET', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/profile` + (node ? `?node=${encodeURIComponent(node)}` : '')),
  /** Profiles a Project Database model's table, against a target model or shape when one is named. */
  modelProfile: (id: string, kind: EnvironmentSlug, model: string, target?: string | null) =>
    request<ModelProfile>('GET', `/projects/${id}/environments/${kind}/profile?model=${encodeURIComponent(model)}` + (target ? `&target=${encodeURIComponent(target)}` : '')),
  environmentRunHistory: (id: string, kind: EnvironmentSlug) =>
    request<EnvironmentRunEventInfo[]>('GET', `/projects/${id}/environments/${kind}/run-history`),
  /** Runs a node's items again (those chosen, or every finished one), with everything after them. */
  rerunItems: (id: string, kind: EnvironmentSlug, runId: string, node: string, items?: string[]) =>
    request<ReplayResult>('POST', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/rerun`, { node, items }),
  /** Rolls a node's items back to before it, with everything after them and what their imports wrote. */
  rollBackItems: (id: string, kind: EnvironmentSlug, runId: string, node: string, items?: string[]) =>
    request<ReplayResult>('POST', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/rollback`, { node, items }),
  cancelPipelineRun: (id: string, kind: EnvironmentSlug, runId: string) =>
    request<{ cancelled: number }>('POST', `/projects/${id}/environments/${kind}/runs/${encodeURIComponent(runId)}/cancel`),

  // With a Database Data Source's name, these read that database live instead of the Project Database.
  querySchema: (id: string, environment: EnvironmentSlug, dataSource?: string) =>
    request<QuerySchema>('GET', `/projects/${id}/query/schema?environment=${environment}${onSource(dataSource)}`),
  translateQuery: (id: string, environment: EnvironmentSlug, query: QueryModel, dataSource?: string) =>
    request<Translation>('POST', `/projects/${id}/query/translate?environment=${environment}${onSource(dataSource)}&timeZone=${encodeURIComponent(localZone())}`, query),
  runQuery: (id: string, environment: EnvironmentSlug, query: QueryModel, dataSource?: string) =>
    request<{ query: Translation; result: QueryResult }>('POST', `/projects/${id}/query/run?environment=${environment}${onSource(dataSource)}&timeZone=${encodeURIComponent(localZone())}`, query),
  rawQuery: (id: string, environment: EnvironmentSlug, text: string, allowWrites: boolean, dataSource?: string) =>
    request<QueryResult>('POST', `/projects/${id}/query/raw`, { text, allowWrites, environment, dataSource: dataSource ?? null }),

  appBuilder: (id: string) => request<AppBuilderSettings>('GET', `/projects/${id}/app-builder`),
  /** The API Builder: every model, with what service and user keys may do with it. */
  apiBuilder: (id: string) => request<ApiBuilderState>('GET', `/projects/${id}/api-builder`),
  /** Saves these models' API settings; the others keep theirs. */
  saveApiEndpoints: (id: string, endpoints: ApiEndpointSetting[]) => request<ApiBuilderState>('PUT', `/projects/${id}/api-builder/endpoints`, { endpoints }),
  modelAccess: (id: string) => request<ModelAccessState>('GET', `/projects/${id}/model-access`),
  saveModelAccess: (id: string, access: ModelAccessFile) => request<ModelAccessState>('PUT', `/projects/${id}/model-access`, access),
  /** Publishes the API documentation, or stops publishing it (Builders): a commit to `.gears/api.json`. */
  setApiDocumentation: (id: string, enabled: boolean) => request<ApiBuilderState>('PUT', `/projects/${id}/api-builder/documentation`, { enabled }),
  /** An environment's API documentation, published or not (members). */
  apiDocs: (id: string, environment: string) => request<ApiDocs>('GET', `/projects/${id}/environments/${environment}/api-docs`),
  /** The project's Converters, in order. */
  fileCategories: (id: string) => request<FileCategoriesState>('GET', `/projects/${id}/file-categories`),
  fileGrants: (id: string, kind: EnvironmentSlug) => request<FileGrantsState>('GET', `/projects/${id}/environments/${kind}/file-grants`),
  /** Sets a category's grants in the environment (Owners), replacing those it had. */
  saveFileGrants: (id: string, kind: EnvironmentSlug, category: string, grants: FileGrant[]) =>
    request<CategoryGrants>('PUT', `/projects/${id}/environments/${kind}/file-grants/${encodeURIComponent(category)}`, { grants }),
  /** Saves the project's categories (their file types are the Model Builder's); a 400's body has `issues`. */
  saveFileCategories: (id: string, categories: FileCategory[]) => request<FileCategoriesState>('PUT', `/projects/${id}/file-categories`, { categories }),
  converters: (id: string) => request<ConvertersState>('GET', `/projects/${id}/converters`),
  /** Saves the Converters, in order (those left out are removed); 400 `invalid_converters` with `issues` when some have problems. */
  saveConverters: (id: string, converters: ConverterDefinition[]) => request<ConvertersState>('PUT', `/projects/${id}/converters`, { converters }),
  /** What a Converter can be set up with: cultures, number styles and date styles. */
  converterOptions: () => request<ConverterOptions>('GET', '/converters/options'),
  /** Runs a Converter as it's being edited on sample values; nothing is saved. 400 `invalid_converters` when its settings have problems. */
  testConverter: (id: string, converter: ConverterDefinition, values: string[]) =>
    request<ConverterTestResult[]>('POST', `/projects/${id}/converters/test`, { converter, values }),
  /** An environment's Api Keys the caller may see. */
  apiKeys: (id: string, kind: EnvironmentSlug) => request<ApiKey[]>('GET', `/projects/${id}/environments/${kind}/api-keys`),
  /** Makes a key; `key` is shown this once. */
  createApiKey: (id: string, kind: EnvironmentSlug, keyKind: ApiKeyKind, name: string) =>
    request<{ record: ApiKey; key: string }>('POST', `/projects/${id}/environments/${kind}/api-keys`, { kind: keyKind, name }),
  revokeApiKey: (id: string, kind: EnvironmentSlug, keyId: string) => request<void>('DELETE', `/projects/${id}/environments/${kind}/api-keys/${keyId}`),
  setApplication: (id: string, hasApplication: boolean) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/application`, { hasApplication }),
  setScripts: (id: string, on: boolean, seconds: number) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/scripts`, { on, seconds }),
  setMakeForms: (id: string, on: boolean) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/make-forms`, { on }),
  setFrameDomains: (id: string, domains: string[] | null) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/frame-domains`, { domains }),
  saveTheme: (id: string, theme: AppTheme) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/theme`, theme),
  saveNavigation: (id: string, navigation: AppNavigation) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/navigation`, navigation),
  saveLogo: (id: string, image: Blob) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/logo`, image),
  removeLogo: (id: string) => request<AppBuilderSettings>('DELETE', `/projects/${id}/app-builder/logo`),
  /** The logo's address: Development's, or another environment's; `version` (the commit) refreshes it. */
  logoUrl: (id: string, version?: string | null, environment?: EnvironmentSlug) =>
    `/api/projects/${id}/app-builder/logo?${new URLSearchParams({ ...(environment ? { environment } : {}), ...(version ? { v: version } : {}) })}`,
  runtime: (id: string, kind: EnvironmentSlug) => request<Runtime>('GET', `/projects/${id}/environments/${kind}/runtime`),
  code: (id: string) => request<{ path: string; content: string }[]>('GET', `/projects/${id}/code`),
  savedQueries: (id: string) => request<SavedQuery[]>('GET', `/projects/${id}/queries`),
  createQuery: (id: string, query: SavedQueryInput) => request<SavedQuery>('POST', `/projects/${id}/queries`, query),
  updateQuery: (id: string, queryId: string, query: SavedQueryInput) => request<SavedQuery>('PUT', `/projects/${id}/queries/${queryId}`, query),
  deleteQuery: (id: string, queryId: string) => request<void>('DELETE', `/projects/${id}/queries/${queryId}`),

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
  // Dates without a zone (the server's UTC timestamps) are UTC; git's carry an offset such as -05:00.
  return value ? new Date(/(Z|[+-]\d\d:?\d\d)$/i.test(value) ? value : value + 'Z').toLocaleString() : '—'
}

/** The message of a failed call, or `fallback` for anything that isn't an API error. */
export function errorText(error: unknown, fallback: string): string {
  return error instanceof ApiError ? error.message : fallback
}

/** The badge color of a build status. */
export const buildColor = {
  Queued: 'neutral', Running: 'primary', Succeeded: 'success', Warning: 'warning', Failed: 'error'
} as const satisfies Record<BuildStatus, string>
