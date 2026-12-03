// The File Explorer's data provider over the Gears server's explorer routes (File-Storage-Plan S7
// step 5): drives, a folder's contents in pages, new folders, renames, moves within a drive,
// deleting, uploads into a folder (in parts for large files, cancelable), and download addresses.
// Everything goes through the caller's rules on the server; each item says what they may do.
import type { ExplorerDrive, ExplorerItem, ExplorerProvider } from '@ternarytech-io/gears-ui'
import { api, appStorage, type EnvironmentSlug, type ExplorerEntryView } from './api'
import { fileType, fileTypeLabel } from './files'

/** An explorer item from a listed entry: its kind is its file type, else its MIME type as people read it. */
export function explorerItem(entry: ExplorerEntryView): ExplorerItem {
  return {
    id: entry.id, name: entry.name, folder: entry.folder, size: entry.size, modifiedAt: entry.modifiedAt, mimeType: entry.mimeType,
    kind: entry.folder ? null : entry.fileType ? fileTypeLabel(entry.fileType) : fileType(entry.mimeType ?? ''),
    can: entry.can, data: entry
  }
}

/** The provider for a project's environment, in the Studio. */
export function gearsExplorerProvider(projectId: string, environment: () => EnvironmentSlug): ExplorerProvider {
  return {
    drives: async () => (await api.explorerDrives(projectId, environment())).map<ExplorerDrive>(d => ({
      id: d.id, name: d.name, icon: d.id === '' ? 'database' : d.kind === 'S3' ? 'bucket' : 'server-2', readOnly: d.readOnly, unavailable: d.unavailable
    })),
    list: async (drive, folder, cursor) => {
      const page = await api.explorerList(projectId, environment(), drive, folder, cursor)
      return { items: page.items.map(explorerItem), cursor: page.cursor }
    },
    createFolder: async (drive, parent, name) => explorerItem(await api.explorerCreateFolder(projectId, environment(), drive, parent, name)),
    rename: async (_drive, item, name) => explorerItem(await api.explorerRename(projectId, environment(), item.id, name)),
    move: (_drive, items, folder) => api.explorerMove(projectId, environment(), items.map(i => i.id), folder),
    remove: (_drive, items) => api.explorerDelete(projectId, environment(), items.map(i => i.id)),
    copy: async (_drive, item, toDrive, toFolder, signal) => explorerItem(await api.explorerCopy(projectId, environment(), item.id, toDrive, toFolder, signal)),
    transfer: async (_drive, item, toDrive, toFolder, signal) => explorerItem(await api.explorerTransfer(projectId, environment(), item.id, toDrive, toFolder, signal)),
    upload: async (drive, folder, file, progress, signal) => {
      const stored = await api.uploadFile(projectId, environment(), file, [], drive || null, progress, null, folder, signal)
      return { id: stored.id, name: stored.fileName, folder: false, size: stored.size, mimeType: stored.mimeType }
    },
    href: (_drive, item) => api.fileContentUrl(projectId, environment(), item.id)
  }
}

/**
 * The provider for an app's built-in Files page (File-Storage-Plan S7 step 6): the app's own
 * explorer routes (`api`, under the app's `address` through the proxy), with the caller's rules.
 */
export function appExplorerProvider(projectId: string, environment: EnvironmentSlug, api: string, address: string): ExplorerProvider {
  return {
    drives: async () => (await appStorage.drives(projectId, environment, api)).map<ExplorerDrive>(d => ({
      id: d.id, name: d.id === '' ? 'App files' : d.name, icon: d.id === '' ? 'database' : 'server-2', readOnly: d.readOnly, unavailable: d.unavailable
    })),
    list: async (drive, folder, cursor) => {
      const page = await appStorage.list(projectId, environment, api, drive, folder, cursor)
      return { items: page.items.map(explorerItem), cursor: page.cursor }
    },
    createFolder: async (drive, parent, name) => explorerItem(await appStorage.createFolder(projectId, environment, api, drive, parent, name)),
    rename: async (_drive, item, name) => explorerItem(await appStorage.rename(projectId, environment, api, item.id, name)),
    move: (_drive, items, folder) => appStorage.move(projectId, environment, api, items.map(i => i.id), folder),
    remove: (_drive, items) => appStorage.remove(projectId, environment, api, items.map(i => i.id)),
    copy: async (_drive, item, toDrive, toFolder, signal) => explorerItem(await appStorage.copy(projectId, environment, api, item.id, toDrive, toFolder, signal)),
    transfer: async (_drive, item, toDrive, toFolder, signal) => explorerItem(await appStorage.transfer(projectId, environment, api, item.id, toDrive, toFolder, signal)),
    upload: async (drive, folder, file, progress, signal) => {
      const stored = await appStorage.upload(projectId, environment, api, drive, folder, file, progress, signal)
      return { id: stored.id, name: stored.fileName, folder: false, size: stored.size, mimeType: stored.mimeType }
    },
    href: (_drive, item) => `${address}${api}/files/${encodeURIComponent(item.id)}`
  }
}
