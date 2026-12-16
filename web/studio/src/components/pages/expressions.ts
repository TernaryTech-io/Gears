// The page's expressions, {{ }} in a bindable property or a handler's values: `Hello {{ user.name }}`,
// `{{ orders.total > 0 }}`. Not JavaScript: a small language read and worked out here, the same
// as the server's checker (PageExpressions.cs) reads it: names and their values (.name, [ ]),
// text, numbers, true, false, null, lists ([1, 2]), arithmetic, comparisons, &&, ||, ??, !, ? :
// and a few functions. It reads only what it's given (the page's state), so nothing in it can
// reach the browser: no window, no fetch, no prototypes.

export const MAX_LENGTH = 2000
const MAX_NESTING = 40

/** A function expressions can call. */
import { DATE_FUNCTIONS, DATE_NAMES } from './dates.ts'

export interface ExpressionFunction { name: string; least: number; most: number; signature: string; description: string; run: (...args: unknown[]) => unknown }

/**
 * One record of a model by its key, for record('Client', id) (Related-Records-Plan step 4): the
 * record by field, or null (none, or not loaded yet). `source` is an External Data Source's name,
 * null for the Project Database. The page gives it (step 5); without one, record gives null.
 */
export type RecordReader = (model: string, key: string, source: string | null) => unknown

/** What a name gives: the page's state (a component's values, a data item's, a variable, page, user, app); and `records`, what record() reads. */
export type NameReader = ((name: string) => unknown) & { records?: RecordReader }

export class ExpressionError extends Error {}

type Node =
  | { kind: 'literal'; value: unknown }
  | { kind: 'name'; name: string }
  | { kind: 'member'; target: Node; name: string | null; index: Node | null }
  | { kind: 'call'; fn: string; args: Node[] }
  | { kind: 'unary'; op: string; operand: Node }
  | { kind: 'binary'; op: string; left: Node; right: Node }
  | { kind: 'conditional'; test: Node; then: Node; else: Node }
  | { kind: 'list'; items: Node[] }

/** Text with expressions, read: its parts, text and expressions in order. */
export interface Template { parts: ({ text: string } | { node: Node; source: string })[]; whole: boolean }

// ---- Values ----

/** Whether a value holds an expression: text with {{. */
export const hasExpression = (value: unknown): value is string => typeof value === 'string' && value.includes('{{')

/** Whether a value counts as set: not undefined, null, false, 0, NaN, empty text or an empty list. */
export function truthy(v: unknown): boolean {
  return !(v === undefined || v === null || v === false || v === 0 || v === '' || (typeof v === 'number' && Number.isNaN(v)) || (Array.isArray(v) && v.length === 0))
}

/** A value as text: empty for nothing, JSON for lists and objects. */
export function display(v: unknown): string {
  if (v === undefined || v === null) return ''
  if (typeof v === 'string') return v
  if (typeof v === 'number') return Number.isFinite(v) ? String(v) : ''
  if (typeof v === 'boolean') return v ? 'true' : 'false'
  try {
    return JSON.stringify(v)
  } catch {
    return ''
  }
}

const plain = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v)
const blocked = new Set(['__proto__', 'prototype', 'constructor'])

/** A member of a value: a list's item or length, text's length, an object's own value. Nothing else (no prototypes, no functions). */
function member(target: unknown, key: unknown): unknown {
  if (Array.isArray(target)) {
    if (key === 'length') return target.length
    const i = typeof key === 'number' ? key : typeof key === 'string' && /^\d+$/.test(key) ? Number(key) : NaN
    return Number.isInteger(i) && i >= 0 && i < target.length ? target[i] : null
  }
  if (typeof target === 'string') return key === 'length' ? target.length : null
  if (!plain(target)) return null
  const name = typeof key === 'number' ? String(key) : typeof key === 'string' ? key : null
  if (name === null || blocked.has(name) || !Object.prototype.hasOwnProperty.call(target, name)) return null
  const v = target[name]
  return typeof v === 'function' ? null : v ?? null
}

