<script setup lang="ts">
// A List view or Grid view in the app: its data item's rows, each drawn by its template (a grid or a
// stack) with copies of the template's components that carry the row (item and index, in their
// expressions and handlers): one under another, or as cards in columns (1 on a phone).
// On the Page Builder's canvas, the first row is the template itself (the builder's surface, read
// with that row's values, or empty when there are no rows) and the others follow it, faded.
// - Narrowed by a search over the rows' text fields and the user's filters (a choice of each chosen
//   field's values), with the data's own filter, on the server; sorted by the user's choice.
// - A page at a time with a pager, or more on request (Load more), or as it's scrolled to the end.
// - The selected row shaded, and an empty state.
// It reports itemClick (with the row as item), load, error, pageChange and search; others read
// selectedItem, items, page and total, and call refresh, setPage, selectItem, clearSelection,
// setSearch and clearFilters.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { errorText, type FilterGroup, type PageDataResult } from '../../../api'
import { bindingKey, bindingOf, filterKey, filterOf, isBound, labelOf, loadPage, sortOf, useDataScope, type ShownColumn } from '../../pages/pageData'
import { combine, searchGroup } from '../../pages/tableTools'
import { containerLook, stackLook } from '../../pages/look'
import { choicesOf, choiceGroup, fieldsOf, rowItems, withRow, type Choice } from '../../pages/rows'
import { slotsOf } from '../../pages/slots'
import { usePageRuntime } from './pageRuntime'
import { useDesign } from './design'
import PageGrid from './PageGrid.vue'
import PageStack from './PageStack.vue'
import type { PageComponent } from '../../../api'

const props = defineProps<{ component: PageComponent; height: string }>()
const runtime = usePageRuntime()
const design = useDesign()
const prop = (key: string) => runtime.prop(props.component, key)
const look = computed(() => containerLook(prop))
const stack = computed(() => stackLook(prop))
const expands = computed(() => prop('height') !== 'fixed')
const grid = computed(() => props.component.type === 'gridView')

// ---- Its rows ----
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(prop('data'), scope, runtime.valueOfName))
const filter = computed(() => filterOf(binding.value, runtime.valueOfName))
// On the canvas, the same first page (at most 100 rows: All shows the first 100).
const pageSize = computed(() => (design ? Math.min(binding.value.pageSize || 100, 100) : binding.value.pageSize || 1000))
const paging = computed(() => (binding.value.pageSize > 0 ? String(prop('paging') ?? 'pages') : 'pages'))
const appending = computed(() => paging.value !== 'pages')
const page = ref(1)
const result = ref<PageDataResult | null>(null)
/** The rows shown: a page's, or (Load more, as it scrolls) every page's so far. */
const rows = ref<unknown[][]>([])
const loading = ref(false)
const error = ref('')
/** The selected row's place; null for none. */
const selected = ref<number | null>(null)

// The search: typed, then sent after a pause, over the text fields of the rows read so far.
const search = ref('')
const searched = ref('')
let searchTimer: ReturnType<typeof setTimeout> | undefined
watch(search, text => {
  clearTimeout(searchTimer)
  searchTimer = setTimeout(() => { searched.value = text.trim() }, 300)
})
const columns = ref<ShownColumn[]>([])
const searchFilter = computed(() => searchGroup(searched.value, columns.value))

// The user's filters: each chosen field's values (worked out by the server), one chosen or none.
const filterFields = computed(() => fieldsOf(prop('filterFields')))
const chosen = ref<Record<string, Choice | null>>({})
const choices = ref<Record<string, Choice[]>>({})
const userFilter = computed<FilterGroup | null>(() => combine(...filterFields.value.map(f => choiceGroup(f, chosen.value[f] ?? null))))
async function loadChoices() {
  if (!filterFields.value.length || !isBound(binding.value) || binding.value.query) return
  const all: Record<string, Choice[]> = {}
  await Promise.all(filterFields.value.map(async field => {
    try {
      all[field] = await choicesOf(runtime.data.projectId, runtime.data.environment, binding.value, filter.value, field)
    } catch {
      all[field] = []
    }
  }))
  choices.value = all
}
function choose(field: string, key: string | number | null | undefined) {
  chosen.value = { ...chosen.value, [field]: key == null || key === '' ? null : (choices.value[field] ?? []).find(c => c.key === String(key)) ?? null }
}
const filterItems = (field: string) => (choices.value[field] ?? []).map(c => ({ label: c.label, value: c.key }))

// The user's sort: a chosen field, either way; none is the data's own order.
const sortFields = computed(() => fieldsOf(prop('sortFields')))
const sortChoice = ref<string | null>(null)
const sortItems = computed(() => sortFields.value.flatMap(f => [
  { label: `${labelOf(f)} ↑`, value: `${f}:asc` }, { label: `${labelOf(f)} ↓`, value: `${f}:desc` }
]))
const userSort = computed(() => {
  const [field, way] = (sortChoice.value ?? '').split(':')
  return field ? { field, descending: way === 'desc' } : null
})

