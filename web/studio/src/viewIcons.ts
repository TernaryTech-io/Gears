// Icons for views and pages in the Studio. A page's menu icon is stored as a Lucide name
// ("i-lucide-shopping-cart"), which the app menu still draws with Nuxt UI; the Tabler icon of the
// same name shows it in Gears UI.
import type { ViewDefinition } from './api'

export const kindIcon: Record<ViewDefinition['kind'], string> = { table: 'table', form: 'forms', detail: 'file-search', page: 'file-text' }

/** The Tabler icon for a page's stored icon. */
export function pageIcon(stored: string | null | undefined) {
  return stored?.replace(/^i-lucide-/, '') || 'file-text'
}

/** The icons a page can have in the menu, as stored. */
export const pageIcons = ['file-text', 'shopping-cart', 'package', 'users', 'user', 'receipt', 'truck', 'calendar', 'folder', 'tag', 'briefcase', 'chart-bar', 'settings', 'list']
  .map(name => `i-lucide-${name}`)