const toNumber = (v: unknown): number => (v === null || v === undefined || v === '' ? 0 : typeof v === 'boolean' ? (v ? 1 : 0) : Number(v))
const numberOrNull = (n: number) => (Number.isFinite(n) ? n : null)

function equal(a: unknown, b: unknown): boolean {
  a ??= null
  b ??= null
  if (a === b) return true
  if (typeof a === 'number' && typeof b === 'string' && b !== '') return a === Number(b)
  if (typeof b === 'number' && typeof a === 'string' && a !== '') return b === Number(a)
  if (typeof a === 'object' && typeof b === 'object' && a !== null && b !== null) return JSON.stringify(a) === JSON.stringify(b)
  return false
}

function compare(op: string, a: unknown, b: unknown): boolean {
  if (a === null || a === undefined || b === null || b === undefined) return false
  const [x, y] = typeof a === 'string' && typeof b === 'string' ? [a, b] : [toNumber(a), toNumber(b)]
  return op === '<' ? x < y : op === '<=' ? x <= y : op === '>' ? x > y : x >= y
}

const field = (row: unknown, name: unknown) => (typeof name === 'string' && name ? member(row, name) : row)
const asList = (v: unknown): unknown[] => (Array.isArray(v) ? v : v === null || v === undefined ? [] : [v])
function asDate(v: unknown): Date | null {
  if (v === null || v === undefined || v === '') return null
  // A date alone (YYYY-MM-DD) is that day where the user is, not midnight UTC.
  // A time alone (HH:mm) is that time today.
  const time = typeof v === 'string' ? /^(\d{1,2}):(\d{2})(?::(\d{2}))?$/.exec(v) : null
  if (time) {
    const d = new Date()
    d.setHours(Number(time[1]), Number(time[2]), Number(time[3] ?? 0), 0)
    return Number.isNaN(d.getTime()) ? null : d
  }
  const d = typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v) ? new Date(`${v}T00:00:00`) : new Date(v as string | number)
  return Number.isNaN(d.getTime()) ? null : d
}

/** The functions, as the server's checker has them. */
export const FUNCTIONS: ExpressionFunction[] = [
  {
    name: 'format', least: 1, most: 2, signature: 'format(number, decimals?)', description: 'A number shown with the user\'s separators, with that many decimals.',
    run: (v, decimals) => {
      if (v === null || v === undefined || v === '') return ''
      const n = Number(v)
      if (!Number.isFinite(n)) return display(v)
      const d = typeof decimals === 'number' ? Math.max(0, Math.min(10, Math.round(decimals))) : undefined
      return n.toLocaleString(undefined, d === undefined ? undefined : { minimumFractionDigits: d, maximumFractionDigits: d })
    }
  },
  {
    name: 'date', least: 1, most: 2, signature: 'date(value, style?)', description: 'A date shown in the user\'s way: style "date" (the default), "time" or "datetime".',
    run: (v, style) => {
      const d = asDate(v)
      if (!d) return ''
      return style === 'time' ? d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })
        : style === 'datetime' ? d.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
          : d.toLocaleDateString(undefined, { dateStyle: 'medium' })
    }
  },
  {
    name: 'count', least: 1, most: 1, signature: 'count(list)', description: 'How many there are in a list (or characters in text).',
    run: v => (Array.isArray(v) ? v.length : typeof v === 'string' ? v.length : plain(v) ? Object.keys(v).length : 0)
  },
  {
    name: 'sum', least: 1, most: 2, signature: 'sum(list, field?)', description: 'The sum of a list\'s numbers, or of a field of its rows.',
    run: (list, name) => numberOrNull(asList(list).reduce<number>((total, row) => total + (Number(field(row, name)) || 0), 0))
  },
  {
    name: 'join', least: 1, most: 3, signature: 'join(list, separator?, field?)', description: 'A list\'s values as text, separated by ", " or the separator.',
    run: (list, separator, name) => asList(list).map(row => display(field(row, name))).join(typeof separator === 'string' ? separator : ', ')
  },
  {
    name: 'includes', least: 2, most: 2, signature: 'includes(list, value)', description: 'Whether a list holds the value (text matched case aside): includes(user.groups, \'Finance\').',
    run: (list, value) => asList(list).some(item => typeof item === 'string' && typeof value === 'string' ? item.toLowerCase() === value.toLowerCase() : item === value)
  },
  { name: 'lower', least: 1, most: 1, signature: 'lower(text)', description: 'The text in lower case.', run: v => display(v).toLowerCase() },
  { name: 'upper', least: 1, most: 1, signature: 'upper(text)', description: 'The text in upper case.', run: v => display(v).toUpperCase() },
  {
    // Worked out by evaluate, through the page's RecordReader.
    name: 'record', least: 2, most: 3, signature: "record('Model', key, 'Data source'?)",
    description: "One record of a model by its key: record('Client', project.record.ClientId).Email. A third value names an External Data Source. Null when there's none.",
    run: () => null
  },
  {
    name: 'round', least: 1, most: 2, signature: 'round(number, decimals?)', description: 'The number rounded, to that many decimals.',
    run: (v, decimals) => {
      const d = typeof decimals === 'number' ? Math.max(0, Math.min(10, Math.round(decimals))) : 0
      return v === null || v === undefined || v === '' ? null : numberOrNull(Number(toNumber(v).toFixed(d)))
    }
  }
]
// The date functions (dates.ts): addDays, addMonths, addYears, startOf, endOf, daysBetween, formatDate.
FUNCTIONS.push(...(DATE_FUNCTIONS as ExpressionFunction[]))
const functions = new Map(FUNCTIONS.map(f => [f.name, f]))

