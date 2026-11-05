// Helpers for File Storage: sizes and MIME types as people read them.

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
