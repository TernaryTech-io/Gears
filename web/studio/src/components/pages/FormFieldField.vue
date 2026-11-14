<script setup lang="ts">
// An input's Field setting (the FormField kind), in the inspector: in a form, the property of the
// form's model it edits, chosen from its fields (those other inputs edit marked). Choosing one
// labels the input after it (while its label is still the default). It notes a field the input's
// kind doesn't fit (a date in a text input), and a Field set on an input that isn't in a form.
import { computed } from 'vue'
import type { JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import { fitsField, inputFor, startingProps } from './formFields'
import { fieldsFor, labelOf, savesTo, usePageData, visibleItems } from './pageData'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent; disabled?: boolean }>()
const builder = useBuilder()
const data = usePageData()

const chosen = computed(() => (typeof props.value === 'string' ? props.value : ''))
const form = computed(() => {
  for (let at = builder.locate(props.component.id); at; at = at.owner ? builder.locate(at.owner.id) : null)
    if (at.owner?.type === 'form') return at.owner
  return null
})
const fields = computed(() => {
  const f = form.value
  const binding = f?.props?.data
  const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
  const item = f && name ? (visibleItems(builder.page.value).get(f.id) ?? []).find(i => i.name === name) : null
  return item && savesTo(data?.schema.value ?? null, item)
    ? fieldsFor(data?.schema.value ?? null, item).filter(x => x.name !== 'Id' && !x.generated && (x.type !== 'Key' || x.relation))
    : []
})
// Fields other inputs of the form edit.
const taken = computed(() => {
  const f = form.value
  if (!f) return new Set<string>()
  const used = new Set<string>()
  const walk = (list: PageComponent[] | undefined) => list?.forEach(c => {
    if (c.id !== props.component.id && typeof c.props?.field === 'string') used.add(c.props.field)
    Object.values(c.slots ?? {}).forEach(walk)
  })
  walk(f.slots?.body)
  return used
})
const items = computed(() => fields.value.map(f => ({
  label: `${labelOf(f.name, f.type)}${taken.value.has(f.name) ? ' (has an input)' : ''}`, value: f.name,
  description: `${f.name} · ${f.relation ? `${f.relation.dataset ? 'a dataset' : 'a relation'}: ${f.relation.target}` : String(f.type).toLowerCase()}`
})))
const field = computed(() => fields.value.find(f => f.name === chosen.value) ?? null)
const misfit = computed(() => {
  const f = field.value
  if (!f || fitsField(props.component.type, f)) return null
  const fits = inputFor(f)
  const label = fits ? builder.types.get(fits)?.label.toLowerCase() : null
  return `${labelOf(f.name, f.type)} is ${f.relation ? 'a relation' : String(f.type).toLowerCase()}${label ? `: a ${label} fits it` : ''}.`
})

function choose(v: string | number | null | undefined) {
  const name = v == null ? '' : String(v)
  builder.setProp(props.component.id, 'field', name || undefined)
  // Its label follows the field while it's still the default.
  const label = props.component.props?.label
  const f = fields.value.find(x => x.name === name)
  if (f && (label === undefined || label === 'Label' || label === '')) builder.setProp(props.component.id, 'label', labelOf(f.name, f.type))
  // It starts with the model's Form tab settings it hasn't set itself.
  if (f) for (const [key, value] of Object.entries(startingProps(f, props.component.type, props.component.props ?? {}))) builder.setProp(props.component.id, key, value)
}
</script>

<template>
  <div v-if="form || chosen" class="vstack gap-1">
    <label class="property-label">{{ definition.label }}</label>
    <template v-if="form">
      <TSelect :model-value="chosen || null" :items="items" size="sm" :placeholder="fields.length ? 'None' : `Choose ${form.name}'s data first`"
        :disabled="disabled || !fields.length" :aria-label="definition.label" @update:model-value="choose" />
      <div v-if="misfit" class="small text-warning">{{ misfit }}</div>
      <div v-else class="small text-secondary">In {{ form.name }}: the field this input edits. Its kind, Required and the model's rules follow it.</div>
    </template>
    <div v-else class="small text-danger">
      It edits {{ chosen }}, but it isn't in a form.
      <TButton size="sm" variant="link" label="Clear it" :disabled="disabled" @click="builder.setProp(component.id, 'field', undefined)" />
    </div>
  </div>
</template>

<style scoped>
.property-label { font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
</style>