/** The names every expression can read, and their values. */
export const GLOBALS: Record<string, { description: string; members: { name: string; description: string }[] }> = {
  page: { description: 'The page.', members: [{ name: 'params', description: 'The values its address carries (?ticket=42).' }] },
  user: {
    description: 'Who\'s signed in.',
    members: [{ name: 'name', description: 'Their name.' }, { name: 'email', description: 'Their email address.' },
      { name: 'groups', description: 'Their User Groups in this environment, by name: includes(user.groups, \'Finance\').' }]
  },
  today: { description: "The day today, where you are: 2026-11-27. addDays(today, -30), startOf(today, 'month').", members: [] },
  now: { description: 'This moment, in UTC: 2026-11-27T15:30:00Z.', members: [] },
  app: {
    description: 'The app.',
    members: [{ name: 'environment', description: 'development, staging or production.' }, { name: 'theme', description: 'light or dark.' }]
  }
}

// ---- Reading ----

type Token = { kind: 'number' | 'text' | 'name' | 'op' | 'end'; value: string; at: number }
const OPERATORS = ['===', '!==', '&&', '||', '??', '==', '!=', '<=', '>=', '<', '>', '+', '-', '*', '/', '%', '!', '?', ':', '.', ',', '(', ')', '[', ']']

/** The tokens of the expression starting at `start` (after {{), up to its }}; `end` is after the }}. */
function tokenize(text: string, start: number): { tokens: Token[]; end: number } {
  const tokens: Token[] = []
  let at = start
  for (;;) {
    while (at < text.length && /\s/.test(text[at]!)) at++
    if (at >= text.length) throw new ExpressionError('an expression isn\'t closed with }}.')
    const c = text[at]!
    if (c === '}' && text[at + 1] === '}') {
      tokens.push({ kind: 'end', value: '}}', at })
      return { tokens, end: at + 2 }
    }
    if (/\d/.test(c)) {
      const from = at
      while (at < text.length && /\d/.test(text[at]!)) at++
      if (text[at] === '.' && /\d/.test(text[at + 1] ?? '')) {
        at++
        while (at < text.length && /\d/.test(text[at]!)) at++
      }
      tokens.push({ kind: 'number', value: text.slice(from, at), at: from })
      continue
    }
    if (c === '"' || c === '\'') {
      const from = at++
      let value = ''
      for (;;) {
        if (at >= text.length) throw new ExpressionError('a text in an expression isn\'t closed with its quote.')
        if (text[at] === c) break
        if (text[at] === '\\' && at + 1 < text.length) at++
        value += text[at++]
      }
      at++
      tokens.push({ kind: 'text', value, at: from })
      continue
    }
    if (/[\p{L}_$]/u.test(c)) {
      const from = at
      while (at < text.length && /[\p{L}\p{N}_$]/u.test(text[at]!)) at++
      tokens.push({ kind: 'name', value: text.slice(from, at), at: from })
      continue
    }
    const op = OPERATORS.find(o => text.startsWith(o, at))
    if (op) {
      tokens.push({ kind: 'op', value: op, at })
      at += op.length
      continue
    }
    throw new ExpressionError('{}=;`'.includes(c) ? `an expression can't have ${c} there (it isn't JavaScript).` : `an expression can't have ${c}.`)
  }
}

