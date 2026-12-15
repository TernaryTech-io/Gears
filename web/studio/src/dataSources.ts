// External data sources (External Data Sources): files, other databases and APIs a project reads
// as data. The kinds so far: a CSV file, with one model; an XLSX workbook, with a model per sheet;
// and a database, connected live, with a model per table. A data source and its models are part of
// the model document (drafted, then saved and built with it, into `.gears/datasources.json`); each
// environment's file is uploaded to Gears, which writes it into that environment's Project
// Database, and each environment's connection string is in its Vault.
import { toIdentifier, toTitleCase } from './casing'
import type { CsvSettings, DatabaseKind, DatabaseProvider, DataSourceKind, DataSourceLoad, DataSourceModel, DataSourceSheet, ModelDocument, PropertyModel, RecordModel, RelationModel, XlsxSettings } from './api'

export const defaultCsvSettings = (): CsvSettings => ({
  rowsToSkip: 0, separator: '', trimData: false, headerMode: 'HeaderPresent', validateColumnCount: false,
  returnEmptyForMissingColumn: false, aliases: [], allowNewLineInEnclosedFieldValues: false, allowBackSlashToEscapeQuote: false,
  allowSingleQuoteToEncloseFieldValues: false, allowEnclosedFieldValues: true, autoRenameHeaders: true, newLine: ''
})

export const defaultXlsxSettings = (): XlsxSettings => ({ headerRow: 1 })

export const kindLabels: Record<DataSourceKind, string> = { Csv: 'CSV file', Xlsx: 'XLSX workbook', Database: 'Database' }

/** The databases a Database Data Source can connect to, as people know them. */
export const providerLabels: Record<DatabaseProvider, string> = {
  MsSql: 'SQL Server', PgSql: 'PostgreSQL', MySql: 'MySQL', Sqlite: 'SQLite', DuckDb: 'DuckDB', Snowflake: 'Snowflake',
  MongoDb: 'MongoDB', LiteDb: 'LiteDB', Cosmos: 'Azure Cosmos DB'
}

/** Whether a database keeps documents (MongoDB, LiteDB, Azure Cosmos DB): collections (containers), read by sampling, whose documents embed others. */
export function isDocumentProvider(provider: DatabaseProvider | null | undefined) {
  return provider === 'MongoDb' || provider === 'LiteDb' || provider === 'Cosmos'
}

/** A relation's kind in words: "Has one", "Embeds a list of". */
export function relationKindLabel(kind: RelationModel['kind']) {
  return ({ HasOne: 'Has one', HasMany: 'Has many', EmbedsOne: 'Embeds one', EmbedsMany: 'Embeds a list of' } as const)[kind]
}

/** What a data source is, for lists: the file's kind, or the database's provider. */
export function sourceLabel(source: DataSourceModel) {
  return source.kind === 'Database' && source.database ? `${providerLabels[source.database.provider] ?? source.database.provider} database` : kindLabels[source.kind]
}

/** A data source's icon in lists. */
export function sourceIcon(source: DataSourceModel) {
  return source.kind === 'Database' ? 'database-share' : 'file-spreadsheet'
}

/** The Vault secret a new database's connection string goes in: "CRM Database" → CrmDatabase.ConnectionString (as the server's rule). */
export function defaultSecret(name: string) {
  const pascal = toIdentifier(name)
  return pascal ? `${pascal}.ConnectionString` : 'ConnectionString'
}

/** Whether a name can name a Vault secret (the server's rule). */
export function isSecretName(name: string) {
  return /^[A-Za-z][A-Za-z0-9._:-]{0,99}$/.test(name)
}

