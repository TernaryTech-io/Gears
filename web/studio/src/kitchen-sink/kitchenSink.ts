// The kitchen sink: a page with every component type the catalog has, laid out as a Builder would
// (each at its own default size, left to right, a new row when the 12 columns are full), with the
// data-bound ones reading the fixture people, and the containers holding a few components of
// their own (the collapsible one a table: the case a density change used to break). What the
// density tests and the visual-regression screenshots look at.
import type { ComponentCatalog, ComponentType, JsonValue, PageComponent, PageDocument } from '../api'

const item = 'people'
// A page size the builder offers (10, 25, 50, 100, 250, or 0 for all).
const bound = (pageSize = 10): JsonValue => ({ item, pageSize, filter: null, sort: null })
const url = (value: string): JsonValue => ({ from: 'url', name: null, url: value })
const byStatus = (series: JsonValue[] = [{ field: 'amount', aggregate: 'Sum', label: 'Amount' }], extra: Record<string, JsonValue> = {}): JsonValue =>
  ({ x: { field: 'status', bucket: null }, y: null, size: null, splitBy: null, series, limit: 10, order: 'x', descending: false, ...extra })

/** The properties each type needs to show something real; the rest keep their defaults. */
function propsOf(type: string): Record<string, JsonValue> {
  switch (type) {
    case 'table': case 'advancedTable': case 'editableTable': return { data: bound(), searchable: true, columns: tableColumns }
    case 'listView': return { data: bound(10), searchable: true, filterFields: ['status'], sortFields: ['name'] }
    case 'gridView': return { data: bound(10), searchable: true, columns: '3' }
    case 'barChart': case 'stackedBarChart': case 'pieChart': case 'funnelChart': case 'treemapChart': case 'sunburstChart': case 'waterfallChart':
      return { data: bound(0), chart: byStatus() }
    case 'lineChart': case 'sparkline':
      return { data: bound(0), chart: byStatus([{ field: null, aggregate: 'Count', label: 'People' }], { x: { field: 'joined', bucket: 'Month' } }) }
    case 'mixedChart':
      return { data: bound(0), chart: byStatus([{ field: 'amount', aggregate: 'Sum', label: 'Amount', type: 'bar' }, { field: 'score', aggregate: 'Average', label: 'Score', type: 'line' }]) }
    case 'scatterChart': return { data: bound(0), chart: byStatus([{ field: 'amount', aggregate: 'None' }], { x: { field: 'score', bucket: null }, y: 'amount' }) }
    case 'bubbleChart': return { data: bound(0), chart: byStatus([{ field: 'amount', aggregate: 'None' }], { x: { field: 'score', bucket: null }, y: 'amount', size: 'score' }) }
    case 'heatMap': case 'sankeyChart': return { data: bound(0), chart: byStatus([{ field: null, aggregate: 'Count' }], { y: 'team' }) }
    case 'statCard': return { data: bound(0), total: { aggregate: 'Sum', field: 'amount', trend: null } }
    case 'trendCard': return { data: bound(0), total: { aggregate: 'Sum', field: 'amount', trend: { field: 'joined', bucket: 'Month', periods: 6 } } }
    case 'image': return { src: url(avatarPicture), alt: 'A picture' }
    case 'circularImage': return { src: url(avatarPicture), alt: 'A person' }
    case 'text': return { value: 'Text: **bold**, plain and a [link](#).' }
    case 'textBlock': return { value: '### A text block\n\nA paragraph of text that wraps over a few lines at narrower widths, so its height follows its content.' }
    default: return {}
  }
}
const avatarPicture = `data:image/svg+xml,${encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="320" height="200"><rect width="320" height="200" fill="#7aa6e0"/><circle cx="160" cy="80" r="40" fill="#fff"/><rect x="90" y="130" width="140" height="50" rx="25" fill="#fff"/></svg>')}`

/** The tables' columns: the people's fields but their picture's address. */
const tableColumns: JsonValue = [...['name', 'email', 'status', 'team', 'amount', 'score', 'joined', 'active'].map(field => ({ field })), { field: 'avatarUrl', hidden: true }]

