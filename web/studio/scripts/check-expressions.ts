// The {{ }} expressions' shared cases (tests/Ternary.Gears.Pipelines.Tests/ExpressionCases.json),
// run against the Studio's expressions.ts, as ExpressionTests runs them against the server's
// Expressions.cs: both must give each case's result, or an error with its text.
// npm run test:expressions
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { ExpressionError, evaluateText, recordsIn, type NameReader } from '../src/components/pages/expressions.ts'

const file = fileURLToPath(new URL('../../../tests/Ternary.Gears.Pipelines.Tests/ExpressionCases.json', import.meta.url))
const { names, records, cases } = JSON.parse(readFileSync(file, 'utf8')) as {
  names: Record<string, unknown>
  records: Record<string, Record<string, unknown>>
  cases: { expression: string; result?: unknown; error?: string }[]
}
const read: NameReader = (name: string) => names[name] ?? Object.entries(names).find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1]
// record('Model', key, 'Source'?): the cases' records, by Source/Model then key.
read.records = (model, key, source) => records[source === null ? model : `${source}/${model}`]?.[key] ?? null

let failed = 0
for (const c of cases) {
  try {
    const result = evaluateText(c.expression, read)
    if (c.error !== undefined) {
      failed++
      console.log(`FAIL ${c.expression}: expected an error with "${c.error}", got ${JSON.stringify(result)}`)
    } else if (JSON.stringify(result ?? null) !== JSON.stringify(c.result ?? null)) {
      failed++
      console.log(`FAIL ${c.expression}: expected ${JSON.stringify(c.result)}, got ${JSON.stringify(result)}`)
    }
  } catch (e) {
    if (!(e instanceof ExpressionError) || c.error === undefined || !e.message.includes(c.error)) {
      failed++
      console.log(`FAIL ${c.expression}: ${e instanceof Error ? e.message : String(e)}`)
    }
  }
}
console.log(`${cases.length - failed} of ${cases.length} cases pass.`)

// The models a page's record() calls name, for the page-data route to allow (Related-Records-Plan step 4).
const named = JSON.stringify(recordsIn("{{ record('Client', id).Name }} and {{ record('Contact', record('Client', id).ContactId, 'CRM') }} {{ record('Client', 2) }}"))
if (named !== JSON.stringify([{ model: 'Client', source: null }, { model: 'Contact', source: 'CRM' }])) {
  failed++
  console.log(`FAIL recordsIn: got ${named}`)
}

// The Studio's own, which depend on where it runs (Page-Records-Plan step 1): today is this
// machine's day, now this moment in UTC, and a moment's day is this machine's.
const pad = (n: number) => String(n).padStart(2, '0')
const here = new Date()
const local = `${here.getFullYear()}-${pad(here.getMonth() + 1)}-${pad(here.getDate())}`
const own: [string, (v: unknown) => boolean][] = [
  ['{{ today }}', v => v === local],
  ['{{ now }}', v => typeof v === 'string' && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/.test(v) && Math.abs(Date.parse(v) - Date.now()) < 5000],
  ['{{ startOf(now, \'day\') }}', v => v === new Date(here.getFullYear(), here.getMonth(), here.getDate()).toISOString().replace(/\.\d{3}Z$/, 'Z')],
  ['{{ endOf(now, \'day\') }}', v => v === new Date(here.getFullYear(), here.getMonth(), here.getDate(), 23, 59, 59).toISOString().replace(/\.\d{3}Z$/, 'Z')],
  ['{{ daysBetween(today, addDays(now, 1)) }}', v => v === 1],
  ['{{ formatDate(now, \'yyyy-MM-dd\') }}', v => v === local],
  // A name the page has wins over the date's.
  ['{{ today }}', v => v === 'mine']
]
let ownFailed = 0
own.forEach(([expression, ok], i) => {
  const result = evaluateText(expression, name => (i === own.length - 1 && name === 'today' ? 'mine' : undefined))
  if (!ok(result)) {
    ownFailed++
    console.log(`FAIL (own) ${expression}: got ${JSON.stringify(result)}`)
  }
})
console.log(`${own.length - ownFailed} of ${own.length} of the Studio's own date cases pass.`)
process.exit(failed || ownFailed ? 1 : 0)
