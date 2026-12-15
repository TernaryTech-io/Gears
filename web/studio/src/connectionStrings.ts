// Connection strings as forms: each database's fields (host, port, database, …), the connection
// string they make, and the fields read back from one. SQL Server, PostgreSQL, MySQL, SQLite,
// LiteDB, DuckDB, Snowflake and Azure Cosmos DB take `Key=Value;` pairs (a value with a `;` is
// quoted); MongoDB takes a URI. What a form doesn't know stays in its Other options, so reading a
// string and building it again loses nothing. The project database's are the first six; a Database
// Data Source has them all.
import type { DatabaseProvider, Provider } from './api'

export type ConnectionValues = Record<string, string | boolean>

export interface ConnectionField {
  key: string
  label: string
  kind: 'text' | 'password' | 'port' | 'switch' | 'select'
  required?: boolean
  placeholder?: string
  description?: string
  /** Its value in a new form. */
  initial?: string | boolean
  items?: { label: string; value: string }[]
  /** Its width in the form's 12-column grid. */
  span: 3 | 4 | 6 | 8 | 9 | 12
  /** Whether it's shown, given the other values. */
  shown?: (values: ConnectionValues) => boolean
}

export interface ConnectionForm {
  fields: ConnectionField[]
  build: (values: ConnectionValues) => string
  /** The values in a connection string, or null when it can't be read as this form. */
  parse: (text: string) => ConnectionValues | null
}

/** The databases a project keeps in a file, which Gears can place itself. */
export function isFileProvider(provider: Provider) {
  return provider === 'Sqlite' || provider === 'LiteDb'
}

/** What a masked password reads as in the connection strings Gears sends back. */
export const maskedPassword = '****'

// ---- Key=Value pairs ----

const normalize = (key: string) => key.toLowerCase().replace(/[\s_]/g, '')

/** `Key=Value;` pairs, in order; a value may be quoted ("a;b", with "" for a quote). */
export function parsePairs(text: string): [string, string][] {
  const pairs: [string, string][] = []
  let at = 0
  while (at < text.length) {
    const equals = text.indexOf('=', at)
    if (equals < 0) {
      if (text.slice(at).trim()) pairs.push([text.slice(at).trim(), ''])
      break
    }
    const key = text.slice(at, equals).trim()
    at = equals + 1
    while (text[at] === ' ') at++
    let value = ''
    const quote = text[at]
    if (quote === '"' || quote === '\'') {
      at++
      while (at < text.length) {
        if (text[at] === quote && text[at + 1] === quote) { value += quote; at += 2 } else if (text[at] === quote) { at++; break } else value += text[at++]
      }
      const end = text.indexOf(';', at)
      at = end < 0 ? text.length : end + 1
    } else {
      const end = text.indexOf(';', at)
      value = (end < 0 ? text.slice(at) : text.slice(at, end)).trim()
      at = end < 0 ? text.length : end + 1
    }
    if (key) pairs.push([key, value])
  }
  return pairs
}

