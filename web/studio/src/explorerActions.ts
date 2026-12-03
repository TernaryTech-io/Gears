// Run workflow… in the File Explorer (File-Storage-Plan S8 step 5): the automations with an
// Explorer action trigger the user may run, offered for the items they fit (files, folders, file
// types), and run on them through the Gears server (the Studio's explorer and the app's alike).
import type { ContextMenuItem, ExplorerItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentSlug, type ExplorerActionView, type ExplorerEntryView } from './api'

/** Whether an action takes these items: what they are, and (for files) their file types. */
export function fits(action: ExplorerActionView, items: ExplorerItem[]): boolean {
  return items.length > 0 && items.every(item => {
    if (item.folder) return action.takes !== 'Files'
    if (action.takes === 'Folders') return false
    if (!action.fileTypes.length) return true
    const type = (item.data as ExplorerEntryView | undefined)?.fileType ?? 'Unclassified'
    return action.fileTypes.some(t => t.toLowerCase() === type.toLowerCase())
  })
}

/** The menu's Run workflow… group: a submenu of the actions that fit; none when none do. */
export function actionMenu(actions: ExplorerActionView[], items: ExplorerItem[], run: (action: ExplorerActionView, items: ExplorerItem[]) => void): ContextMenuItem[][] {
  const fitting = actions.filter(a => fits(a, items))
  if (!fitting.length) return []
  return [[{
    label: 'Run workflow…', icon: 'player-play',
    children: fitting.map(a => ({ label: a.label, icon: a.kind === 'workflow' ? 'route' : 'git-merge', description: a.automation !== a.label ? a.automation : undefined,
      onSelect: () => run(a, items) }))
  }]]
}

/** Runs an action on the items, and says how it went: a toast's title, its color, and more. */
export async function runAction(projectId: string, environment: EnvironmentSlug, action: ExplorerActionView, items: ExplorerItem[])
  : Promise<{ title: string; description?: string; color: 'success' | 'warning' | 'error' }> {
  try {
    const result = await api.runExplorerAction(projectId, environment, { kind: action.kind, name: action.automation, items: items.map(i => i.id) })
    if (result.kind === 'pipeline')
      return { title: `${action.label} started`, description: `On ${items.length} ${items.length === 1 ? 'item' : 'items'}: its run is on the Runs page.`, color: 'success' }
    const failed = result.runs.filter(r => r.status === 'Failed')
    if (!failed.length)
      return { title: `${action.label} ran`, description: `On ${result.runs.length} ${result.runs.length === 1 ? 'item' : 'items'}.`, color: 'success' }
    return {
      title: `${action.label}: ${failed.length} of ${result.runs.length} failed`,
      description: failed.slice(0, 3).map(r => `${r.item ?? 'An item'}: ${r.error ?? 'it failed'}`).join(' · '), color: failed.length === result.runs.length ? 'error' : 'warning'
    }
  } catch (e) {
    return { title: `${action.label} didn't run`, description: errorText(e, 'It couldn\'t be started.'), color: 'error' }
  }
}
