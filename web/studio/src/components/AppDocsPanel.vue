<script setup lang="ts">
// App Builder › Documentation: how the App Builder's pages work, for whoever builds them. The
// guides (pages, placeholders, event handlers, scripts, transformers) are written here; everything
// that can be listed comes from where it's defined, so it can't drift: the expressions' functions
// and names (expressions.ts), what scripts can use (scriptReference.ts), and the component catalog
// (every action, and each component's state, events and methods). Sections have their own links
// (#placeholders, #scripts), which the Page Builder's script editors open in a new tab.
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import type { PanelListItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type ComponentCatalog, type ComponentType } from '../api'
import { FUNCTIONS, GLOBALS, MAX_LENGTH } from './pages/expressions'
import { SCRIPT_FUNCTIONS, SCRIPT_VALUES } from './pages/scriptReference'

const catalog = ref<ComponentCatalog | null>(null)
const error = ref('')
onMounted(async () => {
  try {
    catalog.value = await api.componentCatalog()
  } catch (e) {
    error.value = errorText(e, 'The component reference couldn\'t be read.')
  }
  await nextTick()
  const anchor = window.location.hash.slice(1)
  if (anchor) go(anchor)
})

const topics: PanelListItem[] = [
  { value: 'overview', label: 'How pages work', icon: 'layout-dashboard' },
  { value: 'placeholders', label: 'Placeholders {{ }}', icon: 'braces' },
  { value: 'names', label: 'Names placeholders read', icon: 'variable' },
  { value: 'functions', label: 'Functions', icon: 'math-function' },
  { value: 'handlers', label: 'Event handlers', icon: 'bolt' },
  { value: 'scripts', label: 'Scripts', icon: 'brand-javascript' },
  { value: 'transformers', label: 'Transformers', icon: 'transform' },
  { value: 'data-items', label: 'Data items', icon: 'database' },
  { value: 'components', label: 'Components', icon: 'components' }
]
const current = ref('overview')
const body = ref<HTMLElement>()

function go(anchor: string) {
  current.value = topics.some(t => t.value === anchor) ? anchor : anchor.startsWith('component-') ? 'components' : current.value
  history.replaceState(history.state, '', `#${anchor}`)
  document.getElementById(anchor)?.scrollIntoView({ block: 'start' })
}
// The topic being read follows the scroll.
function onScroll() {
  const top = body.value?.getBoundingClientRect().top ?? 0
  const passed = topics.filter(t => (document.getElementById(t.value)?.getBoundingClientRect().top ?? Infinity) - top < 80)
  if (passed.length) current.value = passed[passed.length - 1]!.value
}

// ---- Components ----
const search = ref('')
const types = computed(() => (catalog.value?.types ?? []).filter(t => t.placement !== 'Page'))
const shownTypes = computed(() => {
  const text = search.value.trim().toLowerCase()
  return types.value.filter(t => !text || `${t.label} ${t.type} ${t.group} ${t.description}`.toLowerCase().includes(text))
})
const exampleName = (t: ComponentType) => `${t.namePrefix}1`
const paramsOf = (params: { name: string }[]) => params.map(p => p.name).join(', ')
watch(search, () => { if (search.value) current.value = 'components' })

const handlerFunctions = SCRIPT_FUNCTIONS.filter(f => f.in.includes('handler'))
const transformerFunctions = SCRIPT_FUNCTIONS.filter(f => f.in.includes('transformer'))

const scriptExample = `// The selected order, then its customer's other orders.
const order = await gears.get('ordersTable.selectedRow')
if (!order) {
  gears.notify('Choose an order first', '', 'warning')
  return null
}
const orders = await gears.read('customerOrders', { take: 500 })
const total = orders.reduce((sum, o) => sum + (o.Total ?? 0), 0)
await gears.set('customerTotal', total)
await gears.call('ordersTable', 'refresh')
return total   // into "Result in", then Then runs`

const transformExample = `// A line total on each row, and only the open ones.
return rows
  .filter(row => row.Status !== 'Closed')
  .map(row => ({ ...row, LineTotal: row.Price * row.Quantity }))`
</script>

