<script setup lang="ts">
// A List view or Grid view in the builder: its header, search, filters and sort as the app shows
// them, its template (a grid or a stack to drop components into) showing the first row's values,
// and the next rows after it, faded, so the spacing shows: below it, or beside it as cards.
// Its pager, Load more or scrolling shows as a note. The first rows of its data item (from Development) are loaded here
// and kept in the builder (rowPreviews), where the template's expressions read item and index.
import { computed, onBeforeUnmount, watch } from 'vue'
import type { PageComponent } from '../../api'
import { useBuilder } from './builder'
import { containerLook, stackLook } from './look'
import { bindingKey, bindingOf, filterOf, isBound, loadPage, sortOf, useDataScope, usePageData } from './pageData'
import { fieldsOf, rowItems, withRow } from './rows'
import { labelOf } from './pageData'
import ComponentView from './ComponentView.vue'
import GridSurface from './GridSurface.vue'
import StackSurface from './StackSurface.vue'

const props = defineProps<{ component: PageComponent }>()
const builder = useBuilder()
const data = usePageData()
const prop = (key: string) => builder.shown(props.component, key)
const look = computed(() => containerLook(prop))
const stack = computed(() => stackLook(prop))
const slot = computed(() => builder.activeSlot(props.component))
const template = computed(() => (slot.value ? props.component.slots?.[slot.value.name] ?? [] : []))
const stacked = computed(() => slot.value?.layout === 'Stack')

// ---- Its first rows ----
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(prop('data'), scope))
let asked = 0
async function load() {
  const at = ++asked
  if (!data || !isBound(binding.value)) {
    delete builder.rowPreviews[props.component.id]
    return
  }
  try {
    const result = await loadPage(data.projectId, 'development', binding.value, filterOf(binding.value, () => undefined), sortOf(binding.value, null), 0, 4)
    if (at === asked) builder.rowPreviews[props.component.id] = rowItems(result)
  } catch {
    if (at === asked) builder.rowPreviews[props.component.id] = []
  }
}
watch(() => bindingKey(binding.value), load, { immediate: true })
onBeforeUnmount(() => { delete builder.rowPreviews[props.component.id] })
const rows = computed(() => builder.rowPreviews[props.component.id] ?? [])
// The rows after the first, faded below the template.
const more = computed(() => rows.value.slice(1, 3).map((item, i) => ({ index: i + 1, list: template.value.map(c => withRow(c, { item, index: i + 1 })) })))

// A faded repetition is laid out as the template is: on its grid, or in its stack.
const rowHeight = builder.catalog.rowHeight
const bottom = computed(() => Math.max(1, ...template.value.map(c => (c.layout ? c.layout.y + c.layout.h : 0))))
const place = (c: PageComponent) => (c.layout
  ? { gridColumn: `${c.layout.x + 1} / span ${c.layout.w}`, gridRow: `${c.layout.y + 1} / span ${c.layout.h}` }
  : {})
const separator = computed(() => String(prop('separator') ?? 'divider'))
const grid = computed(() => props.component.type === 'gridView')
const filterFields = computed(() => fieldsOf(prop('filterFields')))
const sortFields = computed(() => fieldsOf(prop('sortFields')))
const toolbar = computed(() => prop('searchable') === true || filterFields.value.length > 0 || sortFields.value.length > 0)
const columns = computed(() => {
  const c = String(prop('columns') ?? '3')
  return c === 'auto' ? `repeat(auto-fill, minmax(min(${Number(prop('cardWidth') ?? 240)}px, 100%), 1fr))` : `repeat(${Number(c) || 3}, minmax(0, 1fr))`
})
const pagingNote = computed(() => ({ more: 'Load more', scroll: 'More as it scrolls' } as Record<string, string>)[String(prop('paging') ?? 'pages')] ?? 'Pages')
</script>

<template>
  <div class="page-container card mb-0 builder-list" :style="look.style">
    <div v-if="prop('showHeader') !== false" class="card-header py-2">
      <h3 class="card-title text-truncate">{{ prop('title') }}</h3>
    </div>
    <div v-if="toolbar" class="builder-list-search pe-none">
      <TInput v-if="prop('searchable') === true" icon="search" size="sm" :placeholder="String(prop('searchPlaceholder') ?? '') || 'Search…'" readonly tabindex="-1"
        class="flex-fill" />
      <span v-for="f in filterFields" :key="f" class="builder-list-chip">{{ labelOf(f) }}: all <TIcon name="chevron-down" /></span>
      <span v-if="sortFields.length" class="builder-list-chip ms-auto">Sort <TIcon name="chevron-down" /></span>
    </div>
    <div :class="['builder-list-body', { cards: grid }]" :style="grid ? { gridTemplateColumns: columns } : undefined">
      <div :class="['builder-list-template', { card: grid }]">
        <span class="builder-list-tag">Template · {{ rows.length ? 'row 1' : isBound(binding) ? 'no rows yet' : 'choose its data' }}</span>
        <StackSurface v-if="stacked && slot" :owner="component.id" :slot-name="slot.name" :list="template" :stack-style="stack.style" :row="stack.row" />
        <GridSurface v-else-if="slot" :owner="component.id" :slot-name="slot.name" :list="template" :min-rows="Math.max(8, bottom)" />
      </div>
      <div v-for="r in more" :key="r.index" :class="['builder-list-more', grid ? 'card-more' : `sep-${separator}`]" aria-hidden="true">
        <div v-if="stacked" class="d-flex flex-column gap-2">
          <ComponentView v-for="c in r.list" :key="c.id" :component="c" />
        </div>
        <div v-else class="builder-list-grid" :style="{ gridTemplateRows: `repeat(${bottom}, minmax(${rowHeight}px, auto))` }">
          <div v-for="c in r.list" :key="c.id" :style="place(c)" class="builder-list-cell"><ComponentView :component="c" /></div>
        </div>
      </div>
    </div>
    <div class="builder-list-paging">{{ pagingNote }}</div>
  </div>
</template>

<style scoped>
.builder-list { height: 100%; display: flex; flex-direction: column; overflow: hidden; }
.builder-list-search { display: flex; flex-wrap: wrap; gap: 0.4rem; align-items: center; padding: 0.4rem 0.5rem; border-bottom: 1px solid var(--tblr-border-color); }
.builder-list-chip {
  display: inline-flex; align-items: center; gap: 0.25rem; padding: 0.15rem 0.5rem; font-size: 0.75rem; color: var(--tblr-secondary);
  border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius);
}
.builder-list-body.cards { display: grid; gap: 0.75rem; align-content: start; }
.builder-list-template.card { margin: 0; }
.card-more { padding: 0.25rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.builder-list-paging { padding: 0.2rem 0.5rem; font-size: 0.6875rem; color: var(--tblr-secondary); border-top: 1px solid var(--tblr-border-color); text-align: end; }
.builder-list-body { flex: 1; min-height: 0; overflow: auto; padding: 0.5rem; }
.builder-list-template { position: relative; border: 1px dashed var(--tblr-primary); border-radius: var(--tblr-border-radius); padding: 1.25rem 0.25rem 0.25rem; }
.builder-list-tag { position: absolute; top: 0.15rem; left: 0.4rem; font-size: 0.6875rem; color: var(--tblr-primary); }
.builder-list-more { opacity: 0.45; pointer-events: none; padding: 0.5rem 0.25rem 0; }
.builder-list-more.sep-divider { border-top: 1px solid var(--tblr-border-color); margin-top: 0.5rem; }
.builder-list-grid { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); column-gap: 8px; }
.builder-list-cell { min-width: 0; padding: 4px 0; }
</style>