/** An example connection string for each database, as a placeholder. */
export const connectionExamples: Record<DatabaseProvider, string> = {
  MsSql: 'Server=crm.example.com;Database=Crm;User Id=gears_reader;Password=…;TrustServerCertificate=true',
  PgSql: 'Host=crm.example.com;Port=5432;Database=crm;Username=gears_reader;Password=…',
  MySql: 'Server=crm.example.com;Port=3306;Database=crm;Uid=gears_reader;Pwd=…',
  Sqlite: 'Data Source=C:\\data\\crm.db',
  DuckDb: 'Data Source=C:\\data\\crm.duckdb',
  Snowflake: 'account=myorg-crm;user=GEARS_READER;password=…;db=CRM;schema=PUBLIC;warehouse=REPORTING',
  MongoDb: 'mongodb://gears_reader:…@crm.example.com:27017/crm',
  LiteDb: 'Filename=C:\\data\\crm.db',
  // The account's connection string, with the database added.
  Cosmos: 'AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey=…;Database=crm'
}

/** The Project Database's value in the Data Source selects (a select treats an empty value as no choice). */
export const projectDatabase = '@project'
/** The Model Builder's list of shapes: models that only describe a structure (no table). */
export const shapesList = '@shapes'

/** The record interface a data source's models implement: "Customer List" → ICustomerList. */
export function sourceInterface(name: string) {
  return `I${toIdentifier(name)}`
}

/** How much of a file the wizard sends for its preview: enough for the header and first rows. */
export const previewBytes = 256 * 1024

/** A model's file columns, in order: the CSV file's, or its workbook sheet's. */
export function sourceColumns(source: DataSourceModel | undefined, model: RecordModel | null | undefined): string[] {
  if (source?.kind === 'Xlsx') return source.sheets?.find(s => s.name === model?.sheet)?.columns ?? []
  return source?.columns ?? []
}

/**
 * The model drafted from a data source's columns (a CSV file's, or a workbook `sheet`'s): one text
 * property per column, read by position (the generated `[DbColumn(0)]`), so its label and name can
 * change freely. The label is the header in title case (FIRST_NAME → First Name), and the name
 * follows it (FirstName).
 */
export function draftModel(source: DataSourceModel, name: string, newProperty: (name: string, position: number) => PropertyModel,
  sheet?: DataSourceSheet): RecordModel {
  const taken = new Set<string>()
  const properties = (sheet?.columns ?? source.columns).map((column, i) => {
    const label = toTitleCase(column) || `Column ${i}`
    let property = toIdentifier(label) || `Column${i}`
    if (!/^[\p{L}_]/u.test(property)) property = `Column${property}`
    let unique = property
    for (let n = 2; taken.has(unique) || unique === 'Id'; n++) unique = `${property}${n}`
    taken.add(unique)
    return { ...newProperty(unique, i), label: unique === property ? label : null, column: i }
  })
  return {
    name, originalName: null, description: sheet ? null : source.description, storedName: null, source: source.name,
    ...(sheet ? { sheet: sheet.name } : {}), properties, relations: []
  }
}

// ---- Add to the Project Database: a data source's model copied as a project model ----

/** A data source model's property as its Project Database copy has it: its type and rules, not its column or the source's storage. */
function copiedProperty(p: PropertyModel, position: number): PropertyModel {
  return {
    name: p.name, originalName: null, type: p.type, array: false, textFormat: p.textFormat ?? null, position,
    nullable: p.required ? false : true, required: p.required, maxLength: p.type === 'String' && !p.textFormat ? (p.maxLength ?? 255) : null,
    precision: p.precision ?? null, scale: p.scale ?? null, default: null, label: p.label ?? null, description: p.description ?? null,
    format: p.format ?? null, indexed: false, unique: false, storedName: null
  }
}

/**
 * Adds `model` (a data source's) to the Project Database: a project model with its properties,
 * its own class and table, linked from the data source's model, so pipelines store its records
 * there. Returns the new model's name.
 */
export function addToProjectDatabase(document: ModelDocument, model: RecordModel): string {
  const taken = [...document.models.map(m => m.name), ...document.datasets.map(d => d.name)]
  const name = uniqueName(`${model.name}Record`, taken)
  document.models.push({
    name, originalName: null, storedName: null,
    description: `${model.name}'s records, read from ${model.source}${model.description ? `: ${model.description}` : '.'}`,
    properties: model.properties.map((p, i) => copiedProperty(p, i)), relations: []
  })
  model.projectModel = name
  return name
}

