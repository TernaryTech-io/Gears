// An Application's menu, as the Navigation Builder edits it: the pages in order, sub-pages under
// their parent (one level), pages hidden from the menu, and pages limited to groups. It's saved
// with the project's files (.gears/navigation.json, see AppBuilderEndpoints); the pages are the Page
// Builder's.
import type { AppMenuItem, AppNavigation, PageDocument } from './api'

export type MenuNode = AppMenuItem
export type { AppNavigation }

/** A page as the menu knows it: its name, its title (shown in the menu), its icon (the Page Builder's), and its place among the pages. */
export interface MenuPage { name: string; title: string | null; icon: string | null; order: number }

/** The icon a page has in the menu when it sets none. */
export const defaultPageIcon = 'layout-dashboard'

/** The Page Builder's pages as the menu knows them, in their order. */
export function menuPages(pages: PageDocument[]): MenuPage[] {
  return pages.map((p, order) => ({
    // A title with an expression ({{ projectForm.record.name }}) is worked out on its page; the menu shows the page's name.
    name: p.name, title: typeof p.props?.title === 'string' && p.props.title && !p.props.title.includes('{{') ? p.props.title : null,
    icon: typeof p.props?.icon === 'string' && p.props.icon ? p.props.icon : null, order
  }))
}

/**
 * The menu for the pages there are now: the stored menu, without pages that are gone (their
 * sub-pages move up), then any pages it doesn't have yet, by their order.
 */
export function arrange(pages: MenuPage[], menu: MenuNode[]): MenuNode[] {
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
export function byPageOrder(pages: MenuPage[]): MenuNode[] {
  return arrange(pages, [])
}
