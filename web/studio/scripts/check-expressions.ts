// The {{ }} expressions' shared cases (tests/Ternary.Gears.Pipelines.Tests/ExpressionCases.json),
// run against the Studio's expressions.ts, as ExpressionTests runs them against the server's
// Expressions.cs: both must give each case's result, or an error with its text.
// npm run test:expressions
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { ExpressionError, evaluateText } from '../src/components/pages/expressions.ts'

const file = fileURLToPath(new URL('../../../tests/Ternary.Gears.Pipelines.Tests/ExpressionCases.json', import.meta.url))
const { names, cases } = JSON.parse(readFileSync(file, 'utf8')) as {
  names: Record<string, unknown>
  cases: { expression: string; result?: unknown; error?: string }[]
}
const read = (name: string) => names[name] ?? Object.entries(names).find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1]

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
process.exit(failed ? 1 : 0)
