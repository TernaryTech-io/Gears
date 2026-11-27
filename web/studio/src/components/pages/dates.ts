// Dates in the {{ }} language (Page-Records-Plan step 1), as Expressions.cs has them on the server.
// A date alone is text, YYYY-MM-DD, and stays a date: its arithmetic is the calendar's, with no
// time zone. A moment is ISO 8601 (2026-11-27T15:30:00Z) and comes back in UTC; where a moment's
// day matters (startOf, endOf, daysBetween, formatDate, today) it's the browser's time zone here
// (the server uses its own: UTC, unless a query says otherwise). Anything else isn't a date: the
// functions give null (formatDate gives '').

type Civil = { y: number; m: number; d: number }
type Parsed = { kind: 'date'; civil: Civil } | { kind: 'moment'; at: Date }

const DATE = /^(\d{4})-(\d{2})-(\d{2})$/
const MOMENT = /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}/
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']

const pad = (n: number, width = 2) => String(n).padStart(width, '0')
const daysIn = (y: number, m: number) => new Date(Date.UTC(y, m, 0)).getUTCDate()
const civilText = (c: Civil) => `${pad(c.y, 4)}-${pad(c.m)}-${pad(c.d)}`
const momentText = (d: Date) => d.toISOString().replace(/\.\d{3}Z$/, 'Z')
const fromUtc = (d: Date): Civil => ({ y: d.getUTCFullYear(), m: d.getUTCMonth() + 1, d: d.getUTCDate() })
const local = (d: Date): Civil => ({ y: d.getFullYear(), m: d.getMonth() + 1, d: d.getDate() })
const utcOf = (c: Civil) => new Date(Date.UTC(c.y, c.m - 1, c.d))

function parse(v: unknown): Parsed | null {
  if (typeof v !== 'string') return null
  const t = v.trim()
  const date = DATE.exec(t)
  if (date) {
    const civil = { y: Number(date[1]), m: Number(date[2]), d: Number(date[3]) }
    return civil.m >= 1 && civil.m <= 12 && civil.d >= 1 && civil.d <= daysIn(civil.y, civil.m) ? { kind: 'date', civil } : null
  }
  if (!MOMENT.test(t)) return null
  // A moment without an offset is UTC, as the server reads it.
  const at = new Date(/(Z|[+-]\d{2}:?\d{2})$/i.test(t) ? t : `${t.replace(' ', 'T')}Z`)
  return Number.isNaN(at.getTime()) ? null : { kind: 'moment', at }
}

const whole = (n: unknown): number | null => {
  const x = typeof n === 'number' ? n : typeof n === 'string' && n.trim() !== '' ? Number(n) : NaN
  return Number.isFinite(x) ? Math.trunc(x) : null
}

/** Months added to a day, the day kept within the month (Jan 31 + 1 month is Feb 28 or 29). */
function plusMonths(c: Civil, months: number): Civil {
  const index = c.y * 12 + (c.m - 1) + months
  const y = Math.floor(index / 12)
  const m = index - y * 12 + 1
  return { y, m, d: Math.min(c.d, daysIn(y, m)) }
}

function add(v: unknown, amount: unknown, unit: 'days' | 'months'): string | null {
  const p = parse(v)
  const n = whole(amount)
  if (!p || n === null) return null
  if (p.kind === 'date')
    return civilText(unit === 'days' ? fromUtc(new Date(utcOf(p.civil).getTime() + n * 86_400_000)) : plusMonths(p.civil, n))
  if (unit === 'days') return momentText(new Date(p.at.getTime() + n * 86_400_000))
  const moved = plusMonths(fromUtc(p.at), n)
  const at = new Date(p.at)
  at.setUTCFullYear(moved.y, moved.m - 1, moved.d)
  return momentText(at)
}

type Unit = 'day' | 'week' | 'month' | 'year'
const asUnit = (u: unknown): Unit | null => (typeof u === 'string' && ['day', 'week', 'month', 'year'].includes(u.toLowerCase()) ? u.toLowerCase() as Unit : null)

/** The first day of the unit a day is in (weeks start on Monday). */
function first(c: Civil, unit: Unit): Civil {
  if (unit === 'day') return c
  if (unit === 'month') return { ...c, d: 1 }
  if (unit === 'year') return { y: c.y, m: 1, d: 1 }
  const day = utcOf(c)
  return fromUtc(new Date(day.getTime() - ((day.getUTCDay() + 6) % 7) * 86_400_000))
}
/** The first day of the next unit. */
function next(c: Civil, unit: Unit): Civil {
  const start = first(c, unit)
  if (unit === 'month') return plusMonths(start, 1)
  if (unit === 'year') return { y: start.y + 1, m: 1, d: 1 }
  return fromUtc(new Date(utcOf(start).getTime() + (unit === 'week' ? 7 : 1) * 86_400_000))
}
const localMidnight = (c: Civil) => new Date(c.y, c.m - 1, c.d)

