// An Application's menu, as the Navigation Builder edits it: the pages in order, sub-pages under
// their parent (one level), pages hidden from the menu, and pages limited to groups. It's saved
// with the project's files (.gears/navigation.json, see AppBuilderEndpoints); the pages come from
// the views.
import type { AppMenuItem, AppNavigation, PageView } from './api'

export type MenuNode = AppMenuItem
export type { AppNavigation }

/**
 * The menu for the pages there are now: the stored menu, without pages that are gone (their
 * sub-pages move up), then any pages it doesn't have yet, by their order.
 */
export function arrange(pages: PageView[], menu: MenuNode[]): MenuNode[] {
  const names = new Set(pages.map(p => p.name))
  const placed = new Set<string>()
  const keep = (nodes: MenuNode[]): MenuNode[] => nodes.flatMap(node => {
    const children = keep(node.children ?? [])
    if (!names.has(node.name) || placed.has(node.name)) return children
    placed.add(node.name)
    return [{ name: node.name, children }]
  })
  const kept = keep(menu)
  const added = [...pages].sort((a, b) => a.order - b.order || a.name.localeCompare(b.name))
    .filter(p => !placed.has(p.name)).map(p => ({ name: p.name, children: [] }))
  return [...kept, ...added]
}

/** The menu by the pages' own order, flat: what Reset goes back to. */
export function byPageOrder(pages: PageView[]): MenuNode[] {
  return arrange(pages, [])
}
