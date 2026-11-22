<script setup lang="ts">
// The Map node's grid: the target's properties, each with what fills it. By default the source
// property of the same name (when Match by name is on); otherwise source properties in order (the
// first with a value wins), a template ({Property} placeholders), a fixed value, or "doesn't
// apply". Converters can be added on the way in. Only properties set differently are saved.
import { computed } from 'vue'
import type { PropertyType, RecordModel } from '../../api'
import ConverterChips from './ConverterChips.vue'

export interface MapEntry { target: string; sources?: string[]; template?: string | null; value?: string | null; expression?: string | null; converters?: string[]; ignore?: boolean }
type Fill = 'auto' | 'sources' | 'template' | 'value' | 'expression' | 'ignore'

const props = defineProps<{
  target: RecordModel | undefined; source: RecordModel | undefined; matchByName: boolean
  converters: { name: string; output: PropertyType }[]; readOnly: boolean
}>()
const value = defineModel<MapEntry[]>({ default: () => [] })

const targets = computed(() => (props.target?.properties ?? []).filter(p => p.name !== 'Id'))
const sourceNames = computed(() => (props.source?.properties ?? []).map(p => p.name))
const entryOf = (name: string) => value.value.find(e => e.target.toLowerCase() === name.toLowerCase())
function fillOf(name: string): Fill {
  const e = entryOf(name)
  return !e ? 'auto' : e.ignore ? 'ignore' : e.expression != null ? 'expression' : e.value != null ? 'value' : e.template != null ? 'template' : e.sources?.length ? 'sources' : 'auto'
}
function put(name: string, change: Partial<MapEntry> | null) {
  const rest = value.value.filter(e => e.target.toLowerCase() !== name.toLowerCase())
  const next: MapEntry = { ...(entryOf(name) ?? { target: name }), ...(change ?? {}) }
  const empty = !next.ignore && next.value == null && next.template == null && next.expression == null && !next.sources?.length && !next.converters?.length
  value.value = change === null || empty ? rest : [...rest, next]
}
function setFill(name: string, fill: Fill) {
  const was = entryOf(name)
  const same = sourceNames.value.find(s => s.toLowerCase() === name.toLowerCase())
  value.value = value.value.filter(e => e.target.toLowerCase() !== name.toLowerCase())
  if (fill === 'auto') {
    if (was?.converters?.length) put(name, { converters: was.converters })
    return
  }
  put(name, {
    ignore: fill === 'ignore',
    value: fill === 'value' ? (was?.value ?? '') : null,
    expression: fill === 'expression' ? (was?.expression ?? `{{ ${same ?? sourceNames.value[0] ?? 'Property'} }}`) : null,
    template: fill === 'template' ? (was?.template ?? `{${same ?? sourceNames.value[0] ?? 'Property'}}`) : null,
    sources: fill === 'sources' ? (was?.sources?.length ? was.sources : same ? [same] : sourceNames.value.slice(0, 1)) : [],
    converters: fill === 'ignore' ? [] : was?.converters ?? []
  })
}
const fillItems = (name: string) => [
  { label: props.matchByName ? `Same name${sourceNames.value.some(s => s.toLowerCase() === name.toLowerCase()) ? '' : ' (none)'}` : 'Nothing', value: 'auto' },
  { label: 'Source properties', value: 'sources' },
  { label: 'Template', value: 'template' },
  { label: 'Fixed value', value: 'value' },
  { label: 'Expression', value: 'expression' },
  { label: "Doesn't apply", value: 'ignore' }
]
function addSource(name: string, source: unknown) {
  if (typeof source === 'string' && source) put(name, { sources: [...(entryOf(name)?.sources ?? []), source] })
}
function removeSource(name: string, source: string) {
  put(name, { sources: (entryOf(name)?.sources ?? []).filter(s => s !== source) })
}
</script>

<template>
  <p v-if="!target" class="small text-secondary mb-0">Pick the target first.</p>
  <div v-else class="vstack gap-2">
    <div v-for="p in targets" :key="p.name" class="mapping-row">
      <div class="d-flex align-items-center gap-2 mb-1">
        <span class="small fw-medium text-truncate">{{ p.name }}</span>
        <span class="small text-secondary text-nowrap">{{ p.type }}{{ p.maxLength ? `(${p.maxLength})` : '' }}</span>
        <TBadge v-if="p.required" class="ms-auto" color="warning" label="Required" />
      </div>
      <TSelect class="mb-1" size="sm" :model-value="fillOf(p.name)" :items="fillItems(p.name)" :disabled="readOnly"
        :aria-label="`What fills ${p.name}`" @update:model-value="v => setFill(p.name, v as Fill)" />
      <template v-if="fillOf(p.name) === 'sources'">
        <div class="d-flex flex-wrap align-items-center gap-1 mb-1">
          <span v-for="(s, i) in entryOf(p.name)?.sources ?? []" :key="s" class="badge bg-azure-lt d-inline-flex align-items-center gap-1">
            <span v-if="(entryOf(p.name)?.sources?.length ?? 0) > 1" class="text-secondary">{{ i + 1 }}.</span>{{ s }}
            <button v-if="!readOnly" type="button" class="btn-close btn-close-sm ms-1" :aria-label="`Remove ${s}`" @click="removeSource(p.name, s)" />
          </span>
          <TSelect v-if="!readOnly" size="sm" class="mapping-add" :model-value="null" :placeholder="sourceNames.length ? 'Or then…' : 'Pick From first'"
            :items="sourceNames.filter(s => !(entryOf(p.name)?.sources ?? []).includes(s))" :aria-label="`Add a source property to ${p.name}`"
            @update:model-value="v => addSource(p.name, v)" />
        </div>
      </template>
      <TInput v-else-if="fillOf(p.name) === 'template'" size="sm" class="font-monospace mb-1" :model-value="entryOf(p.name)?.template ?? ''" :disabled="readOnly"
        :aria-label="`${p.name}'s template`" placeholder="Plan {PlanNumber}" @update:model-value="v => put(p.name, { template: String(v ?? '') })" />
      <TInput v-else-if="fillOf(p.name) === 'expression'" size="sm" class="font-monospace mb-1" :model-value="entryOf(p.name)?.expression ?? ''" :disabled="readOnly"
        :aria-label="`${p.name}'s expression`" placeholder="{{ round(Amount * 1.1, 2) }}" @update:model-value="v => put(p.name, { expression: String(v ?? '') })" />
      <TInput v-else-if="fillOf(p.name) === 'value'" size="sm" class="mb-1" :model-value="entryOf(p.name)?.value ?? ''" :disabled="readOnly"
        :aria-label="`${p.name}'s value`" @update:model-value="v => put(p.name, { value: String(v ?? '') })" />
      <ConverterChips v-if="fillOf(p.name) !== 'ignore'" :model-value="entryOf(p.name)?.converters ?? []" :converters="converters" :type="p.type"
        :read-only="readOnly" :label="p.name" @update:model-value="v => put(p.name, { converters: v })" />
    </div>
  </div>
</template>

<style scoped>
.mapping-row { border-bottom: 1px solid var(--tblr-border-color); padding-bottom: 0.5rem; }
.mapping-row:last-child { border-bottom: 0; }
.mapping-add { width: 8.5rem; }
.btn-close-sm { width: 0.5rem; height: 0.5rem; padding: 0; background-size: 0.5rem; }
</style>