let asked = 0
/** Loads a page (`append`: after those shown), or every page up to `page` (`upTo`). */
async function load(how: 'page' | 'append' | 'upTo' = 'page') {
  if (!isBound(binding.value)) {
    result.value = null
    rows.value = []
    error.value = ''
    return
  }
  const at = ++asked
  loading.value = true
  const done = scope.reading([binding.value], props.component.id)
  let failed: string | undefined
  try {
    const skip = how === 'upTo' ? 0 : (page.value - 1) * pageSize.value
    const take = how === 'upTo' ? page.value * pageSize.value : pageSize.value
    const next = await loadPage(runtime.data.projectId, runtime.data.environment, binding.value, combine(filter.value, searchFilter.value, userFilter.value),
      sortOf(binding.value, userSort.value), skip, take)
    if (at !== asked) return
    result.value = next
    rows.value = how === 'append' ? [...rows.value, ...next.rows] : next.rows
    columns.value = next.columns.map(c => ({ field: c.name, label: labelOf(c.name), type: c.type ?? null, missing: false, settings: { field: c.name } }))
    error.value = ''
    if (how !== 'append' && selected.value !== null && selected.value >= rows.value.length) selected.value = null
    void runtime.fire(props.component, 'load')
  } catch (e) {
    failed = errorText(e, 'The rows could not be loaded.')
    if (at !== asked) return
    error.value = failed
    void runtime.fire(props.component, 'error')
  } finally {
    if (at === asked) loading.value = false
    done(failed)
  }
}
// Back to the first page (loading once), without reporting a page change.
let resetting = false
function fromFirst() {
  selected.value = null
  if (page.value === 1) return void load()
  resetting = true
  page.value = 1
}
let filterTimer: ReturnType<typeof setTimeout> | undefined
watch(() => bindingKey(binding.value), () => { fromFirst(); void loadChoices() }, { immediate: true })
watch(() => filterKey(filter.value, binding.value), () => {
  clearTimeout(filterTimer)
  filterTimer = setTimeout(() => { fromFirst(); void loadChoices() }, 300)
})
watch(() => JSON.stringify(filterFields.value), loadChoices)
watch(() => JSON.stringify([searched.value, userFilter.value]), () => {
  fromFirst()
  void runtime.fire(props.component, 'search')
})
watch(userSort, fromFirst)
// A page: shown on its own, or (Load more, as it scrolls) after the others.
let jumping = false
watch(page, (now, before) => {
  if (!appending.value) selected.value = null
  void load(resetting || !appending.value ? 'page' : jumping || now < before ? 'upTo' : 'append')
  jumping = false
  if (resetting) resetting = false
  else void runtime.fire(props.component, 'pageChange')
})
watch(() => binding.value.version, (now, before) => { if (before !== undefined && now !== before) void load(appending.value ? 'upTo' : 'page') })
onBeforeUnmount(() => { clearTimeout(filterTimer); clearTimeout(searchTimer) })

const items = computed(() => rowItems(result.value ? { ...result.value, rows: rows.value } : null))
const total = computed(() => result.value?.total ?? items.value.length)
const paged = computed(() => paging.value === 'pages' && binding.value.pageSize > 0 && total.value > binding.value.pageSize)
const more = computed(() => appending.value && items.value.length < total.value)
function loadMore() {
  if (more.value && !loading.value) page.value++
}

// As it scrolls: more when the end comes into view.
const body = ref<HTMLElement>()
const end = ref<HTMLElement>()
let observer: IntersectionObserver | null = null
onMounted(() => {
  observer = new IntersectionObserver(entries => {
    if (paging.value === 'scroll' && entries.some(e => e.isIntersecting)) loadMore()
  }, { root: expands.value ? null : body.value ?? null, rootMargin: '0px 0px 120px 0px' })
  watch(end, (now, before) => {
    if (before) observer?.unobserve(before)
    if (now) observer?.observe(now)
  }, { immediate: true })
})
onBeforeUnmount(() => observer?.disconnect())

// ---- The template, repeated ----
const slot = computed(() => slotsOf(runtime.types.get(props.component.type), prop)[0])
const template = computed(() => props.component.slots?.[slot.value?.name ?? 'body'] ?? [])
const repetitions = computed(() => {
  const all = items.value.map((item, index) => ({ key: index, item, index, list: template.value.map(c => withRow(c, { item, index })) }))
  // On the canvas the first is the template, even with no rows.
  return design && !all.length ? [{ key: 0, item: null, index: 0, list: template.value }] : all
})
// The canvas's template expressions read its first rows.
if (design) {
  watch(items, list => design.rows(props.component.id, list), { immediate: true })
  onBeforeUnmount(() => design.rows(props.component.id, []))
}

