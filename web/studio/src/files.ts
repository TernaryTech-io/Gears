// Helpers for File Storage: sizes and MIME types as people read them.
import type { AddableFileType, FileAnswer, FileValue, PropertyModel, RuntimeModel } from './api'

/** A size in bytes, as B, KB, MB or GB. */
export function fileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / 1024 / 1024).toFixed(1)} MB`
  return `${(bytes / 1024 / 1024 / 1024).toFixed(2)} GB`
}

const typeNames: Record<string, string> = {
  'application/pdf': 'PDF',
  'text/csv': 'CSV',
  'text/plain': 'Text',
  'application/json': 'JSON',
  'application/zip': 'ZIP',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': 'Excel workbook',
  'application/vnd.ms-excel': 'Excel workbook',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document': 'Word document',
  'application/msword': 'Word document',
  'application/vnd.openxmlformats-officedocument.presentationml.presentation': 'PowerPoint',
  'application/octet-stream': 'Binary',
  unknown: 'Unknown'
}

/** A MIME type as a short name: "PDF", "PNG image", or the type itself. */
export function fileType(mime: string): string {
  if (typeNames[mime]) return typeNames[mime]
  const [kind, sub] = mime.split('/')
  if (kind === 'image' && sub) return `${sub.toUpperCase().replace('SVG+XML', 'SVG')} image`
  return mime || 'Unknown'
}

/** A month as the server sends it (`2026-11`), as "Nov 2026". */
export function monthLabel(month: string): string {
  const [year, number] = month.split('-').map(Number)
  return new Date(year, number - 1, 1).toLocaleDateString(undefined, { month: 'short', year: 'numeric' })
}

// ---- A File property's value, and what a File input accepts ----

/** The extensions "documents" accepts. */
const documentExtensions = ['.pdf', '.doc', '.docx', '.xls', '.xlsx', '.ppt', '.pptx', '.odt', '.ods', '.odp', '.rtf', '.txt', '.csv', '.md']

/** A File input's Accepted files as a file picker's `accept`: images, documents, or the extensions typed. */
export function acceptAttribute(accept: string | null | undefined): string | undefined {
  const text = (accept ?? '').trim()
  if (!text) return undefined
  if (text === 'images') return 'image/*'
  if (text === 'documents') return documentExtensions.join(',')
  return extensionsOf(text).join(',')
}

/** The extensions typed (`pdf, .DOCX` → .pdf, .docx). */
function extensionsOf(text: string) {
  return text.split(/[,\s;]+/).map(e => e.trim().toLowerCase()).filter(Boolean).map(e => (e.startsWith('.') || e.includes('/') ? e : `.${e}`))
}

/**
 * Why a file can't be taken (its type or size), or null when it can. App files take 100 MB a file; a
 * storage takes what its own limit allows (the server checks that), so only `maxSizeMb` limits it here.
 */
export function fileProblem(file: File, accept: string | null | undefined, maxSizeMb: number | null | undefined, storage?: string | null): string | null {
  const text = (accept ?? '').trim()
  const name = file.name.toLowerCase()
  if (text === 'images' && !file.type.startsWith('image/')) return `${file.name} isn't an image.`
  if (text === 'documents' && !documentExtensions.some(e => name.endsWith(e))) return `${file.name} isn't a document (PDF, Office, text).`
  if (text && text !== 'images' && text !== 'documents') {
    const allowed = extensionsOf(text)
    const fits = allowed.some(e => (e.endsWith('/*') ? file.type.startsWith(e.slice(0, -1)) : e.includes('/') ? file.type === e : name.endsWith(e)))
    if (!fits) return `${file.name} isn't one of ${allowed.join(', ')}.`
  }
  const limit = storage ? (maxSizeMb && maxSizeMb > 0 ? maxSizeMb : null) : Math.min(maxSizeMb && maxSizeMb > 0 ? maxSizeMb : 100, 100)
  if (limit !== null && file.size > limit * 1024 * 1024) return `${file.name} is larger than ${limit.toLocaleString()} MB.`
  return null
}

/** A File property's value (JSON text) as the file it names; null when it's empty or not one. */
export function fileValueOf(value: unknown): FileValue | null {
  if (value && typeof value === 'object' && !Array.isArray(value)) return asFileValue(value as Record<string, unknown>)
  if (typeof value !== 'string' || !value.trim().startsWith('{')) return null
  try {
    return asFileValue(JSON.parse(value) as Record<string, unknown>)
  } catch {
    return null
  }
}

function asFileValue(o: Record<string, unknown>): FileValue | null {
  return typeof o.id === 'string' && o.id ? { id: o.id, name: String(o.name ?? o.id), size: Number(o.size) || 0, type: String(o.type ?? '') } : null
}