function parse(tokens: Token[]): Node {
  let at = 0
  let depth = 0
  const peek = () => tokens[at]!
  const is = (op: string) => peek().kind === 'op' && peek().value === op
  const take = (op: string) => (is(op) ? (at++, true) : false)
  const expect = (op: string) => {
    if (!take(op)) throw new ExpressionError(peek().kind === 'end' ? `an expression ends where ${op} was expected.` : `${op} was expected before ${peek().value}.`)
  }
  const deeper = () => { if (++depth > MAX_NESTING) throw new ExpressionError(`an expression nests at most ${MAX_NESTING} deep.`) }

  function conditional(): Node {
    deeper()
    let test = or()
    if (take('?')) {
      const then = conditional()
      expect(':')
      test = { kind: 'conditional', test, then, else: conditional() }
    }
    depth--
    return test
  }
  const left = (next: () => Node, ops: string[]) => (): Node => {
    let node = next()
    while (peek().kind === 'op' && ops.includes(peek().value)) {
      const op = tokens[at++]!.value
      node = { kind: 'binary', op, left: node, right: next() }
    }
    return node
  }
  const multiplicative = left(prefix, ['*', '/', '%'])
  const additive = left(multiplicative, ['+', '-'])
  const comparison = left(additive, ['<', '<=', '>', '>='])
  const equality = left(comparison, ['==', '!=', '===', '!=='])
  const and = left(equality, ['&&'])
  const or = left(and, ['||', '??'])

  function prefix(): Node {
    if (is('!') || is('-')) {
      const op = tokens[at++]!.value
      deeper()
      const operand = prefix()
      depth--
      return { kind: 'unary', op, operand }
    }
    return postfix()
  }
  function postfix(): Node {
    let node = primary()
    for (;;) {
      if (take('.')) {
        if (peek().kind !== 'name') throw new ExpressionError('a name must follow a dot.')
        node = { kind: 'member', target: node, name: tokens[at++]!.value, index: null }
      } else if (take('[')) {
        const index = conditional()
        expect(']')
        node = { kind: 'member', target: node, name: null, index }
      } else if (is('(')) {
        if (node.kind !== 'name') throw new ExpressionError('only Gears\' functions can be called, by name: count(list).')
        at++
        const args: Node[] = []
        if (!take(')')) {
          do args.push(conditional())
          while (take(','))
          expect(')')
        }
        if (node.name === 'record') recordArguments(args)
        node = { kind: 'call', fn: node.name, args }
      } else return node
    }
  }
  function primary(): Node {
    const token = peek()
    if (token.kind === 'number') return at++, { kind: 'literal', value: Number(token.value) }
    if (token.kind === 'text') return at++, { kind: 'literal', value: token.value }
    if (token.kind === 'name') {
      at++
      return token.value === 'true' ? { kind: 'literal', value: true } : token.value === 'false' ? { kind: 'literal', value: false }
        : token.value === 'null' ? { kind: 'literal', value: null } : { kind: 'name', name: token.value }
    }
    if (token.kind === 'end') throw new ExpressionError('an expression ends where a value was expected.')
    if (take('(')) {
      const inner = conditional()
      expect(')')
      return inner
    }
    if (take('[')) {
      const items: Node[] = []
      if (!take(']')) {
        do items.push(conditional())
        while (take(','))
        expect(']')
      }
      return { kind: 'list', items }
    }
    throw new ExpressionError(`an expression can't have ${token.value} there.`)
  }

  if (peek().kind === 'end') throw new ExpressionError('{{ }} is empty: put a name or a value in it.')
  const node = conditional()
  if (peek().kind !== 'end') throw new ExpressionError(`an expression can't go on with ${peek().value} there.`)
  return node
}

