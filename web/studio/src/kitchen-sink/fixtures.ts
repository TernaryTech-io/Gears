// The kitchen sink's data: a fixed list of people, answered as the server would answer a page's
// reads (rows a page at a time, sorted, filtered by a search, or grouped with totals for a chart),
// so the page looks the same on every run and needs no server.
import type { FieldType, FilterCondition, FilterGroup, PageDataChoices, PageDataRequest, PageDataResult, PageDataSchema } from '../api'

const statuses = ['Active', 'Invited', 'Paused', 'Left']
const teams = ['Sales', 'Support', 'Product', 'Finance']
const names = ['Ada Lovelace', 'Grace Hopper', 'Alan Turing', 'Katherine Johnson', 'Edsger Dijkstra', 'Barbara Liskov', 'Donald Knuth', 'Margaret Hamilton',
  'Ken Thompson', 'Frances Allen', 'Dennis Ritchie', 'Radia Perlman', 'Tim Berners-Lee', 'Hedy Lamarr', 'John McCarthy', 'Shafi Goldwasser',
  'Niklaus Wirth', 'Adele Goldberg', 'Leslie Lamport', 'Annie Easley', 'Bjarne Stroustrup', 'Sophie Wilson', 'Guido van Rossum', 'Evelyn Boyd Granville']

/** A picture of the person's initials, so images load without the network. */
function avatar(name: string, n: number) {
  const initials = name.split(' ').map(w => w[0]).join('').slice(0, 2)
  const hue = (n * 47) % 360
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="96" height="96"><rect width="96" height="96" fill="hsl(${hue} 55% 55%)"/>`
    + `<text x="48" y="60" font-family="sans-serif" font-size="36" text-anchor="middle" fill="#fff">${initials}</text></svg>`
  return `data:image/svg+xml,${encodeURIComponent(svg)}`
}

export const columns: { name: string; type: FieldType }[] = [
  { name: 'id', type: 'Key' }, { name: 'name', type: 'Text' }, { name: 'email', type: 'Text' }, { name: 'status', type: 'Text' },
  { name: 'team', type: 'Text' }, { name: 'amount', type: 'Decimal' }, { name: 'score', type: 'Integer' }, { name: 'joined', type: 'Date' },
  { name: 'active', type: 'Boolean' }, { name: 'avatarUrl', type: 'Text' }
]

export const people: Record<string, unknown>[] = names.map((name, i) => ({
  id: `p${String(i + 1).padStart(2, '0')}`, name, email: `${name.split(' ')[0]!.toLowerCase()}@example.com`,
  status: statuses[i % statuses.length], team: teams[(i * 3) % teams.length], amount: 1200 + ((i * 7919) % 8800), score: 40 + ((i * 37) % 60),
  joined: `2026-${String((i % 10) + 1).padStart(2, '0')}-${String((i % 27) + 1).padStart(2, '0')}`, active: i % 3 !== 2, avatarUrl: avatar(name, i)
}))

function matches(row: Record<string, unknown>, node: FilterGroup | FilterCondition): boolean {
  if (node.kind === 'group')
    return node.logic === 'Or' ? node.children.some(c => matches(row, c)) : node.children.every(c => matches(row, c))
  const value = String(row[node.field] ?? '').toLowerCase()
  const wanted = String(node.value ?? '').toLowerCase()
  switch (node.operator) {
    case 'Contains': return value.includes(wanted)
    case 'Equals': return value === wanted
    case 'NotEquals': return value !== wanted
    case 'In': return (node.values ?? []).map(v => v.toLowerCase()).includes(value)
    default: return true
  }
}

function bucketOf(value: unknown, bucket: string | null | undefined) {
  const text = String(value ?? '')
  return bucket === 'Year' ? `${text.slice(0, 4)}-01-01` : bucket === 'Month' ? `${text.slice(0, 7)}-01` : text
}

function total(rows: Record<string, unknown>[], fn: string, field: string | null | undefined) {
  if (fn === 'Count' || !field) return rows.length
  const values = rows.map(r => Number(r[field] ?? 0))
  switch (fn) {
    case 'Sum': return values.reduce((a, b) => a + b, 0)
    case 'Average': return values.length ? values.reduce((a, b) => a + b, 0) / values.length : 0
    case 'Minimum': return Math.min(...values)
    case 'Maximum': return Math.max(...values)
    default: return rows.length
  }
}

/** The page data endpoint's answer for the kitchen sink. */
export function pageData(request: PageDataRequest): PageDataResult {
  let rows = request.filter ? people.filter(r => matches(r, request.filter!)) : [...people]
  for (const sort of [...(request.sort ?? [])].reverse())
    rows.sort((a, b) => (String(a[sort.field]) < String(b[sort.field]) ? -1 : String(a[sort.field]) > String(b[sort.field]) ? 1 : 0) * (sort.descending ? -1 : 1))

  if (request.groupBy?.length || request.aggregates?.length) {
    const groups = new Map<string, Record<string, unknown>[]>()
    for (const row of rows) {
      const key = JSON.stringify((request.groupBy ?? []).map(g => bucketOf(row[g.field], g.bucket)))
      groups.set(key, [...(groups.get(key) ?? []), row])
    }
    const keys = [...groups.keys()].sort()
    const aggregates = request.aggregates ?? []
    return {
      columns: [
        ...(request.groupBy ?? []).map(g => ({ name: g.field, type: columns.find(c => c.name === g.field)?.type ?? null })),
        ...aggregates.map(a => ({ name: a.name ?? (a.field ? `${a.function} of ${a.field}` : 'Count'), type: 'Decimal' as FieldType }))
      ],
      rows: keys.map(k => [...(JSON.parse(k) as unknown[]), ...aggregates.map(a => total(groups.get(k)!, a.function, a.field))]),
      total: keys.length
    }
  }

  const page = rows.slice(request.skip, request.skip + request.take)
  return { columns, rows: page.map(r => columns.map(c => r[c.name] ?? null)), total: rows.length }
}

/** A filter's choices: the field's values. */
export function choices(field: string): PageDataChoices {
  const values = [...new Set(people.map(p => String(p[field] ?? '')))].sort()
  return { choices: values.map(v => ({ key: v, name: v })), more: false }
}

/** What the builder can bind to: the people, as a model of the Project Database. */
export const schema: PageDataSchema = {
  sources: [{
    name: null, label: 'Project Database', kind: 'Database', writable: true,
    models: [{ name: 'Person', fields: columns.map(c => ({ name: c.name, type: c.type, nullable: c.name !== 'id', operators: ['Equals', 'Contains'] })) }]
  }],
  queries: []
}
