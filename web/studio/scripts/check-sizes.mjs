// The density rule (App-Design-Plan.md): the components an app draws take their spacing from the
// density's tokens (--t-space-1…6, --t-gap, --t-control-*, --t-cell-*, --t-item-*, Tabler's card
// variables), never a fixed size, so a density change moves all of it. This lists every padding,
// margin or gap given in px, rem or em in their styles, and every Tabler spacing class (p-3,
// gap-2, mb-1: fixed sizes) in their templates. A line that must keep one says why with
// `size-ok` in a comment. `npm run check:sizes`; it fails when it finds any.
import { readFileSync, readdirSync } from 'node:fs'
import { join, relative } from 'node:path'

const root = new URL('../src/components/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1')
// What the app draws (and the builder's canvas copies of it, until there's one renderer).
const files = [
  ...readdirSync(join(root, 'runtime/page')).filter(f => f.endsWith('.vue')).map(f => `runtime/page/${f}`),
  'pages/TableView.vue', 'pages/InputView.vue', 'pages/StepIndicator.vue', 'pages/TabStrip.vue', 'pages/LinkView.vue', 'pages/HtmlView.vue',
  'pages/IframeView.vue', 'pages/BuilderListView.vue', 'pages/BuilderContainer.vue', 'pages/look.css',
  'pages/media/GridView.vue', 'pages/media/PdfView.vue', 'pages/media/PresentationView.vue', 'pages/cards/CardView.vue', 'pages/charts/ChartView.vue'
]

const spacing = /\b(padding|margin|gap|row-gap|column-gap|inset)(-(top|bottom|left|right|block|inline)(-(start|end))?)?\s*:\s*([^;}"]*)/g
const literal = /(?<![\w-])-?\d*\.?\d+(px|rem|em)\b/
const utility = /(?<=["'\s])(p|m)[xytbse]?-[1-5]|(?<=["'\s])gap-[1-5](?=["'\s])/

const found = []
for (const file of files) {
  const text = readFileSync(join(root, file), 'utf8')
  const lines = text.split(/\r?\n/)
  const styleFrom = file.endsWith('.css') ? 0 : lines.findIndex(l => l.startsWith('<style'))
  const templateFrom = lines.findIndex(l => l.startsWith('<template'))
  lines.forEach((line, i) => {
    if (line.includes('size-ok')) return
    const inStyle = styleFrom >= 0 && i > styleFrom
    const inTemplate = templateFrom >= 0 && i > templateFrom && (styleFrom < 0 || i < styleFrom)
    if (inStyle)
      for (const m of line.matchAll(spacing))
        if (literal.test(m[6])) found.push(`${file}:${i + 1}  ${m[0].trim()}`)
    if (inTemplate) {
      const classes = [...line.matchAll(/class="([^"]*)"/g)].map(m => ` ${m[1]} `).join(' ')
      const hit = classes.match(utility)
      if (hit) found.push(`${file}:${i + 1}  class ${hit[0]}`)
    }
  })
}

if (found.length) {
  console.error(`Fixed spacing in what the app draws (use the density tokens, or say why with size-ok):\n${found.map(f => `  ${f}`).join('\n')}`)
  process.exit(1)
}
console.log(`No fixed spacing in ${files.length} files.`)
void relative
