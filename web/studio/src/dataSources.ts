// External data sources (External Data Sources): files, other databases and APIs a project reads
// as data. The kinds so far are files: a CSV file, with one model, and an XLSX workbook, with a
// model per sheet. A data source and its models are part of the model document (drafted, then
// saved and built with it, into `.gears/datasources.json`); each environment's file is uploaded to
// Gears, which writes it into that environment's Project Database.
import { toIdentifier, toTitleCase } from './casing'
import type { CsvSettings, DataSourceKind, DataSourceLoad, DataSourceModel, DataSourceSheet, PropertyModel, RecordModel, XlsxSettings } from './api'

export const defaultCsvSettings = (): CsvSettings => ({
  rowsToSkip: 0, separator: '', trimData: false, headerMode: 'HeaderPresent', validateColumnCount: false,
  returnEmptyForMissingColumn: false, aliases: [], allowNewLineInEnclosedFieldValues: false, allowBackSlashToEscapeQuote: false,
  allowSingleQuoteToEncloseFieldValues: false, allowEnclosedFieldValues: true, autoRenameHeaders: true, newLine: ''
})

export const defaultXlsxSettings = (): XlsxSettings => ({ headerRow: 1 })

export const kindLabels: Record<DataSourceKind, string> = { Csv: 'CSV file', Xlsx: 'XLSX workbook' }

/** The Project Database's value in the Data Source selects (a select treats an empty value as no choice). */
export const projectDatabase = '@project'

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

/** A new text property, as the Model Builder makes one. */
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
