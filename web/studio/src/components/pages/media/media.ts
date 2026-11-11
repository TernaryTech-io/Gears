// Where a page's images and PDFs come from (the Image and Pdf property kinds): a file kept with
// the pages (read as the environment has it, at its commit), the environment's File Storage (its
// newest file by that name), or a URL.
import { api, type EnvironmentSlug, type JsonValue, type MediaSource } from '../../../api'

/** A source property's value; a file kept with the pages, none chosen, by default. */
export function sourceOf(value: JsonValue | undefined): MediaSource {
  const v = value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, JsonValue> : {}
  const from = v.from === 'storage' || v.from === 'url' ? v.from : 'page'
  return { from, name: typeof v.name === 'string' && v.name ? v.name : null, url: typeof v.url === 'string' && v.url ? v.url : null }
}

/** Where the browser reads a source from, in `environment`; null when none is chosen. */
export function urlOf(source: MediaSource, projectId: string, environment: EnvironmentSlug): string | null {
  if (source.from === 'url') return source.url || null
  if (!source.name) return null
  return source.from === 'storage' ? api.namedFileUrl(projectId, environment, source.name) : api.pageFileUrl(projectId, environment, source.name)
}

/** What a source names, for messages: its file name or URL. */
export const describe = (source: MediaSource) => (source.from === 'url' ? source.url ?? '' : source.name ?? '')

/** Which files a source takes: images, or PDFs. */
export const accepts = (kind: 'Image' | 'Pdf' | 'File') => (kind === 'Pdf'
  ? { types: (t: string) => t === 'application/pdf', input: 'application/pdf,.pdf', noun: 'PDF' }
  : kind === 'File'
    ? { types: () => true, input: 'application/pdf,.pdf,image/png,image/jpeg,image/webp,image/gif,image/svg+xml', noun: 'file' }
    : { types: (t: string) => t.startsWith('image/'), input: 'image/png,image/jpeg,image/webp,image/gif,image/svg+xml', noun: 'image' })