function quote(value: string) {
  return /[;"']|^\s|\s$/.test(value) ? `"${value.replace(/"/g, '""')}"` : value
}

function joinPairs(pairs: [string, string | null | undefined][], options: unknown) {
  const parts = pairs.filter(([, v]) => v != null && v !== '').map(([k, v]) => `${k}=${quote(v!)}`)
  const extra = String(options ?? '').trim().replace(/^;+|;+$/g, '')
  return [...parts, ...(extra ? [extra] : [])].join(';')
}

/** Takes the first pair named by any of `names` (case and spaces ignored) out of `pairs`. */
function take(pairs: [string, string][], ...names: string[]) {
  const wanted = names.map(normalize)
  const at = pairs.findIndex(([k]) => wanted.includes(normalize(k)))
  return at < 0 ? undefined : pairs.splice(at, 1)[0][1]
}

const truthy = (value: string | undefined) => value != null && /^(true|yes|1|sspi)$/i.test(value.trim())
const rest = (pairs: [string, string][]) => pairs.map(([k, v]) => `${k}=${quote(v)}`).join(';')
const text = (value: string | boolean | undefined) => typeof value === 'string' ? value.trim() : ''

// ---- The forms ----

const otherOptions = (placeholder: string): ConnectionField => ({
  key: 'options', label: 'Other options', kind: 'text', span: 12, placeholder,
  description: 'Anything else the driver takes, as Key=Value pairs separated by semicolons.'
})

const postgres: ConnectionForm = {
  fields: [
    { key: 'host', label: 'Host', kind: 'text', required: true, initial: 'localhost', placeholder: 'localhost', span: 9 },
    { key: 'port', label: 'Port', kind: 'port', placeholder: '5432', span: 3 },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 12 },
    { key: 'username', label: 'Username', kind: 'text', span: 6 },
    { key: 'password', label: 'Password', kind: 'password', span: 6 },
    { key: 'sslMode', label: 'SSL mode', kind: 'select', span: 6, initial: '', items: [
      { label: 'Driver default', value: '' }, { label: 'Disable', value: 'Disable' }, { label: 'Prefer', value: 'Prefer' },
      { label: 'Require', value: 'Require' }, { label: 'Verify CA', value: 'VerifyCA' }, { label: 'Verify full', value: 'VerifyFull' }] },
    otherOptions('Pooling=true;Timeout=30')
  ],
  build: v => joinPairs([['Host', text(v.host)], ['Port', text(v.port)], ['Database', text(v.database)], ['Username', text(v.username)],
    ['Password', text(v.password)], ['SSL Mode', text(v.sslMode)]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return {
      host: take(p, 'Host', 'Server') ?? '', port: take(p, 'Port') ?? '', database: take(p, 'Database', 'Db') ?? '',
      username: take(p, 'Username', 'User Id', 'User', 'Uid', 'UserName') ?? '', password: take(p, 'Password', 'Pwd') ?? '',
      sslMode: take(p, 'SSL Mode', 'SslMode') ?? '', options: rest(p)
    }
  }
}

const sqlServer: ConnectionForm = {
  fields: [
    { key: 'server', label: 'Server', kind: 'text', required: true, initial: 'localhost', placeholder: 'localhost or localhost\\SQLEXPRESS', span: 9 },
    { key: 'port', label: 'Port', kind: 'port', placeholder: '1433', span: 3 },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 12 },
    { key: 'authentication', label: 'Authentication', kind: 'select', span: 12, initial: 'sql', items: [
      { label: 'SQL Server login', value: 'sql' }, { label: 'Windows (integrated security)', value: 'windows' }] },
    { key: 'userId', label: 'User ID', kind: 'text', span: 6, shown: v => v.authentication !== 'windows' },
    { key: 'password', label: 'Password', kind: 'password', span: 6, shown: v => v.authentication !== 'windows' },
    { key: 'trustServerCertificate', label: 'Trust the server certificate', kind: 'switch', span: 12, initial: true,
      description: 'For a server with a self-signed certificate, as a local one usually is.' },
    otherOptions('Encrypt=True;Connect Timeout=30')
  ],
  build: v => {
    const windows = v.authentication === 'windows'
    return joinPairs([['Server', text(v.server) + (text(v.port) ? `,${text(v.port)}` : '')], ['Database', text(v.database)],
      ['Integrated Security', windows ? 'True' : null], ['User Id', windows ? null : text(v.userId)], ['Password', windows ? null : text(v.password)],
      ['TrustServerCertificate', v.trustServerCertificate ? 'True' : null]], v.options)
  },
  parse: s => {
    const p = parsePairs(s)
    const [server, port] = (take(p, 'Server', 'Data Source', 'Address', 'Addr', 'Network Address') ?? '').split(',')
    const windows = truthy(take(p, 'Integrated Security', 'Trusted_Connection', 'Trusted Connection'))
    return {
      server: server?.trim() ?? '', port: port?.trim() ?? '', database: take(p, 'Database', 'Initial Catalog') ?? '',
      authentication: windows ? 'windows' : 'sql', userId: take(p, 'User Id', 'UserId', 'Uid', 'User', 'Username') ?? '',
      password: take(p, 'Password', 'Pwd') ?? '', trustServerCertificate: truthy(take(p, 'TrustServerCertificate', 'Trust Server Certificate')),
      options: rest(p)
    }
  }
}

const mySql: ConnectionForm = {
  fields: [
    { key: 'server', label: 'Server', kind: 'text', required: true, initial: 'localhost', placeholder: 'localhost', span: 9 },
    { key: 'port', label: 'Port', kind: 'port', placeholder: '3306', span: 3 },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 12 },
    { key: 'user', label: 'User', kind: 'text', span: 6 },
    { key: 'password', label: 'Password', kind: 'password', span: 6 },
    { key: 'sslMode', label: 'SSL mode', kind: 'select', span: 6, initial: '', items: [
      { label: 'Driver default', value: '' }, { label: 'None', value: 'None' }, { label: 'Preferred', value: 'Preferred' },
      { label: 'Required', value: 'Required' }, { label: 'Verify CA', value: 'VerifyCA' }, { label: 'Verify full', value: 'VerifyFull' }] },
    otherOptions('AllowPublicKeyRetrieval=True')
  ],
  build: v => joinPairs([['Server', text(v.server)], ['Port', text(v.port)], ['Database', text(v.database)], ['User', text(v.user)],
    ['Password', text(v.password)], ['SslMode', text(v.sslMode)]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return {
      server: take(p, 'Server', 'Host', 'Data Source', 'Address', 'Addr') ?? '', port: take(p, 'Port') ?? '',
      database: take(p, 'Database', 'Initial Catalog') ?? '', user: take(p, 'User', 'Uid', 'User Id', 'Username') ?? '',
      password: take(p, 'Password', 'Pwd') ?? '', sslMode: take(p, 'SslMode', 'SSL Mode') ?? '', options: rest(p)
    }
  }
}

const fullPath = 'A full path on Gears\' server. The folder must already exist.'

const sqlite: ConnectionForm = {
  fields: [
    { key: 'path', label: 'Database file', kind: 'text', required: true, placeholder: '/srv/gears/online_shop.db', span: 12, description: fullPath },
    { key: 'foreignKeys', label: 'Enforce foreign keys', kind: 'switch', span: 12, initial: true },
    otherOptions('Cache=Shared')
  ],
  build: v => joinPairs([['Data Source', text(v.path)], ['Foreign Keys', v.foreignKeys ? 'True' : null]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return { path: take(p, 'Data Source', 'DataSource', 'Filename') ?? '', foreignKeys: truthy(take(p, 'Foreign Keys', 'ForeignKeys')), options: rest(p) }
  }
}

const liteDb: ConnectionForm = {
  fields: [
    { key: 'path', label: 'Database file', kind: 'text', required: true, placeholder: '/srv/gears/online_shop.litedb', span: 12, description: fullPath },
    { key: 'password', label: 'Password', kind: 'password', span: 6, description: 'Encrypts the file. Optional.' },
    { key: 'connection', label: 'Connection', kind: 'select', span: 6, initial: '', items: [
      { label: 'Driver default', value: '' }, { label: 'Direct', value: 'Direct' }, { label: 'Shared', value: 'Shared' }] },
    otherOptions('ReadOnly=false')
  ],
  build: v => joinPairs([['Filename', text(v.path)], ['Password', text(v.password)], ['Connection', text(v.connection)]], v.options),
  parse: s => {
    // LiteDB also takes a bare path.
    if (!s.includes('=')) return { path: s.trim(), password: '', connection: '', options: '' }
    const p = parsePairs(s)
    return { path: take(p, 'Filename') ?? '', password: take(p, 'Password') ?? '', connection: take(p, 'Connection') ?? '', options: rest(p) }
  }
}

const mongo: ConnectionForm = {
  fields: [
    { key: 'srv', label: 'DNS seed list (mongodb+srv)', kind: 'switch', span: 12, initial: false,
      description: 'For a cluster found by its DNS name, as MongoDB Atlas gives.' },
    { key: 'host', label: 'Host', kind: 'text', required: true, initial: 'localhost', placeholder: 'localhost', span: 9 },
    { key: 'port', label: 'Port', kind: 'port', placeholder: '27017', span: 3, shown: v => !v.srv },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 12 },
    { key: 'username', label: 'Username', kind: 'text', span: 6 },
    { key: 'password', label: 'Password', kind: 'password', span: 6 },
    { key: 'options', label: 'Other options', kind: 'text', span: 12, placeholder: 'authSource=admin&retryWrites=true',
      description: 'The URI\'s query options, separated by &.' }
  ],
  build: v => {
    const user = text(v.username)
    const auth = user ? `${encodeURIComponent(user)}${text(v.password) ? `:${encodeURIComponent(text(v.password))}` : ''}@` : ''
    const port = !v.srv && text(v.port) ? `:${text(v.port)}` : ''
    const options = text(v.options).replace(/^\?/, '')
    return `mongodb${v.srv ? '+srv' : ''}://${auth}${text(v.host)}${port}/${encodeURIComponent(text(v.database))}${options ? `?${options}` : ''}`
  },
  parse: s => {
    const match = /^mongodb(\+srv)?:\/\/(?:([^:@/]*)(?::([^@/]*))?@)?([^/?:,]+)(?::(\d+))?(?:\/([^?]*))?(?:\?(.*))?$/.exec(s.trim())
    // Several hosts (a replica set) don't fit the form: they stay a connection string.
    if (!match) return null
    const decode = (v: string | undefined) => { try { return decodeURIComponent(v ?? '') } catch { return v ?? '' } }
    return {
      srv: !!match[1], username: decode(match[2]), password: decode(match[3]), host: match[4], port: match[5] ?? '',
      database: decode(match[6]), options: match[7] ?? ''
    }
  }
}

// A Database Data Source's only.

const duckDb: ConnectionForm = {
  fields: [
    { key: 'path', label: 'Database file', kind: 'text', required: true, placeholder: '/srv/data/crm.duckdb', span: 12,
      description: 'A full path on Gears\' server. Gears opens it read-only, so it can\'t be read while another application writes it.' },
    otherOptions('threads=4')
  ],
  build: v => joinPairs([['Data Source', text(v.path)]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return { path: take(p, 'Data Source', 'DataSource') ?? '', options: rest(p) }
  }
}

const snowflake: ConnectionForm = {
  fields: [
    { key: 'account', label: 'Account', kind: 'text', required: true, placeholder: 'myorg-myaccount', span: 12,
      description: 'The account identifier: the part of its address before .snowflakecomputing.com.' },
    { key: 'user', label: 'User', kind: 'text', required: true, span: 6 },
    { key: 'password', label: 'Password', kind: 'password', span: 6 },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 6 },
    { key: 'schema', label: 'Schema', kind: 'text', placeholder: 'PUBLIC', span: 6 },
    { key: 'warehouse', label: 'Warehouse', kind: 'text', span: 6, description: 'The one that runs the queries. Empty for the user\'s default.' },
    { key: 'role', label: 'Role', kind: 'text', span: 6, description: 'Empty for the user\'s default.' },
    otherOptions('authenticator=snowflake_jwt;private_key_file=/srv/keys/gears.p8')
  ],
  build: v => joinPairs([['account', text(v.account)], ['user', text(v.user)], ['password', text(v.password)], ['db', text(v.database)],
    ['schema', text(v.schema)], ['warehouse', text(v.warehouse)], ['role', text(v.role)]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return {
      account: take(p, 'account') ?? '', user: take(p, 'user', 'username') ?? '', password: take(p, 'password') ?? '',
      database: take(p, 'db', 'database') ?? '', schema: take(p, 'schema') ?? '', warehouse: take(p, 'warehouse') ?? '',
      role: take(p, 'role') ?? '', options: rest(p)
    }
  }
}

const cosmos: ConnectionForm = {
  fields: [
    { key: 'endpoint', label: 'Account endpoint', kind: 'text', required: true, placeholder: 'https://crm.documents.azure.com:443/', span: 12,
      description: 'The account\'s URI, in the Azure portal under Keys.' },
    { key: 'key', label: 'Account key', kind: 'password', required: true, span: 12, description: 'Its primary or secondary key, or a read-only one.' },
    { key: 'database', label: 'Database', kind: 'text', required: true, span: 12 },
    otherOptions('')
  ],
  build: v => joinPairs([['AccountEndpoint', text(v.endpoint)], ['AccountKey', text(v.key)], ['Database', text(v.database)]], v.options),
  parse: s => {
    const p = parsePairs(s)
    return { endpoint: take(p, 'AccountEndpoint') ?? '', key: take(p, 'AccountKey') ?? '', database: take(p, 'Database') ?? '', options: rest(p) }
  }
}

export const connectionForms: Record<DatabaseProvider, ConnectionForm> = {
  PgSql: postgres, MsSql: sqlServer, MySql: mySql, Sqlite: sqlite, LiteDb: liteDb, MongoDb: mongo,
  DuckDb: duckDb, Snowflake: snowflake, Cosmos: cosmos
}

/** A database name in the provider's usual casing: "Online Shop" → online_shop, or OnlineShop for SQL Server. */
export function databaseName(provider: DatabaseProvider, name: string) {
  const words = name.trim().split(/[^A-Za-z0-9]+/).filter(Boolean)
  if (!words.length) return ''
  return provider === 'MsSql'
    ? words.map(w => w[0].toUpperCase() + w.slice(1)).join('')
    : words.map(w => w.toLowerCase()).join('_')
}

/** A new form's values: each field's initial value, and the suggested database. */
export function initialValues(provider: DatabaseProvider, database = ''): ConnectionValues {
  const values: ConnectionValues = {}
  for (const field of connectionForms[provider].fields)
    values[field.key] = field.initial ?? (field.kind === 'switch' ? false : '')
  if ('database' in values) values.database = database
  return values
}

/** Whether every field the form needs is filled. */
export function valuesComplete(provider: DatabaseProvider, values: ConnectionValues) {
  return connectionForms[provider].fields.every(f => !f.required || (f.shown?.(values) ?? true) === false || !!text(values[f.key]))
}

/** A connection string with its passwords hidden, for showing it. */
export function maskConnection(connection: string) {
  // A value may be quoted, with a ; in it.
  return connection.replace(/((?:password|pwd|accountkey)\s*=\s*)("(?:[^"]|"")*"|'(?:[^']|'')*'|[^;]*)/gi, `$1${maskedPassword}`).replace(/:\/\/([^:/@]+):[^@]*@/, `://$1:${maskedPassword}@`)
}
