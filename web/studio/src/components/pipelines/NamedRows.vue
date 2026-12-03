<script setup lang="ts">
// A node setting that's a list of named rows: Set values' values (a name and an expression),
// Branch's cases (an output and its condition), an HTTP request's headers and query values, or
// just names (a Script node's outputs, `field` null). Rows are added at the bottom and removed
// by their own button; `expressions` checks each value as a {{ }} expression.
import { ExpressionError, hasExpression, read as readExpression } from '../pages/expressions'
import FlowExpressionInput from './FlowExpressionInput.vue'

type Row = Record<string, unknown>

const props = withDefaults(defineProps<{
  /** The row's second field (value, condition); null for a list of names. */
  field?: string | null
  namePlaceholder?: string
  valuePlaceholder?: string
  addLabel?: string
  /** What the rows are, for screen readers: "Value", "Case". */
  noun?: string
  readOnly?: boolean
  /** The node's first input item, for the values' completion and preview. */
  sample?: Record<string, unknown> | null
}>(), { sample: null, field: 'value', namePlaceholder: 'Name', valuePlaceholder: '{{ }}', addLabel: 'Add', noun: 'Row', readOnly: false })

const rows = defineModel<(Row | string)[]>({ default: () => [] })

const nameOf = (row: Row | string) => typeof row === 'string' ? row : String(row.name ?? '')
const valueOf = (row: Row | string) => typeof row === 'string' || !props.field ? '' : String(row[props.field] ?? '')
function update(index: number, part: 'name' | 'value', text: string) {
  const next = [...rows.value]
  const row = next[index]
  if (!props.field) next[index] = text
  else next[index] = { ...(typeof row === 'string' ? { name: row } : row), [part === 'name' ? 'name' : props.field]: text }
  rows.value = next
}
const add = () => { rows.value = [...rows.value, props.field ? { name: '', [props.field]: '' } : ''] }
const remove = (index: number) => { rows.value = rows.value.filter((_, i) => i !== index) }
/** Why a value doesn't read as an expression; nothing for plain text. */
function problem(text: string) {
  if (!hasExpression(text)) return undefined
  try { readExpression(text); return undefined } catch (e) { return e instanceof ExpressionError ? e.message : String(e) }
}
const duplicate = (index: number) => {
  const name = nameOf(rows.value[index]!).trim().toLowerCase()
  return !!name && rows.value.some((r, i) => i < index && nameOf(r).trim().toLowerCase() === name)
}
</script>

<template>
  <div class="vstack gap-2">
    <div v-for="(row, i) in rows" :key="i" class="named-row">
      <div class="d-flex gap-2 align-items-start">
        <TInput class="named-row-name" :model-value="nameOf(row)" :placeholder="namePlaceholder" :disabled="readOnly" :aria-label="`${noun} ${i + 1} name`"
          @update:model-value="v => update(i, 'name', String(v ?? ''))" />
        <FlowExpressionInput v-if="field" class="flex-grow-1" :rows="1" :sample="sample" :model-value="valueOf(row)" :placeholder="valuePlaceholder" :disabled="readOnly"
          :aria-label="`${noun} ${i + 1} ${field}`" @update:model-value="v => update(i, 'value', v)" />
        <TButton v-if="!readOnly" size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Remove ${noun.toLowerCase()} ${i + 1}`" @click="remove(i)" />
      </div>
      <div v-if="field && problem(valueOf(row))" class="small text-danger mt-1">{{ problem(valueOf(row)) }}</div>
      <div v-if="duplicate(i)" class="small text-warning mt-1">Another row above has this name.</div>
    </div>
    <p v-if="!rows.length && readOnly" class="small text-secondary mb-0">None.</p>
    <div v-if="!readOnly">
      <TButton size="sm" variant="outline" color="neutral" icon="plus" :label="addLabel" @click="add" />
    </div>
  </div>
</template>

<style scoped>
.named-row-name { width: 40%; flex-shrink: 0; }
</style>