<template>
  <TSectionLayout title="Documentation">
    <template #panel>
      <TPanelList :model-value="current" heading="App Builder" :items="topics" @select="item => go(String(item.value))" />
    </template>

    <div ref="body" class="docs-body" @scroll.passive="onScroll">
      <article class="docs-article">
        <!-- ---- Overview ---- -->
        <section id="overview">
          <h2>How pages work</h2>
          <p>An app's pages are built in the <strong>Page Builder</strong> from components, each with a name of its own (<code>ordersTable</code>). A page has:</p>
          <ul>
            <li><strong>Components:</strong> what's shown: inputs, tables, charts, containers. Their properties are set in the inspector; most can be <em>bound</em>, set by a placeholder instead of a fixed value.</li>
            <li><strong>Data items:</strong> named data the components read: a model's rows, one record, or a saved query's rows. Each component filters and sorts what it reads its own way.</li>
            <li><strong>Variables:</strong> values the page keeps while it's open, set by event handlers and scripts.</li>
            <li><strong>Params:</strong> values the page's address carries (<code>?order=42</code>), read as <code>page.params</code>.</li>
            <li><strong>Event handlers:</strong> what happens when something does: a button's click, a table's row selected, a form saved.</li>
          </ul>
          <p><strong>Modules</strong> are pieces of a page made once and placed on many. A module's <em>inputs</em> are variables the page sets on each Module component; its <em>data inputs</em> are data items the page gives it (a Record of Customer, say), mapped to one of the page's own.</p>
          <p>Values flow one way: components show values (their own, a data item's, a variable's) through placeholders, and change them only through event handlers and scripts.</p>
        </section>

        <!-- ---- Placeholders ---- -->
        <section id="placeholders">
          <h2>Placeholders <code v-pre>{{ }}</code></h2>
          <p>A placeholder works a value out where a property, or a handler's value, needs one. They're written between double braces, in any bindable property (the inspector shows which) and in handlers' values (a notification's message, a Go to's values).</p>
          <TCodeBlock language="text" :copy="false" :code="'Hello {{ user.name }}\nOrders: {{ count(ordersTable.rows) }}\n{{ ordersTable.selectedRow.Total > 1000 ? \'Large order\' : \'Order\' }}'" class="mb-3" />
          <ul>
            <li><strong>One placeholder alone</strong> (<code v-pre>{{ ordersTable.selectedRow }}</code>) gives its value as it is: a number, yes or no, a list, a row. That's how a Hidden property takes yes or no, or a table's data a list.</li>
            <li><strong>With text around it</strong> (<code v-pre>Total: {{ total }}</code>), each value goes into the text: lists and rows as JSON, nothing as empty.</li>
          </ul>
          <h3>What a placeholder can hold</h3>
          <p>A placeholder is <strong>not JavaScript</strong>: it's a small language worked out by Gears, which reads only the page's values. Nothing in it can reach the browser (no window, no fetch, no functions of its own). It holds:</p>
          <TTable :rows="[
            { what: 'Names and their members', how: 'ordersTable.selectedRow.Total, page.params.order, ordersTable.rows[0]' },
            { what: 'Text, numbers, yes and no, nothing', how: '\'Open\', &quot;Open&quot;, 42, 3.5, true, false, null' },
            { what: 'Lists', how: '[1, 2, 3], [\'a\', \'b\']' },
            { what: 'Arithmetic', how: '+ - * / % (+ joins text when either side is text)' },
            { what: 'Comparisons', how: '== != === !== < <= > >=' },
            { what: 'And, or, otherwise', how: '&&  ||  ?? (the right side when the left is nothing)' },
            { what: 'Not, minus', how: '!done, -amount' },
            { what: 'Either or', how: 'condition ? this : that' },
            { what: 'Functions', how: 'format(total, 2), date(order.Placed) (below)' }
          ]" :columns="[{ key: 'what', label: 'What', width: '35%' }, { key: 'how', label: 'Written' }]" row-key="what" class="mb-3">
            <template #how-cell="{ row }"><code class="text-break">{{ row.how }}</code></template>
          </TTable>
          <ul>
            <li><strong>Missing values</strong> are nothing (<code>null</code>), not an error: <code v-pre>{{ ordersTable.selectedRow.Total }}</code> with no row selected is empty. Use <code>??</code> for a fallback.</li>
            <li><strong>Set or not:</strong> nothing, false, 0, empty text and empty lists count as not set (a Hidden property, <code>&amp;&amp;</code>, <code>? :</code>).</li>
            <li><strong>Limits:</strong> {{ MAX_LENGTH.toLocaleString() }} characters per value. The Page Builder checks placeholders as they're typed, and when the page is saved.</li>
            <li><strong>Renames follow:</strong> renaming a component or variable changes the placeholders that name it.</li>
          </ul>
        </section>

        <!-- ---- Names ---- -->
        <section id="names">
          <h2>Names placeholders read</h2>
          <p>A placeholder (and a script's <code>gears.get</code>) reads these by name. The Page Builder suggests them as you type.</p>
          <TTable :rows="[
            { name: 'componentName.state', what: 'A component\'s values: a table\'s selectedRow, an input\'s value, a form\'s values. Each component\'s are under Components.' },
            { name: 'dataItemName.state', what: 'A data item\'s: a Record item\'s record and found; loading and error; a Model or Query item\'s total (under Data items).' },
            { name: 'variableName', what: 'A page variable, or a module\'s input.' },
            { name: 'item, index', what: 'Inside a List or Grid view\'s card: its row (item.Name) and its place (from 0).' },
            ...Object.entries(GLOBALS).flatMap(([g, def]) => def.members.length
              ? def.members.map(m => ({ name: `${g}.${m.name}`, what: `${def.description} ${m.description}` }))
              : [{ name: g, what: def.description }])
          ]" :columns="[{ key: 'name', label: 'Name', width: '30%' }, { key: 'what', label: 'What it is' }]" row-key="name" class="mb-3">
            <template #name-cell="{ row }"><code>{{ row.name }}</code></template>
          </TTable>
          <ul>
            <li>Components' names ignore case; variables' are matched as written.</li>
            <li>A Module component's values include its components', by their names: <code>customerSummary1.ordersTable.selectedRow</code>.</li>
          </ul>
        </section>

        <!-- ---- Functions ---- -->
        <section id="functions">
          <h2>Functions</h2>
          <p>Placeholders can call these, and only these.</p>
          <TTable :rows="FUNCTIONS" :columns="[{ key: 'signature', label: 'Function', width: '35%' }, { key: 'description', label: 'What it gives' }]" row-key="name">
            <template #signature-cell="{ row }"><code>{{ row.signature }}</code></template>
          </TTable>
        </section>

        <!-- ---- Event handlers ---- -->
        <section id="handlers">
          <h2>Event handlers</h2>
          <p>A component's handlers run when one of its events happens (each component's events are under Components); the page's own run when it opens, and when the values in its address change. A handler does one action:</p>
          <TSkeleton v-if="!catalog && !error" :lines="4" />
          <TTable v-else :rows="catalog?.actions ?? []" :columns="[{ key: 'label', label: 'Action', width: '22%' }, { key: 'description', label: 'What it does' }]" row-key="name" class="mb-3" />
          <ul>
            <li><strong>Then</strong> and <strong>If it fails:</strong> handlers that run after the action works, or when it fails (a save refused, a script that throws, Confirm's Cancel). They chain: a save, then a refresh, then a notification.</li>
            <li><strong>Only when:</strong> a placeholder; the handler runs only when it's set (<code v-pre>{{ form1.valid }}</code>).</li>
            <li><strong>Debounce:</strong> an event's handler can wait for some milliseconds of quiet, then run once (for typing).</li>
            <li><strong>Values</strong> of a handler (a message, a Go to's values) can hold placeholders, worked out when it runs.</li>
          </ul>
        </section>

        <!-- ---- Scripts ---- -->
        <section id="scripts">
          <h2>Scripts</h2>
          <p>The <strong>Run script</strong> action runs JavaScript for what the other actions can't do: work something out from several rows, decide between steps, call several methods in turn. Its script is the body of an <code>async</code> function, so it can <code>await</code>, and <code>return</code> a value.</p>
          <TCodeBlock language="text" :code="scriptExample" title="An example" class="mb-3" />
          <h3>What a script can use</h3>
          <TTable :rows="handlerFunctions" :columns="[{ key: 'signature', label: 'Call', width: '34%' }, { key: 'description', label: 'What it does' }]" row-key="name" class="mb-2">
            <template #signature-cell="{ row }"><code class="text-break">{{ row.signature }}</code></template>
            <template #description-cell="{ row }">{{ row.description }}<div class="mt-1"><code class="small text-break">{{ row.example }}</code></div></template>
          </TTable>
          <p>And these values:</p>
          <TTable :rows="SCRIPT_VALUES.filter(v => v.in.includes('handler'))" :columns="[{ key: 'name', label: 'Value', width: '34%' }, { key: 'description', label: 'What it is' }]" row-key="name" class="mb-3">
            <template #name-cell="{ row }"><code>{{ row.name }}</code></template>
          </TTable>
          <h3>Its result</h3>
          <ul>
            <li>What it <strong>returns</strong> goes into the variable chosen in <strong>Result in</strong>, before its Then handlers run.</li>
            <li>An <strong>error</strong> (a <code>throw</code>, or a call the page refuses) runs its If it fails handlers, with the message shown in the Page Builder's Console.</li>
          </ul>
          <h3>Where it runs, and what it can't do</h3>
          <ul>
            <li><strong>In a sandbox,</strong> never in the page: a Worker in a hidden iframe with no origin. It has no access to the page's document, cookies, storage or the user's session, and can't make requests (no fetch).</li>
            <li><strong>Only through <code>gears</code>:</strong> everything it reads or changes goes through the calls above, and the page checks each one (a component's method must be one it has; a variable must exist).</li>
            <li><strong>Values are copied</strong> both ways: changing a row a script read doesn't change the page until it's set or saved.</li>
            <li><strong>A time limit:</strong> a script still running after the project's limit (5 seconds unless an Owner changes it, in Settings) is stopped, and fails.</li>
            <li><strong>Scripts can be turned off</strong> for a project (Settings). Run script handlers and transformers then don't run, and the Console says why.</li>
          </ul>
        </section>

        <!-- ---- Transformers ---- -->
        <section id="transformers">
          <h2>Transformers</h2>
          <p>A component's <strong>transformer</strong> (in its Data) reshapes the rows it gets: adds a worked-out field, filters, renames. It's a script given <code>rows</code> (what was read, each an object by field: a page of rows, a chart's groups, a card's totals), and it returns rows.</p>
          <TCodeBlock language="text" :code="transformExample" title="An example" class="mb-3" />
          <ul>
            <li>It runs while data loads, so it may only <strong>read</strong> values and log:</li>
          </ul>
          <TTable :rows="transformerFunctions" :columns="[{ key: 'signature', label: 'Call', width: '34%' }, { key: 'description', label: 'What it does' }]" row-key="name" class="mb-3">
            <template #signature-cell="{ row }"><code>{{ row.signature }}</code></template>
          </TTable>
          <ul>
            <li>It must return a list of objects. Its fields become the columns, typed as they were read, or by their values.</li>
            <li>The total (pages, a card's count) stays the data's: a transformer that drops rows doesn't change it.</li>
            <li>Filter choices, and a script's <code>gears.read</code>, get the rows as they are, without it.</li>
          </ul>
        </section>

        <!-- ---- Data items ---- -->
        <section id="data-items">
          <h2>Data items</h2>
          <p>{{ catalog?.dataItem.description ?? 'Data a page\'s components read.' }} It says what data the page works with, not how it's shown. There are three kinds:</p>
          <ul>
            <li><strong>Model:</strong> a model's rows, of the Project Database or an External Data Source. It can <em>include</em> has-one relations, so each row carries its related record (<code>row.Client.Name</code>).</li>
            <li><strong>Record:</strong> one record, found by its <em>Record id</em>, usually the page's address value (<code v-pre>{{ page.params.id }}</code>; adding one adds the address value). Read it as <code v-pre>{{ order.record.Total }}</code>, and <code>order.found</code> says whether there's one. A form takes a Record item.</li>
            <li><strong>Query:</strong> a shared saved query's rows, filtered and sorted as the query is.</li>
          </ul>
          <h3>Related items</h3>
          <p>A Record item's relations become <strong>child items</strong>, read through its record: a has-one is a Record item (the order's Customer), a has-many a Model item (the order's Lines). A child reads nothing while its parent has no record, and a child can have children of its own. A row added through a child Model item, in an Editable table, belongs to the parent: it gets the parent's key.</p>
          <h3>Filters, sort and transformers</h3>
          <p>A data item has none of its own. Each component reading it has its own filters, sort and transformer, in its Data: a filter's value can be fixed, another component's, or a placeholder's (<code v-pre>{{ addDays(today, -30) }}</code>), and When empty says what happens while it's empty.</p>
          <p>A <strong>container's filters</strong> are shared: each is on a model, and every component inside the container that reads a Model item of that model adds it to its own. A dashboard's date range is one filter on its container.</p>
          <h3>Refreshing</h3>
          <p>An item is read again when it's refreshed (the Refresh data action, or its <code>refresh()</code> method), and on its own every so many seconds when <strong>Refresh every</strong> is set (5 or more; under 30 costs the database). Refreshing an item refreshes its children. It waits while the browser tab is hidden, or while a form or Editable table on it has unsaved changes.</p>
          <p>Its values are read by its name, here <code>orders</code>.</p>
          <template v-if="catalog">
            <h3>Its values</h3>
            <TTable :rows="catalog.dataItem.state" :columns="[{ key: 'name', label: 'Name', width: '25%' }, { key: 'type', label: 'Type', width: '15%' }, { key: 'description', label: 'What it is' }]" row-key="name" class="mb-3">
              <template #name-cell="{ row }"><code>orders.{{ row.name }}</code></template>
            </TTable>
            <h3>Its events and methods</h3>
            <ul>
              <li v-for="e in catalog.dataItem.events" :key="e.name"><code>{{ e.name }}</code>: {{ e.description }}</li>
              <li v-for="m in catalog.dataItem.methods" :key="m.name"><code>{{ m.name }}()</code>: {{ m.description }}</li>
            </ul>
          </template>
        </section>

        <!-- ---- Components ---- -->
        <section id="components">
          <h2>Components</h2>
          <p>Each component's values (read in placeholders and with <code>gears.get</code>), events (for handlers) and methods (for Control component, and <code>gears.call</code>).</p>
          <TInput v-model="search" icon="search" placeholder="Search components" aria-label="Search components" class="mb-3" style="max-width: 24rem" />
          <TAlert v-if="error" color="error" :title="error" class="mb-0" />
          <TSkeleton v-else-if="!catalog" :lines="6" />
          <p v-else-if="!shownTypes.length" class="text-secondary">No component matches “{{ search }}”.</p>
          <TCard v-for="t in shownTypes" :id="`component-${t.type}`" :key="t.type" class="mb-3 docs-component">
            <template #header>
              <div class="d-flex align-items-center gap-2 min-w-0">
                <TIcon :name="t.icon" class="text-secondary" />
                <h3 class="card-title mb-0">{{ t.label }}</h3>
                <TBadge color="neutral" :label="t.group || t.placement" />
              </div>
            </template>
            <p class="text-secondary">{{ t.description }}</p>
            <div class="row g-3">
              <div class="col-xl-4">
                <h4 class="docs-small-heading">Values</h4>
                <p v-if="!t.state.length" class="small text-secondary mb-0">None.</p>
                <ul v-else class="list-unstyled small mb-0 vstack gap-1">
                  <li v-for="s in t.state" :key="s.name"><code>{{ exampleName(t) }}.{{ s.name }}</code> <span class="text-secondary">({{ s.type }})</span>: {{ s.description }}</li>
                </ul>
              </div>
              <div class="col-xl-4">
                <h4 class="docs-small-heading">Events</h4>
                <p v-if="!t.events.length" class="small text-secondary mb-0">None.</p>
                <ul v-else class="list-unstyled small mb-0 vstack gap-1">
                  <li v-for="e in t.events" :key="e.name"><code>{{ e.name }}</code>: {{ e.description }}</li>
                </ul>
              </div>
              <div class="col-xl-4">
                <h4 class="docs-small-heading">Methods</h4>
                <p v-if="!t.methods.length" class="small text-secondary mb-0">None.</p>
                <ul v-else class="list-unstyled small mb-0 vstack gap-1">
                  <li v-for="m in t.methods" :key="m.name"><code>{{ m.name }}({{ paramsOf(m.parameters) }})</code>: {{ m.description }}</li>
                </ul>
              </div>
            </div>
          </TCard>
        </section>
      </article>
    </div>
  </TSectionLayout>
</template>

<style scoped>
.docs-body { flex: 1 1 auto; min-height: 0; overflow-y: auto; }
.docs-article { max-width: 60rem; padding-bottom: 4rem; }
.docs-article section { scroll-margin-top: 0.5rem; margin-bottom: 2.5rem; }
.docs-article h2 { font-size: 1.25rem; font-weight: var(--tblr-font-weight-bold); margin-bottom: 0.75rem; }
.docs-article h3 { font-size: 1rem; font-weight: var(--tblr-font-weight-bold); margin: 1.25rem 0 0.5rem; }
.docs-small-heading { font-size: 0.75rem; font-weight: var(--tblr-font-weight-bold); text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary-color); }
.docs-component { scroll-margin-top: 0.5rem; }
/* Code shows each character as typed: a font's ligatures would draw != as ≠ and => as ⇒. */
.docs-article :deep(code), .docs-article :deep(.t-code-body) { font-variant-ligatures: none; font-feature-settings: 'liga' 0, 'calt' 0; }
</style>
