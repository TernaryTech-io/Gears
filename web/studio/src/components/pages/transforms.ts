// Transformers: a script on a component's data (its binding's `transform`) that reshapes the rows
// it shows. It runs in the sandbox (runtime/page/sandbox.ts) with `rows` (what was read: a page of
// rows, a chart's groups, a card's totals, each an object by field) and returns rows. It may read the
// page's values (gears.get) and log; nothing else, since it runs while data loads. The builder's
// canvas runs them too (its Console panel shows their output). Filter choices and a script's own
// gears.read get the rows as they are.
import { ApiError, type FieldType, type PageDataResult } from '../../api'
import type { ScriptApi } from '../runtime/page/sandbox'

/** Whose transformer it is (a component, by name) and its script. */
export interface TransformOwner { name: string; script: string }

/** Reshapes what a component read, by its transformer. */
export type Transformer = (owner: TransformOwner, result: PageDataResult) => Promise<PageDataResult>

/** Whether a script is a transformer (it isn't empty). */
export const transforms = (script: string | null | undefined) => !!script?.trim()

/** What a transformer's script may ask: values (and log); the rest is refused. */
export function transformApi(get: (path: string) => unknown, log: ScriptApi['log']): ScriptApi {
  const refuse = () => { throw new Error('A transformer only reshapes its rows: it can read values (gears.get), not change the page.') }
  return { get, call: refuse, set: refuse, refresh: refuse, read: refuse, notify: refuse, goTo: refuse, log }
}

/** A result's rows as objects by field. */
export const rowObjectsOf = (result: PageDataResult) => result.rows.map(row => Object.fromEntries(result.columns.map((c, i) => [c.name, row[i]])))

/** A field's type from a value a transformer made. */
function typeOf(value: unknown): FieldType | null {
  if (typeof value === 'number') return Number.isInteger(value) ? 'Integer' : 'Decimal'
  if (typeof value === 'boolean') return 'Boolean'
  if (typeof value === 'string') return /^\d{4}-\d{2}-\d{2}$/.test(value) ? 'Date' : /^\d{4}-\d{2}-\d{2}T/.test(value) ? 'DateTime' : 'Text'
  return value === null || value === undefined ? null : 'Text'
}

/**
 * The rows a transformer returned as a result: its columns are the rows' fields (in the order they
 * first appear), typed as they were read or by their values. The total stays the data's.
 */
export function asResult(read: PageDataResult, rows: unknown, item: string): PageDataResult {
  if (!Array.isArray(rows) || rows.some(r => !r || typeof r !== 'object' || Array.isArray(r)))
    throw new ApiError(0, 'transform', `${item}'s transformer must return rows: a list of objects, such as rows.map(r => ({ ...r, Total: r.Price * r.Quantity })).`)
  const names: string[] = []
  for (const row of rows as Record<string, unknown>[]) for (const key of Object.keys(row)) if (!names.includes(key)) names.push(key)
  const was = new Map(read.columns.map(c => [c.name, c.type]))
  const columns = names.map(name => ({
    name, type: was.get(name) ?? typeOf((rows as Record<string, unknown>[]).find(r => r[name] !== null && r[name] !== undefined)?.[name])
  }))
  return {
    columns, total: read.total, related: read.related, child: read.child,
    rows: (rows as Record<string, unknown>[]).map(r => names.map(n => (r[n] === undefined ? null : r[n])))
  }
}

/** A transformer's failure, as the component reading it shows it. */
export const transformError = (item: string, e: unknown) =>
  new ApiError(0, 'transform', `${item}'s transformer failed: ${e instanceof Error ? e.message : String(e)}`)
