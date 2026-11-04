<script setup lang="ts">
// Picks from a dataset: its values in order, shown by their display values; one (the key) or
// several (`multiple`, the keys). Retired values (removed from the dataset while records used them)
// aren't offered; when the record already has one, it's listed as removed and reported as a
// `problem`, which the form shows and won't save with. When the dataset allows new values, typing
// one that isn't listed adds it (at its sorted place, or after the last) and picks it.
import { computed, onMounted, ref, watch } from 'vue'
import TAdvancedSelect from '@ternarytech-io/gears-ui/components/TAdvancedSelect.vue'
import { appData, errorText, type AppRecord, type RuntimeModel } from '../../api'
import { datasetValues, humanize, isRetired, recordLabel, sortedPlace, type RuntimeContext } from '../../runtime'

const props = defineProps<{ context: RuntimeContext; target: RuntimeModel; multiple?: boolean; disabled?: boolean; required?: boolean }>()
const value = defineModel<string | string[] | null>({ required: true })
const emit = defineEmits<{ problem: [message: string | null] }>()

const values = ref<AppRecord[]>([])
// The record's own values that aren't offered any more (retired), so they can still be shown.
const kept = ref<AppRecord[]>([])
const error = ref('')
const valueType = computed(() => props.target.properties.find(p => p.name === 'Value')?.type ?? 'String')
const hasDisplay = computed(() => props.target.properties.some(p => p.name === 'DisplayValue'))
const chosen = computed(() => ([] as string[]).concat(value.value ?? []).filter(v => v !== ''))
const items = computed(() => [
  ...(props.multiple || props.required ? [] : [{ label: 'None', value: '' }]),
  ...values.value.map(v => ({ label: recordLabel(props.target, v), value: v.id })),
  ...kept.value.filter(k => chosen.value.includes(k.id)).map(k => ({ label: recordLabel(props.target, k), value: k.id }))
])
const retiredChosen = computed(() => kept.value.filter(k => chosen.value.includes(k.id) && isRetired(k)))
const name = computed(() => humanize(props.target.name).toLowerCase())
const problem = computed(() => retiredChosen.value.length
  ? `${retiredChosen.value.map(r => recordLabel({ ...props.target, dataset: null }, r)).join(', ')} ${retiredChosen.value.length === 1 ? 'was' : 'were'} removed from ${name.value}; choose another value.`
  : null)
watch(problem, message => emit('problem', message), { immediate: true })

async function load() {
  try {
    values.value = await datasetValues(props.context, props.target)
    error.value = ''
    await loadKept()
  } catch (e) {
    error.value = errorText(e, `The ${name.value} values could not be loaded.`)
  }
}
/** The chosen values that aren't offered: retired ones the record still has. */
async function loadKept() {
  const missing = chosen.value.filter(id => !values.value.some(v => v.id === id) && !kept.value.some(k => k.id === id))
  if (!missing.length) return
  const found = await appData.fetchMany(props.context.projectId, props.context.runtime.environment, props.target.route, missing).catch(() => [])
  kept.value = [...kept.value, ...found]
}
onMounted(load)
watch(chosen, loadKept)

/** A typed value that isn't listed is added to the dataset; the rest are keys. */
async function pick(picked: string | string[] | null | undefined) {
  const keys: string[] = []
  for (const choice of ([] as string[]).concat(picked ?? []).filter(v => v !== '')) {
    if (values.value.some(v => v.id === choice) || kept.value.some(k => k.id === choice)) {
      keys.push(choice)
      continue
    }
    const text = choice.trim()
    const existing = values.value.find(v => [v.value, v.displayValue].some(x => String(x ?? '').toLowerCase() === text.toLowerCase()))
    if (existing) {
      keys.push(existing.id)
      continue
    }
    const added = await add(text)
    if (added) keys.push(added.id)
  }
  value.value = props.multiple ? keys : keys[0] ?? null
}

/** Adds a value at its place: the values after it move down one. */
async function add(text: string): Promise<AppRecord | null> {
  const data = valueType.value === 'String' ? text : Number(text)
  if (typeof data === 'number' && !Number.isFinite(data)) {
    error.value = `${text} isn't a number.`
    return null
  }
  const { projectId, runtime } = props.context
  try {
    const at = sortedPlace(props.target, values.value, data, text)
    const after = values.value.slice(at)
    for (const [i, record] of [...after].reverse().entries())
      await appData.update(projectId, runtime.environment, props.target.route, record.id, { ...record, order: at + after.length - i + 1 })
    const added = await appData.insert(projectId, runtime.environment, props.target.route,
      { order: at + 1, value: data, ...(hasDisplay.value ? { displayValue: text } : {}) })
    await load()
    return added
  } catch (e) {
    error.value = errorText(e, `${text} couldn't be added.`)
    return null
  }
}
</script>

<template>
  <div>
    <TAdvancedSelect :model-value="multiple ? (value ?? []) : (value ?? '')" :items="items" :multiple="multiple" :create="target.dataset?.allowNew"
      :disabled="disabled" :class="{ 'is-invalid': !!problem }" :placeholder="target.dataset?.allowNew ? 'Choose or type a new value…' : 'Choose…'"
      @update:model-value="v => pick(v as string | string[] | null)" />
    <div v-if="problem || error" class="invalid-feedback d-block">{{ problem ?? error }}</div>
  </div>
</template>
