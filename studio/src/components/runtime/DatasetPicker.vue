<script setup lang="ts">
// Picks from a dataset: its values in order, one (the key) or several (`multiple`, the keys). When
// the dataset allows new values, typing one that isn't listed adds it (after the last) and picks it.
import { computed, onMounted, ref } from 'vue'
import TAdvancedSelect from '@ternarytech-io/gears-ui/components/TAdvancedSelect.vue'
import { appData, errorText, type AppRecord, type RuntimeModel } from '../../api'
import { datasetValues, humanize, type RuntimeContext } from '../../runtime'

const props = defineProps<{ context: RuntimeContext; target: RuntimeModel; multiple?: boolean; disabled?: boolean; required?: boolean }>()
const value = defineModel<string | string[] | null>({ required: true })

const values = ref<AppRecord[]>([])
const error = ref('')
const valueType = computed(() => props.target.properties.find(p => p.name === 'Value')?.type ?? 'String')
const items = computed(() => [
  ...(props.multiple || props.required ? [] : [{ label: 'None', value: '' }]),
  ...values.value.map(v => ({ label: String(v.value ?? ''), value: v.id }))
])

async function load() {
  try {
    values.value = await datasetValues(props.context, props.target)
    error.value = ''
  } catch (e) {
    error.value = errorText(e, `The ${humanize(props.target.name).toLowerCase()} values could not be loaded.`)
  }
}
onMounted(load)

/** A typed value that isn't listed is added to the dataset; the rest are keys. */
async function pick(picked: string | string[] | null | undefined) {
  const chosen = ([] as string[]).concat(picked ?? []).filter(v => v !== '')
  const keys: string[] = []
  for (const choice of chosen) {
    if (values.value.some(v => v.id === choice)) {
      keys.push(choice)
      continue
    }
    const text = choice.trim()
    const existing = values.value.find(v => String(v.value).toLowerCase() === text.toLowerCase())
    if (existing) {
      keys.push(existing.id)
      continue
    }
    try {
      const order = Math.max(0, ...values.value.map(v => Number(v.order) || 0)) + 1
      const added = await appData.insert(props.context.projectId, props.context.runtime.environment, props.target.route,
        { order, value: valueType.value === 'String' ? text : Number(text) })
      values.value = [...values.value, added]
      keys.push(added.id)
    } catch (e) {
      error.value = errorText(e, `${text} couldn't be added.`)
    }
  }
  value.value = props.multiple ? keys : keys[0] ?? null
}
</script>

<template>
  <div>
    <TAdvancedSelect :model-value="multiple ? (value ?? []) : (value ?? '')" :items="items" :multiple="multiple" :create="target.dataset?.allowNew"
      :disabled="disabled" :placeholder="target.dataset?.allowNew ? 'Choose or type a new value…' : 'Choose…'"
      @update:model-value="v => pick(v as string | string[] | null)" />
    <div v-if="error" class="invalid-feedback d-block">{{ error }}</div>
  </div>
</template>
