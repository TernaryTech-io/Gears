// The one file viewer (File-Viewer-Plan step 2), over the Studio and the apps it runs: opening a
// file anywhere shows it here (Gears UI's TFileViewer, in App.vue) instead of downloading it, with
// previous and next across the list it was opened from. Download stays a download. A file of an
// environment's File Storage can be shared from it (step 6: SharePanel).
import { reactive } from 'vue'
import type { ExplorerItem, ExplorerLocation, ExplorerProvider, ViewerFile } from '@ternarytech-io/gears-ui'

/** Where a file can be shared from: its project, its environment, and its id in that environment's File Storage. */
export interface ShareTarget { projectId: string; environment: string; fileId: string }

/** A file in the viewer, and where it's shared from (none for one that can't be). */
export interface StudioFile extends ViewerFile { share?: ShareTarget }

export const fileViewer = reactive<{ files: StudioFile[]; index: number | null; panel: boolean }>({ files: [], index: null, panel: false })

/** Shows `files`, starting at the one at `at`. */
export function viewFiles(files: StudioFile[], at = 0) {
  fileViewer.files = files
  fileViewer.panel = false
  fileViewer.index = files.length ? Math.min(Math.max(at, 0), files.length - 1) : null
}

/** A file of an environment's File Storage, by its content's address (api.fileContentUrl), to share. */
const studioContent = /^\/api\/projects\/([^/]+)\/environments\/([^/]+)\/files\/([^/]+)\/content$/
export function shareTargetOf(href: string): ShareTarget | undefined {
  const found = studioContent.exec(href)
  return found ? { projectId: decodeURIComponent(found[1]!), environment: decodeURIComponent(found[2]!), fileId: decodeURIComponent(found[3]!) } : undefined
}

/** A file to view, by where its content is. */
export interface FileLink { id: string; name: string; href: string; size?: number | null; type?: string | null }
export const viewerFile = (file: FileLink): StudioFile =>
  ({ id: file.id, name: file.name, src: file.href, size: file.size, type: file.type, share: shareTargetOf(file.href) })

/** Shows the file `id` of `files` (a field's, a record's, a cell's), with the others beside it. */
export function viewLinks(files: FileLink[], id: string) {
  viewFiles(files.map(viewerFile), files.findIndex(f => f.id === id))
}

/**
 * Shows a file opened in a File Explorer, with the files of its folder beside it (the folder's first
 * page, as its provider lists it); just the file when the folder can't be read. `share` says where
 * an item is shared from, when its address doesn't (the app's Files page reads through the app).
 */
export async function viewExplorerFile(provider: ExplorerProvider, item: ExplorerItem, at: ExplorerLocation, share?: (item: ExplorerItem) => ShareTarget) {
  const file = (i: ExplorerItem): StudioFile => {
    const src = provider.href?.(at.drive, i) ?? ''
    return { id: i.id, name: i.name, src, size: i.size, type: i.mimeType, share: share?.(i) ?? shareTargetOf(src) }
  }
  const page = await provider.list(at.drive, at.folder).catch(() => null)
  const files = (page?.items ?? []).filter(i => !i.folder)
  const index = files.findIndex(i => i.id === item.id)
  if (index < 0) viewFiles([file(item)])
  else viewFiles(files.map(file), index)
}