/**
 * A Files property's value as the files it names, however it comes: the app's list of File values
 * (each JSON text), a query's JSON text of that list, a File input's JSON list of files, or a single
 * File value. Anything that isn't a file is left out.
 */
export function fileValuesOf(value: unknown): FileValue[] {
  let list: unknown = value
  if (typeof value === 'string') {
    const text = value.trim()
    if (text.startsWith('{')) return fileValueOf(text) ? [fileValueOf(text)!] : []
    if (!text.startsWith('[')) return []
    try {
      list = JSON.parse(text)
    } catch {
      return []
    }
  }
  if (!Array.isArray(list)) return fileValueOf(list) ? [fileValueOf(list)!] : []
  return list.map(item => fileValueOf(item)).filter((f): f is FileValue => f !== null)
}

/** A Files property's value as the app keeps it: a list of File values, each JSON text. */
export const filesToApp = (value: unknown) => fileValuesOf(value).map(f => JSON.stringify(f))

/** The ids of the stored files a record's File and Files fields hold (its fields matched by name, in any case). */
export function filesIn(record: Record<string, unknown> | null | undefined, model: RuntimeModel | null | undefined): Set<string> {
  const found = new Set<string>()
  if (!record || !model) return found
  const keys = Object.keys(record)
  for (const p of model.properties) {
    if (!p.file) continue
    const key = keys.find(k => k.toLowerCase() === p.name.toLowerCase())
    if (key === undefined) continue
    for (const file of p.array ? fileValuesOf(record[key]) : [fileValueOf(record[key])])
      if (file) found.add(file.id)
  }
  return found
}

/** What's in `before` and not in `after`: the files a save let go of. */
export function letGo(before: Set<string>, after: Set<string>): string[] {
  return [...before].filter(id => !after.has(id))
}

/** The system file type of an external data source's file (File-Storage-Plan S6b): Gears gives it, and it can't be changed. */
export const DATA_SOURCE_FILE = 'DataSourceFile'

/** How a file's type is shown: the system's own by their labels. */
export function fileTypeLabel(type: string | null | undefined): string {
  return !type ? 'Unclassified' : type === DATA_SOURCE_FILE ? 'Data source file' : type
}

/** A file type's fields with their defaults (the model's, written as text), as an upload's values. */
export function fieldDefaults(properties: PropertyModel[]): Record<string, unknown> {
  const values: Record<string, unknown> = {}
  for (const p of properties) {
    if (p.default == null || p.default === '') continue
    values[p.name] = p.type === 'Bool' ? p.default.toLowerCase() === 'true'
      : ['Int', 'Long', 'Decimal', 'Double'].includes(p.type) && !Number.isNaN(Number(p.default)) ? Number(p.default)
        : p.default
  }
  return values
}

/** How a file component classifies its uploads (File-Storage-Plan S6b step 5): its Classify setting. */
export interface ClassifySetting { mode: 'none' | 'fixed' | 'ask'; fileType: string; fileTypes: string[] }

/** A component's Classify setting, from its props. */
export function classifyOf(prop: (key: string) => unknown): ClassifySetting {
  const mode = prop('classify') === 'fixed' || prop('classify') === 'ask' ? prop('classify') as 'fixed' | 'ask' : 'none'
  return {
    mode,
    fileType: String(prop('fileType') ?? '').trim(),
    fileTypes: String(prop('fileTypes') ?? '').split(',').map(t => t.trim()).filter(Boolean)
  }
}

/**
 * What a component's uploads are given: null for Unclassified, the answer for Fixed (its type,
 * its fields' defaults), or, for Ask, what `ask` gets from the person (undefined when they cancel).
 * `addable` is what the person may add here.
 */
export async function answerFor(setting: ClassifySetting, addable: () => Promise<AddableFileType[]>,
  ask: (types: AddableFileType[]) => Promise<FileAnswer | null>): Promise<FileAnswer | null | undefined> {
  if (setting.mode === 'none') return null
  const types = await addable()
  if (setting.mode === 'fixed') {
    const type = types.find(t => t.name.toLowerCase() === setting.fileType.toLowerCase())
    if (!type) throw new Error(setting.fileType ? `You can't add ${setting.fileType} files here.` : 'This component has no file type set.')
    return { type: type.name, values: fieldDefaults(type.properties) }
  }
  const offered = setting.fileTypes.length ? types.filter(t => setting.fileTypes.some(n => n.toLowerCase() === t.name.toLowerCase())) : types
  return (await ask(offered)) ?? undefined
}
