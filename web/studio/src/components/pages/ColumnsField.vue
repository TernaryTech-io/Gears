<script setup lang="ts">
// A table's columns in the inspector (the Columns property kind): every field of its model or
// query, in order, each shown or hidden, with its heading; opened, a column's format (auto goes by
// the field's type), alignment, width and the format's options (decimals, currency, date format,
// tag colors). Until a column is changed, the table shows every field but keys; once changed, the
// whole list is kept, and fields added to the model later are shown after it. A column whose field
// is gone is marked, to remove.
import { computed, ref } from 'vue'
import type { ColumnFormat, DataColumn, JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import { dateFormats, formatLabels, formatOf, tagColors } from './cellFormat'
import { bindingOf, columnsOf, fieldsFor, isBound, labelOf, useDataScope, usePageData } from './pageData'

const props = defineProps<{ definition: PropertyDefinition; component: PageComponent; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()

const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(builder.prop(props.component, 'data'), scope))
const query = computed(() => (binding.value.query ? data?.schema.value?.queries.find(q => q.id === binding.value.query) ?? null : null))
const fields = computed(() => fieldsFor(data?.schema.value ?? null, binding.value))
const saved = computed(() => columnsOf(props.value))
/** An Editable table's columns can each be edited, or not; Id and keys that aren't a relation's can't. */
const edits = computed(() => props.component.type === 'editableTable' && !!binding.value.model)
const canEdit = (field: { name: string; type: string; relation?: unknown } | null) =>
  !!field && field.name !== 'Id' && (field.type !== 'Key' || !!field.relation)

/** Every column, as the table would show them: the listed ones in order, then the rest (keys hidden). */
const rows = computed(() => {
  const listed = new Set(saved.value.map(c => c.field))
  const byName = new Map(fields.value.map(f => [f.name, f]))
  return [
    ...saved.value.map(c => ({ column: c, field: byName.get(c.field) ?? null, missing: !byName.has(c.field) })),
    ...fields.value.filter(f => !listed.has(f.name)).map(f => ({ column: { field: f.name, hidden: f.type === 'Key' } as DataColumn, field: f, missing: false }))
  ]
})

/** Saves the whole list, leaving out settings at their defaults. */
function save(next: DataColumn[]) {
  emit('change', next.map(c => {
    const kept: Record<string, JsonValue> = { field: c.field }
    if (c.label) kept.label = c.label
    if (c.hidden) kept.hidden = true
    if (c.editable === false) kept.editable = false
    if (c.format && c.format !== 'auto') kept.format = c.format
    if (typeof c.width === 'number') kept.width = c.width
    if (c.align && c.align !== 'auto') kept.align = c.align
    if (typeof c.decimals === 'number') kept.decimals = c.decimals
    if (c.currency) kept.currency = c.currency
    if (c.dateFormat && c.dateFormat !== 'locale') kept.dateFormat = c.dateFormat
    if (c.tagColors && Object.keys(c.tagColors).length) kept.tagColors = c.tagColors
    return kept
  }) as unknown as JsonValue)
}
const list = () => rows.value.map(r => r.column)
function change(index: number, change: Partial<DataColumn>) {
  save(list().map((c, i) => (i === index ? { ...c, ...change } : c)))
}
function move(index: number, by: number) {
  const next = list()
  const [column] = next.splice(index, 1)
  next.splice(index + by, 0, column!)
  save(next)
}
const remove = (index: number) => save(list().filter((_, i) => i !== index))

// ---- A column opened for its settings ----
const open = ref<string | null>(null)
const formatItems = (Object.keys(formatLabels) as ColumnFormat[]).map(f => ({ label: formatLabels[f], value: f }))
const alignItems = [
  { label: 'Auto', value: 'auto' }, { label: 'Left', value: 'left', icon: 'align-left' }, { label: 'Centre', value: 'center', icon: 'align-center' },
  { label: 'Right', value: 'right', icon: 'align-right' }
]
const colorItems = tagColors.map(c => ({ label: c === 'secondary' ? 'Grey' : c[0]!.toUpperCase() + c.slice(1), value: c }))
const formatShown = (row: { column: DataColumn; field: { type: string } | null }) => formatOf(row.column, (row.field?.type ?? null) as never)
// A tag column's colors, as a list to edit.
const colorList = (column: DataColumn) => Object.entries(column.tagColors ?? {})
function setColors(index: number, entries: [string, string][]) {
  change(index, { tagColors: Object.fromEntries(entries.filter(([value]) => value !== '')) })
}
const newTagValue = ref('')
</script>

<template>
  <div class="columns-field vstack gap-1">
    <div class="d-flex align-items-center">
      <label class="property-label">{{ definition.label }}
        <TTooltip v-if="definition.help" :text="definition.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
      </label>
      <TButton v-if="saved.length" size="sm" variant="ghost" color="neutral" label="Reset" class="ms-auto" :disabled="disabled"
        title="Every field but keys, in the model's order, each as its type shows it" @click="emit('change', [])" />
    </div>
    <p v-if="!isBound(binding)" class="small text-secondary mb-0">Choose its data first.</p>
    <p v-else-if="query?.summarizes" class="small text-secondary mb-0">A summarizing query's columns are its groups and totals.</p>
    <div v-for="(row, index) in rows" v-else :key="row.column.field" :class="['column-row', { hidden: row.column.hidden, missing: row.missing, open: open === row.column.field }]">
      <div class="d-flex align-items-start gap-1">
        <TButton size="sm" variant="ghost" color="neutral" :icon="row.column.hidden ? 'eye-off' : 'eye'" square :disabled="disabled || row.missing"
          :aria-label="row.column.hidden ? `Show ${row.column.field}` : `Hide ${row.column.field}`" :title="row.column.hidden ? 'Hidden: show it' : 'Shown: hide it'"
          @click="change(index, { hidden: !row.column.hidden })" />
        <div class="min-w-0 flex-fill">
          <TInput :model-value="row.column.label ?? ''" size="sm" :placeholder="labelOf(row.column.field, row.field?.type)" :disabled="disabled || row.missing"
            :aria-label="`${row.column.field} heading`" @update:model-value="v => change(index, { label: String(v ?? '') || null })" />
          <div class="small text-truncate" :class="row.missing ? 'text-danger' : 'text-secondary'">
            {{ row.column.field }}<template v-if="row.missing"> is no longer in {{ binding.model ?? query?.model }}</template><template v-else> · {{ formatLabels[formatShown(row)] }}</template>
          </div>
        </div>
        <TButton v-if="row.missing" size="sm" variant="ghost" color="neutral" icon="trash" square :aria-label="`Remove ${row.column.field}`" :disabled="disabled"
          @click="remove(index)" />
        <template v-else>
          <TButton v-if="edits" size="sm" variant="ghost" :color="canEdit(row.field) && row.column.editable !== false ? 'primary' : 'neutral'"
            :icon="canEdit(row.field) && row.column.editable !== false ? 'pencil' : 'pencil-off'" square :disabled="disabled || !canEdit(row.field)"
            :aria-label="row.column.editable !== false ? `Don't edit ${row.column.field}` : `Edit ${row.column.field}`"
            :aria-pressed="canEdit(row.field) && row.column.editable !== false"
            :title="!canEdit(row.field) ? 'Can\'t be edited' : row.column.editable !== false ? 'Editable: make it read-only' : 'Read-only: make it editable'"
            @click="change(index, { editable: row.column.editable === false ? undefined : false })" />
          <TButton size="sm" variant="ghost" color="neutral" icon="adjustments-horizontal" square :aria-label="`${row.column.field} settings`"
            :aria-expanded="open === row.column.field" title="Format, alignment and width" @click="open = open === row.column.field ? null : row.column.field" />
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square aria-label="Move up" :disabled="disabled || index === 0" @click="move(index, -1)" />
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-down" square aria-label="Move down" :disabled="disabled || index === rows.length - 1" @click="move(index, 1)" />
        </template>
      </div>

      <div v-if="open === row.column.field && !row.missing" class="column-settings">
        <label>Format</label>
        <TSelect :model-value="row.column.format ?? 'auto'" :items="formatItems" size="sm" :disabled="disabled" :aria-label="`${row.column.field} format`"
          @update:model-value="v => v && change(index, { format: v as ColumnFormat })" />
        <template v-if="['number', 'currency', 'percent'].includes(formatShown(row))">
          <label>Decimals</label>
          <TInputNumber :model-value="row.column.decimals ?? null" size="sm" :min="0" :max="10" placeholder="Auto" :disabled="disabled"
            :aria-label="`${row.column.field} decimals`" @update:model-value="v => change(index, { decimals: v ?? null })" />
        </template>
        <template v-if="formatShown(row) === 'currency'">
          <label>Currency</label>
          <TInput :model-value="row.column.currency ?? ''" size="sm" placeholder="USD" maxlength="3" class="font-monospace" :disabled="disabled"
            :aria-label="`${row.column.field} currency`" @update:model-value="v => change(index, { currency: /^[A-Za-z]{3}$/.test(String(v ?? '')) ? String(v).toUpperCase() : null })" />
        </template>
        <template v-if="['date', 'dateTime'].includes(formatShown(row))">
          <label>Date format</label>
          <TSelect :model-value="row.column.dateFormat ?? 'locale'" :items="dateFormats" size="sm" :disabled="disabled" :aria-label="`${row.column.field} date format`"
            @update:model-value="v => change(index, { dateFormat: v ?? null })" />
        </template>
        <template v-if="formatShown(row) === 'relation' && row.field?.relation">
          <span />
          <div class="small text-secondary">Shows {{ row.field.relation.target }}'s {{ labelOf(row.field.relation.display).toLowerCase() }}.</div>
        </template>
        <template v-if="formatShown(row) === 'tag'">
          <label>Colors</label>
          <div class="vstack gap-1">
            <div v-for="([value, color], c) in colorList(row.column)" :key="value" class="d-flex gap-1 align-items-center">
              <span :class="['badge', `bg-${color}-lt`, 'tag-sample']" :title="value">{{ value }}</span>
              <TSelect :model-value="color" :items="colorItems" size="sm" :disabled="disabled" :aria-label="`${value} color`"
                @update:model-value="v => v && setColors(index, colorList(row.column).map((e, i) => (i === c ? [e[0], v] : e)))" />
              <TButton size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Remove ${value}'s color`" :disabled="disabled"
                @click="setColors(index, colorList(row.column).filter((_, i) => i !== c))" />
            </div>
            <form class="d-flex gap-1" @submit.prevent="newTagValue.trim() && (setColors(index, [...colorList(row.column), [newTagValue.trim(), 'blue']]), newTagValue = '')">
              <TInput v-model="newTagValue" size="sm" placeholder="A value" :disabled="disabled" aria-label="Value to color" />
              <TButton type="submit" size="sm" variant="outline" color="neutral" icon="plus" square aria-label="Add a color" :disabled="disabled || !newTagValue.trim()" />
            </form>
            <div class="small text-secondary">Other values take a color of their own.</div>
          </div>
        </template>
        <label>Alignment</label>
        <TTabs :model-value="row.column.align ?? 'auto'" :items="alignItems.map(a => ({ label: a.label, value: a.value }))" variant="segmented" size="sm"
          :class="{ 'pe-none opacity-50': disabled }" @update:model-value="v => change(index, { align: v as DataColumn['align'] })" />
        <label>Width</label>
        <div class="d-flex align-items-center gap-1">
          <TInputNumber :model-value="row.column.width ?? null" size="sm" :min="30" :max="2000" :step="10" placeholder="Auto" :disabled="disabled"
            :aria-label="`${row.column.field} width`" @update:model-value="v => change(index, { width: v ?? null })" />
          <span class="small text-secondary">px</span>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.column-row { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.25rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
/* The heading and its field shrink (the field's line truncates), so the buttons stay in the panel. */
.column-row .min-w-0 { min-width: 0; }
.column-row > .d-flex > :deep(.btn) { flex-shrink: 0; }
.column-row.hidden > .d-flex .min-w-0 { opacity: 0.55; }
.column-row.missing { border-color: var(--tblr-danger); }
.column-row.open { border-color: var(--tblr-primary); }
.column-settings { display: grid; grid-template-columns: 5.5rem minmax(0, 1fr); align-items: center; gap: 0.35rem 0.5rem; padding: 0.25rem 0.25rem 0.25rem 2rem; }
.column-settings > label { font-size: 0.75rem; color: var(--tblr-secondary); margin: 0; align-self: start; padding-top: 0.3rem; }
.column-settings :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.column-settings :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
.tag-sample { max-width: 6rem; overflow: hidden; text-overflow: ellipsis; flex-shrink: 0; }
</style>