/** record's model, and its data source when it has one, are written as text, so what a page reads is known when it's saved. */
function recordArguments(args: Node[]) {
  const text = (n: Node | undefined) => n?.kind === 'literal' && typeof n.value === 'string' && n.value.trim().length > 0
  if (args.length && !text(args[0])) throw new ExpressionError("record's model is written as text: record('Client', id).")
  if (args.length > 2 && !text(args[2])) throw new ExpressionError("record's data source is written as text: record('Contact', id, 'CRM').")
}

/** A key as record reads it: text or a number, as text; null for none. */
function keyOf(v: unknown): string | null {
  if (typeof v === 'number') return Number.isFinite(v) ? String(v) : null
  if (typeof v === 'string') return v.trim() || null
  return null
}

const cache = new Map<string, Template | ExpressionError>()

/** Reads text with expressions (kept, so the same text is read once); throws an ExpressionError when it doesn't read. */
export function read(text: string): Template {
  const known = cache.get(text)
  if (known instanceof ExpressionError) throw known
  if (known) return known
  try {
    if (text.length > MAX_LENGTH) throw new ExpressionError(`it can be at most ${MAX_LENGTH.toLocaleString()} characters.`)
    const parts: Template['parts'] = []
    let at = 0
    while (at < text.length) {
      const open = text.indexOf('{{', at)
      if (open < 0) {
        parts.push({ text: text.slice(at) })
        break
      }
      if (open > at) parts.push({ text: text.slice(at, open) })
      const { tokens, end } = tokenize(text, open + 2)
      parts.push({ node: parse(tokens), source: text.slice(open, end) })
      at = end
    }
    const expressions = parts.filter(p => 'node' in p).length
    const template = { parts, whole: expressions === 1 && parts.every(p => 'node' in p || !p.text.trim()) }
    if (cache.size > 2000) cache.clear()
    cache.set(text, template)
    return template
  } catch (e) {
    if (!(e instanceof ExpressionError)) throw e
    cache.set(text, e)
    throw e
  }
}

// ---- Working out ----

function evaluate(node: Node, names: NameReader): unknown {
  switch (node.kind) {
    case 'literal': return node.value
    // today and now are the date's, when nothing the expression reads has the name.
    case 'name': return names(node.name) ?? DATE_NAMES[node.name]?.() ?? null
    case 'member': return member(evaluate(node.target, names), node.name ?? evaluate(node.index!, names))
    case 'list': return node.items.map(i => evaluate(i, names))
    case 'call': {
      const fn = functions.get(node.fn)
      if (!fn) throw new ExpressionError(`there's no function ${node.fn}.`)
      if (node.args.length < fn.least || node.args.length > fn.most) throw new ExpressionError(`${fn.name} takes ${fn.least === fn.most ? fn.least : `${fn.least} to ${fn.most}`} values: ${fn.signature}.`)
      if (fn.name === 'record') {
        const args = node.args.map(a => evaluate(a, names))
        const key = keyOf(args[1])
        return key === null ? null : names.records?.(String(args[0]), key, args.length > 2 ? String(args[2]) : null) ?? null
      }
      return fn.run(...node.args.map(a => evaluate(a, names)))
    }
    case 'unary': {
      const v = evaluate(node.operand, names)
      return node.op === '!' ? !truthy(v) : v === null || v === undefined ? null : numberOrNull(-toNumber(v))
    }
    case 'conditional': return truthy(evaluate(node.test, names)) ? evaluate(node.then, names) : evaluate(node.else, names)
    case 'binary': {
      const { op } = node
      if (op === '&&') { const a = evaluate(node.left, names); return truthy(a) ? evaluate(node.right, names) : a }
      if (op === '||') { const a = evaluate(node.left, names); return truthy(a) ? a : evaluate(node.right, names) }
      if (op === '??') { const a = evaluate(node.left, names); return a === null || a === undefined ? evaluate(node.right, names) : a }
      const a = evaluate(node.left, names)
      const b = evaluate(node.right, names)
      switch (op) {
        case '==': case '===': return equal(a, b)
        case '!=': case '!==': return !equal(a, b)
        case '<': case '<=': case '>': case '>=': return compare(op, a, b)
        case '+':
          if (typeof a === 'string' || typeof b === 'string' || Array.isArray(a) || Array.isArray(b) || plain(a) || plain(b)) return display(a) + display(b)
          return numberOrNull(toNumber(a) + toNumber(b))
        case '-': return numberOrNull(toNumber(a) - toNumber(b))
        case '*': return numberOrNull(toNumber(a) * toNumber(b))
        case '/': return toNumber(b) === 0 ? null : numberOrNull(toNumber(a) / toNumber(b))
        case '%': return toNumber(b) === 0 ? null : numberOrNull(toNumber(a) % toNumber(b))
      }
      throw new ExpressionError(`there's no operator ${op}.`)
    }
  }
}