let made = 0
function component(types: Map<string, ComponentType>, type: string, layout: { x: number; y: number; w?: number; h?: number }, props: Record<string, JsonValue> = {}): PageComponent {
  const t = types.get(type)!
  const name = `${t.namePrefix}${++made}`
  return { id: name, type, name, layout: { x: layout.x, y: layout.y, w: layout.w ?? t.width, h: layout.h ?? t.height }, props: { ...propsOf(type), ...props } }
}

/** What goes inside a container: a field, a button and (in the collapsible one) a table. */
function contents(types: Map<string, ComponentType>, withTable: boolean): PageComponent[] {
  return [
    component(types, 'textInput', { x: 0, y: 0, w: 6 }, { label: 'Name' }),
    component(types, 'select', { x: 6, y: 0, w: 6 }, { label: 'Status' }),
    ...(withTable ? [component(types, 'table', { x: 0, y: 10, w: 12, h: 30 }, { data: bound(10), columns: tableColumns })] : [component(types, 'button', { x: 0, y: 10 })])
  ]
}

/** The list and grid views' template: a picture, the name and email, and the status. */
function template(types: Map<string, ComponentType>): PageComponent[] {
  return [
    component(types, 'circularImage', { x: 0, y: 0, w: 2, h: 6 }, { src: url('{{ item.avatarUrl }}') }),
    component(types, 'text', { x: 2, y: 0, w: 7, h: 3 }, { value: '**{{ item.name }}**' }),
    component(types, 'text', { x: 2, y: 3, w: 7, h: 3 }, { value: '{{ item.email }}', size: 'small', color: 'muted' }),
    component(types, 'text', { x: 9, y: 0, w: 3, h: 3 }, { value: '{{ item.status }}', align: 'right' })
  ]
}

export function kitchenSink(catalog: ComponentCatalog): PageDocument {
  made = 0
  const types = new Map(catalog.types.map(t => [t.type, t]))
  // Each type at its own width, left to right, a new row when the 12 columns are full; a row of
  // more than one is a Columns component (on a tablet, the narrow ones two to a row; on a phone,
  // each full width), a full-width one goes on the page as it is.
  const rows: PageComponent[][] = [[]]
  let x = 0
  for (const t of catalog.types) {
    // Frames and the page aren't placed (and Columns are what lays the rest out); a module needs a
    // module (it shows that it has none).
    if (t.placement !== 'Content' || t.type === 'columns') continue
    if (x + t.width > catalog.columns) {
      rows.push([])
      x = 0
    }
    const c = component(types, t.type, { x: 0, y: 0 })
    const slot = t.slots[0]
    if (t.type === 'listView' || t.type === 'gridView') c.slots = { [slot!.name]: template(types) }
    else if (t.type === 'container' || t.type === 'collapsibleContainer') c.slots = { [slot!.name]: contents(types, t.type === 'collapsibleContainer') }
    else if (t.type === 'steppedContainer' || t.type === 'tabbedContainer' || t.type === 'hero') {
      const list = (t.properties.find(p => p.key === (t.type === 'steppedContainer' ? 'steps' : t.type === 'hero' ? 'slides' : 'tabs'))?.default ?? []) as { id?: string; value?: string }[]
      const first = list[0]?.id ?? list[0]?.value
      if (first) c.slots = { [first]: contents(types, false) }
    }
    rows[rows.length - 1]!.push(c)
    x += t.width
  }
  const placed = rows.filter(r => r.length).map(row => {
    if (row.length === 1) return row[0]!
    const columns = component(types, 'columns', { x: 0, y: 0, w: 12, h: 1 }, {
      columns: row.map((c, i) => {
        const span = c.layout!.w
        return { id: `col${i + 1}`, span, ...(span < 6 ? { tablet: 6 } : { tablet: 12 }) }
      })
    })
    columns.slots = Object.fromEntries(row.map((c, i) => [`col${i + 1}`, [{ ...c, layout: { ...c.layout!, w: 12 } }]]))
    return columns
  })
  return {
    version: 3, name: 'KitchenSink', props: {}, components: placed,
    data: [{ id: 'people', name: item, source: null, model: 'Person', query: null }]
  }
}