function bound(v: unknown, u: unknown, end: boolean): string | null {
  const p = parse(v)
  const unit = asUnit(u)
  if (!p || !unit) return null
  if (p.kind === 'date') {
    if (!end) return civilText(first(p.civil, unit))
    return civilText(fromUtc(new Date(utcOf(next(p.civil, unit)).getTime() - 86_400_000)))
  }
  const day = local(p.at)
  return momentText(end ? new Date(localMidnight(next(day, unit)).getTime() - 1000) : localMidnight(first(day, unit)))
}

const civilOf = (p: Parsed) => (p.kind === 'date' ? p.civil : local(p.at))

/** The day today, where the page is: YYYY-MM-DD. */
export const today = (): string => civilText(local(new Date()))
/** This moment, in UTC: 2026-11-27T15:30:00Z. */
export const now = (): string => momentText(new Date())

/** The names dates add to every expression, read when nothing else has them. */
export const DATE_NAMES: Record<string, () => string> = { today, now }

export const DATE_FUNCTIONS = [
  {
    name: 'addDays', least: 2, most: 2, signature: 'addDays(date, days)', description: 'The date that many days later (or earlier, with a negative number): addDays(today, -30).',
    run: (v: unknown, n: unknown) => add(v, n, 'days')
  },
  {
    name: 'addMonths', least: 2, most: 2, signature: 'addMonths(date, months)', description: 'The date that many months later or earlier, kept within the month: addMonths(today, -3).',
    run: (v: unknown, n: unknown) => add(v, n, 'months')
  },
  {
    name: 'addYears', least: 2, most: 2, signature: 'addYears(date, years)', description: 'The date that many years later or earlier.',
    run: (v: unknown, n: unknown) => { const y = whole(n); return y === null ? null : add(v, y * 12, 'months') }
  },
  {
    name: 'startOf', least: 2, most: 2, signature: 'startOf(date, unit)', description: 'The first day of its day, week (from Monday), month or year: startOf(today, \'month\').',
    run: (v: unknown, unit: unknown) => bound(v, unit, false)
  },
  {
    name: 'endOf', least: 2, most: 2, signature: 'endOf(date, unit)', description: 'The last day of its day, week, month or year: endOf(today, \'month\').',
    run: (v: unknown, unit: unknown) => bound(v, unit, true)
  },
  {
    name: 'daysBetween', least: 2, most: 2, signature: 'daysBetween(from, to)', description: 'How many days from the first date to the second (negative when it\'s earlier).',
    run: (a: unknown, b: unknown) => {
      const x = parse(a)
      const y = parse(b)
      return x && y ? Math.round((utcOf(civilOf(y)).getTime() - utcOf(civilOf(x)).getTime()) / 86_400_000) : null
    }
  },
  {
    name: 'formatDate', least: 2, most: 2, signature: 'formatDate(date, pattern)', description: 'A date in a pattern: yyyy, MM, dd, MMM (Nov), MMMM, HH, hh, mm, ss, tt: formatDate(today, \'yyyy-MM-dd\').',
    run: (v: unknown, pattern: unknown) => {
      const p = parse(v)
      if (!p || typeof pattern !== 'string') return ''
      const c = civilOf(p)
      const h = p.kind === 'moment' ? p.at.getHours() : 0
      const mi = p.kind === 'moment' ? p.at.getMinutes() : 0
      const s = p.kind === 'moment' ? p.at.getSeconds() : 0
      const parts: Record<string, string> = {
        yyyy: pad(c.y, 4), yy: pad(c.y % 100), MMMM: MONTHS[c.m - 1]!, MMM: MONTHS[c.m - 1]!.slice(0, 3), MM: pad(c.m), M: String(c.m),
        dd: pad(c.d), d: String(c.d), HH: pad(h), H: String(h), hh: pad(h % 12 || 12), h: String(h % 12 || 12), mm: pad(mi), ss: pad(s), tt: h < 12 ? 'AM' : 'PM'
      }
      return pattern.replace(/yyyy|yy|MMMM|MMM|MM|M|dd|d|HH|H|hh|h|mm|ss|tt|'[^']*'/g, token => token.startsWith('\'') ? token.slice(1, -1) : parts[token]!)
    }
  }
]