/**
 * Works out text with expressions: one expression alone gives its value as it is (a number, a
 * list); otherwise the text with each expression's value in it. With `escape` (HTML's), every
 * value goes in as text, escaped. Throws an ExpressionError when it doesn't read.
 */
export function evaluateText(text: string, names: NameReader, escape?: (text: string) => string): unknown {
  const template = read(text)
  if (template.whole && !escape) return evaluate((template.parts.find(p => 'node' in p) as { node: Node }).node, names)
  return template.parts.map(p => ('node' in p ? (escape ?? String)(display(evaluate(p.node, names))) : p.text)).join('')
}

/**
 * A bound property's value as its kind takes it: yes/no as set or not, a number or null, text,
 * a list of text (tags, dates), or the value as it is.
 */
export function asKind(kind: string, v: unknown): unknown {
  switch (kind) {
    case 'Boolean': return truthy(v)
    case 'Number': return v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? null : Number(v)
    case 'Text': case 'Markdown': case 'Icon': case 'Html': return display(v)
    case 'Date': case 'Time': case 'DateTime': return display(v) || null
    case 'Tags': case 'Dates': return v === null || v === undefined || v === '' ? [] : (Array.isArray(v) ? v : [v]).map(display)
    default: return v ?? null
  }
}

// ---- What a name's members are, for completion ----

/**
 * The completion at `caret` in `text`: when the caret is inside {{ }}, the path being typed (the
 * names before it, and the start of the last) and where that start begins.
 */
export function completionAt(text: string, caret: number): { path: string[]; partial: string; from: number } | null {
  const open = text.lastIndexOf('{{', caret)
  if (open < 0 || text.lastIndexOf('}}', caret - 1) > open) return null
  const before = text.slice(open + 2, caret)
  // Not inside a text literal.
  if ((before.match(/'/g)?.length ?? 0) % 2 || (before.match(/"/g)?.length ?? 0) % 2) return null
  const match = /((?:[\p{L}_$][\p{L}\p{N}_$]*\s*\.\s*)*)([\p{L}_$][\p{L}\p{N}_$]*)?$/u.exec(before)
  if (!match) return null
  const lead = before.slice(0, before.length - match[0].length)
  // A name after a dot that isn't part of a path (a call's result) isn't completed.
  if (/\.\s*$/.test(lead) || /[\])]\s*$/.test(lead) && match[1]) return null
  const path = (match[1] ?? '').split('.').map(s => s.trim()).filter(Boolean)
  const partial = match[2] ?? ''
  return { path, partial, from: caret - partial.length }
}

/**
 * The completion of a record() call at `caret` (Related-Records-Plan step 4): its model's name
 * inside its first quotes, its data source's inside its third value's, or a field after the
 * call's closing ) and a dot. Null elsewhere (completionAt then has the names).
 */
export function recordCompletionAt(text: string, caret: number):
  { kind: 'model' | 'source' | 'field'; model: string | null; source: string | null; partial: string; from: number } | null {
  const open = text.lastIndexOf('{{', caret)
  if (open < 0 || text.lastIndexOf('}}', caret - 1) > open) return null
  const before = text.slice(open + 2, caret)
  const model = /\brecord\(\s*'([^']*)$/.exec(before)
  if (model) return { kind: 'model', model: null, source: null, partial: model[1]!, from: caret - model[1]!.length }
  // The key may call or index ((…) and […] a level deep); its data source is the third value.
  const key = String.raw`(?:[^(),'\[\]]|'[^']*'|\([^()]*\)|\[[^\[\]]*\])*`
  const source = new RegExp(String.raw`\brecord\(\s*'([^']+)'\s*,${key},\s*'([^']*)$`).exec(before)
  if (source) return { kind: 'source', model: source[1]!, source: null, partial: source[2]!, from: caret - source[2]!.length }
  const field = new RegExp(String.raw`\brecord\(\s*'([^']+)'\s*,${key}(?:,\s*'([^']*)'\s*)?\)\s*\.\s*([\p{L}_$][\p{L}\p{N}_$]*)?$`, 'u').exec(before)
  if (field) return { kind: 'field', model: field[1]!, source: field[2] ?? null, partial: field[3] ?? '', from: caret - (field[3] ?? '').length }
  return null
}

