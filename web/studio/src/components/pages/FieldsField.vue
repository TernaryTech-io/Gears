<script setup lang="ts">
// A Fields property in the inspector (a List or Grid view's filters and sort choices): fields of the
// component's data item, chosen in order. A field that's no longer in the data is marked.
import { computed } from 'vue'
import type { JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import { fieldsFor, labelOf, usePageData, visibleItems } from './pageData'
import { fieldsOf } from './rows'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()

const chosen = computed(() => fieldsOf(props.value))
const fields = computed(() => {
  const binding = props.component.props?.data
  const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
  const item = name ? (visibleItems(builder.page.value).get(props.component.id) ?? []).find(i => i.name === name) : null
  return item ? fieldsFor(data?.schema.value ?? null, item) : []
})
const items = computed(() => [
  ...fields.value.map(f => ({ label: labelOf(f.name, f.type), value: f.name, description: `${f.name} · ${String(f.type).toLowerCase()}` })),
  ...chosen.value.filter(c => !fields.value.some(f => f.name === c)).map(c => ({ label: `${c} (not in the data)`, value: c }))
])
</script>

<template>
  <div class="vstack gap-1">
    <label class="property-label">{{ definition.label }}</label>
    <TSelectMenu :model-value="chosen" :items="items" multiple size="sm" :placeholder="fields.length ? 'None' : 'Choose its data first'" :disabled="disabled || !fields.length"
      :aria-label="definition.label" @update:model-value="(v: string | string[] | null | undefined) => emit('change', (Array.isArray(v) ? v : v ? [v] : []).slice(0, 10))" />
    <div v-if="definition.help" class="small text-secondary">{{ definition.help }}</div>
  </div>
</template>

<style scoped>
.property-label { font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
</style>