/** The Project Database model a data source's model was added as, if it's still there. */
export function projectCopyOf(document: ModelDocument, model: RecordModel): RecordModel | undefined {
  return model.projectModel ? document.models.find(m => !m.source && !m.shape && (m.originalName ?? m.name) === model.projectModel || (!m.source && !m.shape && m.name === model.projectModel)) : undefined
}

/** Whether the copy's properties differ from its data source model's (names, types, rules): it can be updated. */
export function copyDiffers(model: RecordModel, copy: RecordModel): boolean {
  const shape = (p: PropertyModel) => JSON.stringify([p.name, p.type, p.required, p.precision ?? null, p.scale ?? null])
  return model.properties.some(p => !copy.properties.some(c => shape(c) === shape(p)))
}

/** Brings the copy's properties to its data source model's: changed ones follow, missing ones are added; its own extras stay. */
export function updateCopy(model: RecordModel, copy: RecordModel) {
  model.properties.forEach((p, i) => {
    const at = copy.properties.findIndex(c => c.name === p.name)
    const next = copiedProperty(p, at >= 0 ? (copy.properties[at].position ?? i) : copy.properties.length)
    if (at >= 0) copy.properties[at] = { ...copy.properties[at], ...next, originalName: copy.properties[at].originalName, storedName: copy.properties[at].storedName }
    else copy.properties.push(next)
  })
}

/** A new text property, as Models makes one. */
export function textProperty(name: string, position: number | null = null): PropertyModel {
  return { name, originalName: null, type: 'String', array: false, textFormat: null, position, nullable: true, required: false,
    maxLength: 255, precision: null, scale: null, default: null, label: null, description: null, format: null,
    indexed: false, unique: false, storedName: null }
}

/** `base`, or `base2`, `base3`, … when it's taken. */
export function uniqueName(base: string, taken: string[]) {
  let name = base
  for (let i = 2; taken.includes(name); i++) name = `${base}${i}`
  return name
}

/**
 * Why a model's load is out of date: the environment has had another file uploaded since
 * (`environment` names it), or the data source's options or the model (as the draft has them) changed.
 */
export function staleReasons(load: DataSourceLoad, source: DataSourceModel | undefined, model: RecordModel | null, environment: string) {
  const reasons: string[] = []
  if (load.fileChanged) reasons.push(`${environment} has another file since.`)
  if (source?.kind === 'Xlsx') {
    if ((source.xlsx ?? defaultXlsxSettings()).headerRow !== (load.xlsx?.headerRow ?? 1)) reasons.push('The workbook options changed since.')
    if ((model?.sheet ?? null) !== load.sheet) reasons.push('The model reads another sheet since.')
  } else {
    const now = source?.csv ?? defaultCsvSettings()
    const keys = Object.keys(defaultCsvSettings()) as (keyof CsvSettings)[]
    if (keys.some(k => JSON.stringify(now[k] ?? '') !== JSON.stringify(load.csv?.[k] ?? ''))) reasons.push('The CSV options changed since.')
  }
  const properties = (model?.properties ?? []).map(p => `${p.name}:${p.type}:${p.column}:${!!p.required}`).join('|')
  if (properties !== load.properties.map(p => `${p.name}:${p.type}:${p.column}:${p.required}`).join('|')) reasons.push('The model changed since.')
  return reasons
}

/** What a connector's database still needs before it can connect: its required settings (by label), and its credential. */
export function databaseMissing(kind: DatabaseKind, settings: Record<string, unknown>, credential: string | null | undefined): string[] {
  return [
    ...kind.settings.filter(f => f.required && (settings[f.name] === undefined || settings[f.name] === null || String(settings[f.name]).trim() === ''))
      .map(f => f.label),
    ...(kind.credentials && !credential ? ['a credential'] : [])
  ]
}
