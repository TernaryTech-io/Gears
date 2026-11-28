// The one file viewer (File-Viewer-Plan step 2), over the Studio and the apps it runs: opening a
// file anywhere shows it here (Gears UI's TFileViewer, in App.vue) instead of downloading it, with
// previous and next across the list it was opened from. Download stays a download.
import { reactive } from 'vue'
import type { ExplorerItem, ExplorerLocation, ExplorerProvider } from '@ternarytech-io/gears-ui'

/**
 * A file as TFileViewer takes it (Gears UI's ViewerFile, which is exported only with all of its
 * plugins, several of which the Studio doesn't install).
 */
export interface ViewerFile { id?: string; name: string; src: string; type?: string | null; size?: number | null; download?: string | false }

export const fileViewer = reactive<{ files: ViewerFile[]; index: number | null }>({ files: [], index: null })

/** Shows `files`, starting at the one at `at`. */
export function viewFiles(files: ViewerFile[], at = 0) {
  fileViewer.files = files
  fileViewer.index = files.length ? Math.min(Math.max(at, 0), files.length - 1) : null
}

/** A file to view, by where its content is. */
export interface FileLink { id: string; name: string; href: string; size?: number | null; type?: string | null }
export const viewerFile = (file: FileLink): ViewerFile => ({ id: file.id, name: file.name, src: file.href, size: file.size, type: file.type })

/** Shows the file `id` of `files` (a field's, a record's, a cell's), with the others beside it. */
export function viewLinks(files: FileLink[], id: string) {
  viewFiles(files.map(viewerFile), files.findIndex(f => f.id === id))
}

/**
 * Shows a file opened in a File Explorer, with the files of its folder beside it (the folder's first
 * page, as its provider lists it); just the file when the folder can't be read.
 */
export async function viewExplorerFile(provider: ExplorerProvider, item: ExplorerItem, at: ExplorerLocation) {
  const file = (i: ExplorerItem): ViewerFile => ({
    id: i.id, name: i.name, src: provider.href?.(at.drive, i) ?? '', size: i.size, type: i.mimeType
  })
  const page = await provider.list(at.drive, at.folder).catch(() => null)
  const files = (page?.items ?? []).filter(i => !i.folder)
  const index = files.findIndex(i => i.id === item.id)
  if (index < 0) viewFiles([file(item)])
  else viewFiles(files.map(file), index)
}