// ---- Selection and clicks ----
const selectable = computed(() => prop('selectable') !== false)
function select(index: number | null) {
  selected.value = index !== null && index >= 0 && index < items.value.length ? index : null
}
function click(event: MouseEvent, index: number) {
  if (selectable.value) select(index)
  // A button or link in the row does its own thing; the row's click is the rest of it.
  if (event.target instanceof Element && event.target.closest('button, a, input, select, [role="button"]')) return
  void runtime.fire(withRow(props.component, { item: items.value[index] ?? null, index }), 'itemClick')
}

// What others read, and what they call.
watch(() => [selected.value, items.value, page.value, total.value] as const, () => {
  runtime.tableState[props.component.id] = {
    selectedItem: selected.value === null ? null : items.value[selected.value] ?? null, items: items.value, page: page.value, total: total.value
  }
}, { immediate: true })
const none = () => undefined
function clearFilters() {
  search.value = ''
  searched.value = ''
  chosen.value = {}
}
runtime.registerTable(props.component, {
  refresh: () => void load(appending.value ? 'upTo' : 'page'),
  setPage: n => {
    jumping = true
    page.value = Math.max(1, Math.floor(n) || 1)
  },
  selectRow: i => select(i === '' ? null : Number(i)),
  clearSelection: () => select(null), setSearch: text => { search.value = text; searched.value = text.trim() }, clearFilters,
  setSort: none, setFilter: none, clearFilter: none, download: none, save: none, discard: none, addRow: none
})
onBeforeUnmount(() => runtime.registerTable(props.component, null))

const separator = computed(() => String(prop('separator') ?? 'divider'))
const rowPadding = computed(() => String(prop('rowPadding') ?? 'normal'))
const cardsStyle = computed(() => {
  const columns = String(prop('columns') ?? '3')
  const gap = ({ small: 'var(--t-space-2)', large: 'var(--t-space-6)' } as Record<string, string>)[String(prop('cardGap'))] ?? 'var(--t-space-4)'
  return {
    '--cards': columns === 'auto' ? `repeat(auto-fill, minmax(min(${Number(prop('cardWidth') ?? 240)}px, 100%), 1fr))` : `repeat(${Number(columns) || 3}, minmax(0, 1fr))`,
    '--card-gap': gap
  }
})
const toolbar = computed(() => prop('searchable') === true || filterFields.value.length > 0 || sortFields.value.length > 0)
const style = computed(() => [look.value.style, expands.value ? { minHeight: props.height } : { height: props.height }])
</script>

