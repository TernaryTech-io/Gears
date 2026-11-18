<script setup lang="ts">
// A property's Converters, in the order they're tried: a chip each (removable), and a select to
// add one of the project's Converters that gives the property's type.
import { computed } from 'vue'
import type { PropertyType } from '../../api'

const props = defineProps<{ converters: { name: string; output: PropertyType }[]; type?: PropertyType | null; readOnly: boolean; label: string }>()
const model = defineModel<string[]>({ default: () => [] })

const offered = computed(() => props.converters
  .filter(c => !model.value.includes(c.name) && (!props.type || c.output === props.type))
  .map(c => ({ label: c.name, value: c.name, description: c.output })))
function add(name: unknown) {
  if (typeof name === 'string' && name) model.value = [...model.value, name]
}
function remove(name: string) {
  model.value = model.value.filter(n => n !== name)
}
</script>

<template>
  <div class="d-flex flex-wrap align-items-center gap-1">
    <span v-for="(name, i) in model" :key="name" class="badge bg-secondary-lt d-inline-flex align-items-center gap-1">
      <span v-if="model.length > 1" class="text-secondary">{{ i + 1 }}.</span>{{ name }}
      <button v-if="!readOnly" type="button" class="btn-close btn-close-sm ms-1" :aria-label="`Remove ${name}`" @click="remove(name)" />
    </span>
    <TSelect v-if="!readOnly && offered.length" :model-value="null" :items="offered" size="sm" :placeholder="model.length ? 'Then…' : 'Add a Converter'"
      :aria-label="`Add a Converter to ${label}`" class="converter-add" @update:model-value="add" />
    <!-- Nothing to add and nothing set (no Converter gives this type): no line at all, rather than the same note under every property. -->
    <span v-else-if="!model.length && readOnly" class="small text-secondary">None</span>
  </div>
</template>

<style scoped>
.converter-add { width: 9.5rem; }
.btn-close-sm { width: 0.5rem; height: 0.5rem; padding: 0; background-size: 0.5rem; }
</style>
