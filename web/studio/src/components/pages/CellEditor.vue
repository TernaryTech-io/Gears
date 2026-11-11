<script setup lang="ts">
// An Editable table's cell being edited: an input by the field's type (text, a number, a date, a
// date and time, a time), or a select of the records a relation's key can point to. Enter or
// leaving it keeps the value; Escape puts it back. Yes/no cells don't open an editor: they toggle.
import { computed, nextTick, onMounted, ref } from 'vue'
import type { EditField } from './tableEdits'

const props = defineProps<{
  field: EditField
  value: unknown
  label: string
  /** A relation's choices, by key; null while they load. */
  choices?: { key: string; name: string | null }[] | null
  more?: boolean
}>()
const emit = defineEmits<{ done: [value: unknown]; cancel: [] }>()

/** The value as the input holds it: a date and time as `YYYY-MM-DDTHH:MM`, a time as `HH:MM`. */
function asInput(value: unknown): string {
  if (value === null || value === undefined) return ''
  const text = String(value)
  switch (props.field.type) {
    case 'Date': return text.slice(0, 10)
    case 'DateTime': return text.replace(' ', 'T').slice(0, 16)
    case 'Time': return text.slice(0, 5)
    default: return text
  }
}
const draft = ref(asInput(props.value))
const inputType = computed(() => {
  switch (props.field.type) {
    case 'Integer': case 'Decimal': case 'Double': return 'number'
    case 'Date': return 'date'
    case 'DateTime': return 'datetime-local'
    case 'Time': return 'time'
    default: return 'text'
  }
})
const step = computed(() => (props.field.type === 'Integer' ? '1' : props.field.type === 'Decimal' || props.field.type === 'Double' ? 'any' : undefined))

const el = ref<HTMLInputElement | HTMLSelectElement | null>(null)
onMounted(async () => {
  await nextTick()
  el.value?.focus()
  if (el.value instanceof HTMLInputElement && inputType.value === 'text') el.value.select()
})

let finished = false
function done() {
  if (finished) return
  finished = true
  const text = draft.value
  emit('done', text === '' ? null : inputType.value === 'number' ? Number(text) : text)
}
function cancel() {
  if (finished) return
  finished = true
  emit('cancel')
}
</script>

<template>
  <select v-if="field.relation" ref="el" v-model="draft" class="form-select form-select-sm cell-editor" :aria-label="`${label}, editing`"
    @change="done" @blur="done" @keydown.esc.prevent="cancel" @click.stop>
    <option value="">{{ choices ? (field.required ? 'Choose…' : 'None') : 'Loading…' }}</option>
    <option v-if="draft && choices && !choices.some(c => c.key === draft)" :value="draft">{{ draft }}</option>
    <option v-for="c in choices ?? []" :key="c.key" :value="c.key">{{ c.name ?? c.key }}</option>
    <option v-if="more" disabled>The first 1,000 are listed</option>
  </select>
  <input v-else ref="el" v-model="draft" :type="inputType" :step="step" :maxlength="field.property?.maxLength ?? undefined"
    class="form-control form-control-sm cell-editor" :aria-label="`${label}, editing`"
    @keydown.enter.prevent="done" @keydown.esc.prevent="cancel" @blur="done" @click.stop>
</template>

<style scoped>
.cell-editor { min-width: 6rem; width: 100%; height: calc(var(--page-table-row, 40px) - 8px); padding-top: 0; padding-bottom: 0; }
</style>