<template>
  <section :class="['card mb-0 rt-list', { expands }]" :style="style">
    <div v-if="prop('showHeader') !== false" class="card-header">
      <h3 class="card-title">{{ prop('title') }}</h3>
    </div>
    <div v-if="toolbar" class="rt-list-tools">
      <TInput v-if="prop('searchable') === true" v-model="search" icon="search" size="sm" class="rt-list-search"
        :placeholder="String(prop('searchPlaceholder') ?? '') || 'Search…'" :aria-label="`Search ${component.name}`" />
      <TSelect v-for="f in filterFields" :key="f" :model-value="chosen[f]?.key ?? null" :items="filterItems(f)" size="sm" class="rt-list-choice"
        :placeholder="`${labelOf(f)}: all`" :aria-label="`Filter by ${labelOf(f)}`" @update:model-value="v => choose(f, v)" />
      <TSelect v-if="sortFields.length" v-model="sortChoice" :items="sortItems" size="sm" class="rt-list-choice ms-auto" placeholder="Sort"
        :aria-label="`Sort ${component.name}`" />
      <TButton v-if="sortChoice" size="sm" variant="ghost" color="neutral" icon="x" square aria-label="The data's own order" @click="sortChoice = null" />
    </div>
    <div ref="body" class="rt-list-body" :aria-busy="loading">
      <div v-if="error" class="rt-list-note text-danger small">{{ error }}</div>
      <div v-else-if="!items.length && !design" class="rt-list-note text-center text-secondary small">{{ loading ? 'Loading…' : prop('emptyText') }}</div>
      <div v-else-if="grid" class="rt-cards" :style="cardsStyle" role="list">
        <div v-for="r in repetitions" :key="r.key" role="listitem" :aria-selected="selectable ? selected === r.index : undefined"
          :class="['rt-card', `pad-${rowPadding}`, { bordered: prop('cardBorder') !== false, selected: selected === r.index, clickable: selectable, repeat: design && r.index > 0 }]"
          @click="click($event, r.index)">
          <template v-if="design?.editable && r.index === 0 && slot">
            <span class="rt-template-tag">Template</span>
            <component :is="design.Stack" v-if="slot.layout === 'Stack'" :owner="component.id" :slot-name="slot.name" :list="template" :stack-style="stack.style" :row="stack.row" />
            <component :is="design.Grid" v-else :owner="component.id" :slot-name="slot.name" :list="template" :fill="template.length > 0" :min-rows="6" />
          </template>
          <PageStack v-else-if="slot?.layout === 'Stack'" :list="r.list" :stack-style="stack.style" :row="stack.row" />
          <PageGrid v-else :list="r.list" />
        </div>
      </div>
      <div v-else :class="['rt-list-rows', `sep-${separator}`]" role="list">
        <div v-for="r in repetitions" :key="r.key" role="listitem" :aria-selected="selectable ? selected === r.index : undefined"
          :class="['rt-list-row', `pad-${rowPadding}`, { selected: selected === r.index, clickable: selectable, repeat: design && r.index > 0 }]" @click="click($event, r.index)">
          <template v-if="design?.editable && r.index === 0 && slot">
            <span class="rt-template-tag">Template</span>
            <component :is="design.Stack" v-if="slot.layout === 'Stack'" :owner="component.id" :slot-name="slot.name" :list="template" :stack-style="stack.style" :row="stack.row" />
            <component :is="design.Grid" v-else :owner="component.id" :slot-name="slot.name" :list="template" :fill="template.length > 0" :min-rows="6" />
          </template>
          <PageStack v-else-if="slot?.layout === 'Stack'" :list="r.list" :stack-style="stack.style" :row="stack.row" />
          <PageGrid v-else :list="r.list" />
        </div>
      </div>
      <div v-if="more && paging === 'more'" class="rt-list-more text-center">
        <TButton variant="outline" color="neutral" size="sm" :loading="loading" :label="`Load more (${items.length} of ${total})`" @click="loadMore" />
      </div>
      <div v-if="more && paging === 'scroll'" ref="end" class="rt-list-more text-center small text-secondary">{{ loading ? 'Loading…' : '' }}</div>
    </div>
    <div v-if="paged" class="card-footer rt-list-footer d-flex justify-content-end">
      <TPagination v-model:page="page" :total="total" :items-per-page="binding.pageSize" size="sm" />
    </div>
  </section>
</template>

<style scoped>
.rt-list { display: flex; flex-direction: column; }
.rt-list-tools { display: flex; flex-wrap: wrap; gap: var(--t-space-2); align-items: center; padding: var(--t-space-2) var(--tblr-card-spacer-x); border-bottom: 1px solid var(--tblr-border-color); }
.rt-list-search { flex: 1 1 12rem; }
.rt-list-choice { flex: 0 1 11rem; min-width: 8rem; }
.rt-list-body { flex: 1; min-height: 0; overflow-x: hidden; overflow-y: auto; }
.rt-list.expands .rt-list-body { overflow: visible; }
.rt-list-rows.sep-divider > .rt-list-row + .rt-list-row { border-top: 1px solid var(--tblr-border-color); }
.rt-list-rows.sep-gap { display: flex; flex-direction: column; gap: var(--t-space-2); padding: var(--t-space-2) 0; }
.pad-normal { padding: var(--t-item-padding-y) var(--t-item-padding-x); }
.pad-small { padding: var(--t-item-sm-padding-y) var(--t-item-sm-padding-x); }
.rt-list-note { padding: var(--t-space-4); }
.rt-list-more { padding: var(--t-space-2); }
.rt-list-footer { padding-block: var(--t-space-2); }
.clickable { cursor: pointer; }
/* On the canvas: the template's tag, and the rows that repeat it, faded. */
.rt-list-row, .rt-card { position: relative; }
.rt-template-tag { position: absolute; top: 0; right: var(--t-space-1); z-index: 4; font-size: 0.6875rem; color: var(--tblr-primary); pointer-events: none; }
.repeat { opacity: 0.55; }
.rt-list-row.clickable:hover { background: var(--tblr-bg-surface-secondary); }
.rt-cards { display: grid; grid-template-columns: var(--cards); gap: var(--card-gap); padding: var(--card-gap); }
.rt-card { min-width: 0; border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface); }
.rt-card.bordered { border: 1px solid var(--tblr-border-color); }
.rt-card.clickable:hover { border-color: var(--tblr-primary); }
.rt-list-row.selected, .rt-list-row.selected:hover, .rt-card.selected { background: color-mix(in srgb, var(--tblr-primary) 10%, var(--tblr-bg-surface)); }
.rt-card.selected { border-color: var(--tblr-primary); }
@container page (max-width: 767.98px) {
  .rt-cards { grid-template-columns: minmax(0, 1fr); }
}
</style>