/** The models record() reads in text with expressions, each once (its data source null for the Project Database); throws an ExpressionError when it doesn't read. */
export function recordsIn(text: string): { model: string; source: string | null }[] {
  const found = new Map<string, { model: string; source: string | null }>()
  const walk = (node: Node): void => {
    switch (node.kind) {
      case 'call':
        if (node.fn === 'record' && node.args[0]?.kind === 'literal') {
          const model = String(node.args[0].value)
          const source = node.args[2]?.kind === 'literal' ? String(node.args[2].value) : null
          found.set(`${source ?? ''}|${model}`, { model, source })
        }
        node.args.forEach(walk)
        break
      case 'member': walk(node.target); if (node.index) walk(node.index); break
      case 'unary': walk(node.operand); break
      case 'binary': walk(node.left); walk(node.right); break
      case 'conditional': walk(node.test); walk(node.then); walk(node.else); break
      case 'list': node.items.forEach(walk); break
    }
  }
  for (const part of read(text).parts) if ('node' in part) walk(part.node)
  return [...found.values()]
}

/** The names an expression reads (not the functions it calls), each once; throws an ExpressionError when it doesn't read. */
export function namesIn(text: string): string[] {
  const found = new Set<string>()
  const walk = (node: Node): void => {
    switch (node.kind) {
      case 'name': found.add(node.name); break
      case 'member': walk(node.target); if (node.index) walk(node.index); break
      case 'call': node.args.forEach(walk); break
      case 'unary': walk(node.operand); break
      case 'binary': walk(node.left); walk(node.right); break
      case 'conditional': walk(node.test); walk(node.then); walk(node.else); break
      case 'list': node.items.forEach(walk); break
    }
  }
  for (const part of read(text).parts) if ('node' in part) walk(part.node)
  return [...found]
}

/**
 * Text with expressions with the name `before` (a component, data item or variable) renamed to
 * `after`, where it's read as a name: not after a dot, not a function's, not in a text. Text that
 * doesn't read is left as it is.
 */
export function renameIn(text: string, before: string, after: string): string {
  if (!hasExpression(text)) return text
  const spots: number[] = []
  try {
    let at = 0
    for (;;) {
      const open = text.indexOf('{{', at)
      if (open < 0) break
      const { tokens, end } = tokenize(text, open + 2)
      tokens.forEach((t, i) => {
        const previous = tokens[i - 1]
        const next = tokens[i + 1]
        if (t.kind === 'name' && t.value.toLowerCase() === before.toLowerCase() && !(previous?.kind === 'op' && previous.value === '.')
          && !(next?.kind === 'op' && next.value === '(')) spots.push(t.at)
      })
      at = end
    }
  } catch {
    return text
  }
  let out = text
  for (const spot of spots.reverse()) out = out.slice(0, spot) + after + out.slice(spot + before.length)
  return out
}
