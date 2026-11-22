// What a page's scripts can use, in one place: the Run script and transformer editors' completions,
// and the App Builder's Documentation, read it. The page answers each call (pageRuntime.ts,
// scriptApi); the sandbox runs the script (runtime/page/sandbox.ts).

/** Where a script runs: a Run script handler, or a data item's transformer. */
export type ScriptKind = 'handler' | 'transformer'

export interface ScriptFunction {
  /** What it's called, as typed: gears.get. */
  name: string
  /** How it's called. */
  signature: string
  description: string
  example: string
  /** What the editor inserts. */
  insertText: string
  /** Where it's allowed: a transformer may only read values (and log). */
  in: ScriptKind[]
}

const both: ScriptKind[] = ['handler', 'transformer']
const handler: ScriptKind[] = ['handler']

export const SCRIPT_FUNCTIONS: ScriptFunction[] = [
  {
    name: 'gears.get', signature: 'await gears.get(path)', in: both, insertText: "gears.get('')",
    description: 'A value, read as an expression reads it: a component\'s state, a data item\'s, a variable, page, user or app.',
    example: "const order = await gears.get('ordersTable.selectedRow')"
  },
  {
    name: 'gears.call', signature: 'await gears.call(name, method, params?)', in: handler, insertText: "gears.call('', '', {})",
    description: 'Calls a component\'s method (the ones listed under Components), or a data item\'s refresh. It waits for a save or a refresh to finish.',
    example: "await gears.call('ordersTable', 'selectRow', { row: 1 })"
  },
  {
    name: 'gears.set', signature: 'await gears.set(variable, value)', in: handler, insertText: "gears.set('', )",
    description: 'Sets a page variable (not a module\'s input: the page sets those).',
    example: "await gears.set('total', 42)"
  },
  {
    name: 'gears.refresh', signature: 'await gears.refresh(item)', in: handler, insertText: "gears.refresh('')",
    description: 'Loads a data item again, and every component reading it. Gives true when it did.',
    example: "await gears.refresh('orders')"
  },
  {
    name: 'gears.read', signature: 'await gears.read(item, { skip?, take? })', in: handler, insertText: "gears.read('')",
    description: 'A data item\'s rows, through the server as its components read them, its filters applied: a list of objects by field, at most 1,000 at once.',
    example: "const orders = await gears.read('orders', { take: 100 })"
  },
  {
    name: 'gears.notify', signature: 'gears.notify(title, message?, look?)', in: handler, insertText: "gears.notify('')",
    description: 'Shows a notification. look is neutral (the default), success, warning or error.',
    example: "gears.notify('Saved', 'The order was updated.', 'success')"
  },
  {
    name: 'gears.goTo', signature: 'gears.goTo(page, values?)', in: handler, insertText: "gears.goTo('')",
    description: 'Opens a page of the app, with values for its address (its params).',
    example: "gears.goTo('Order', { order: order.Id })"
  },
  {
    name: 'console.log', signature: 'console.log(...values)', in: both, insertText: 'console.log()',
    description: 'Writes to the browser\'s console (and, in the Page Builder, its Console panel). Also console.info, console.warn and console.error.',
    example: "console.log('rows read', rows.length)"
  }
]

/** The values a script is given, besides gears and console. */
export const SCRIPT_VALUES: { name: string; in: ScriptKind[]; description: string }[] = [
  { name: 'item', in: handler, description: 'In a List or Grid view\'s card: its row, by field (item.Name). null elsewhere.' },
  { name: 'index', in: handler, description: 'In a List or Grid view\'s card: the row\'s place, from 0. null elsewhere.' },
  { name: 'rows', in: ['transformer'], description: 'What the data item read, each an object by field: a page of rows, a chart\'s groups or a card\'s totals.' }
]

/** The editor's completions for a kind of script. */
export const scriptCompletionsFor = (kind: ScriptKind) => [
  ...SCRIPT_FUNCTIONS.filter(f => f.in.includes(kind)).map(f => ({ label: f.name, insertText: f.insertText, detail: `${f.description} ${f.example}`, kind: 'function' as const })),
  ...SCRIPT_VALUES.filter(v => v.in.includes(kind)).map(v => ({ label: v.name, detail: v.description, kind: 'value' as const }))
]
