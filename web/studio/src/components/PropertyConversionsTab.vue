<script setup lang="ts">
// The Model Builder's Conversions tab for a property: its Converters (built under Schema ›
// Converters), in the order they're tried. Each is for values from one External Data Source, or
// from any. For a value from a source, that source's Converters are tried first, then those for any
// source, each in their order; the first that reads the value wins, and if none does the value is
// left empty and its row's problem reported. Kept on the property in the model document, so a
// rename keeps them, and saved with the model to .gears/converters.json. See Gears-Plan.md, "Converters".
import { computed, ref, watch } from 'vue'
import type { SelectItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type ConverterDefinition, type DataSourceModel, type PropertyConversion, type PropertyModel } from '../api'

const props = defineProps<{
  projectId: string
  property: PropertyModel
  sources: DataSourceModel[]
  canEdit: boolean
  issue: (path: string) => string | undefined
  path: string
}>()

const converters = ref<ConverterDefinition[]>([])
const loading = ref(false)
const error = ref('')

async function load() {
  loading.value = true
  error.value = ''
  try {
    converters.value = (await api.converters(props.projectId)).converters
  } catch (e) {
    error.value = errorText(e, 'The Converters couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => props.projectId, load, { immediate: true })

const p = computed(() => props.property)
const list = computed<PropertyConversion[]>(() => p.value.conversions ?? [])
function set(next: PropertyConversion[]) { p.value.conversions = next.length ? next : null }
const convertible = computed(() => !p.value.array && !p.value.file)
/** The Converters whose output is the property's type. */
const fitting = computed(() => converters.value.filter(c => c.output === p.value.type))

/** What converting looks like for the property's type. */
const example = computed(() => ({
  Int: "' 1.234 ' into 1234", Long: "'1.234.567' into 1234567", Double: "'3,5' into 3.5", Decimal: "'1.234,50 €' into 1234.50",
  DateTime: "'31.12.2026 23:59' into a date and time", Date: "'31.12.2026' into a date", Time: "'11:59 pm' into 23:59",
  Bool: "'yes' into true", Guid: "'{0f8f…}' into an identifier", String: "'  LOVELACE_ada ' into 'Lovelace Ada'"
} as Record<string, string>)[p.value.type] ?? null)

const anySource = '*any'
const sourceItems = computed<SelectItem<string>[]>(() => [
  { label: 'Any source', value: anySource },
  ...props.sources.map(s => ({ label: s.name, value: s.name }))
])
/** The fitting Converters, and the one a row has when it's no longer there or no longer fits. */
function converterItems(current: string): SelectItem<string>[] {
  const items: SelectItem<string>[] = fitting.value.map(c => ({ label: c.name, value: c.name }))
  if (current && !items.some(i => i.value === current)) items.push({ label: `${current} (doesn't fit)`, value: current })
  return items
}

/** The next Converter and source not used yet: a fitting Converter for any source, else for a source. */
const next = computed<PropertyConversion | null>(() => {
  const taken = (converter: string, source: string | null) => list.value.some(c => c.converter === converter && c.source === source)
  for (const source of [null, ...props.sources.map(s => s.name)])
    for (const c of fitting.value)
      if (!taken(c.name, source)) return { converter: c.name, source }
  return null
})
function add() {
  if (next.value) set([...list.value, { ...next.value }])
}
function change(index: number, change: Partial<PropertyConversion>) {
  set(list.value.map((c, i) => (i === index ? { ...c, ...change } : c)))
}
function remove(index: number) { set(list.value.filter((_, i) => i !== index)) }
function move(index: number, by: number) {
  const to = index + by
  if (to < 0 || to >= list.value.length) return
  const next = [...list.value]
  const [item] = next.splice(index, 1)
  next.splice(to, 0, item!)
  set(next)
}

/** The order they're tried in, for each source with its own Converters and for the rest. */
const chains = computed(() => {
  const tied = [...new Set(list.value.map(c => c.source).filter((s): s is string => !!s))]
  const any = list.value.filter(c => c.source === null).map(c => c.converter)
  return [
    ...tied.map(source => ({ from: `From ${source}`, names: [...list.value.filter(c => c.source === source).map(c => c.converter), ...any] })),
    ...(any.length ? [{ from: tied.length ? 'From other sources' : 'From any source', names: any }] : [])
  ]
})
</script>

<template>
  <div class="vstack gap-3 p-3">
    <h4 class="conversions-title mb-0">Converters</h4>
    <div v-if="!convertible" class="small text-secondary">Lists and files aren't converted.</div>
    <template v-else>
      <div class="small text-secondary">
        They turn incoming values into a {{ p.type }}<template v-if="example">, such as {{ example }}</template>. Used when an External Data Source's
        file is read, and later when data is migrated into the Project Database.
      </div>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TAlert v-if="issue(`${path}.conversions`)" color="error" :title="issue(`${path}.conversions`)" class="mb-0" />

      <div v-for="(c, i) in list" :key="i" class="conversions-row">
        <span class="conversions-step text-secondary">{{ i + 1 }}</span>
        <div class="vstack gap-2 flex-grow-1 min-w-0">
          <TFormField :error="issue(`${path}.conversions[${i}].converter`)">
            <TSelect :model-value="c.converter" :items="converterItems(c.converter)" :disabled="!canEdit" :aria-label="`Converter ${i + 1}`"
              @update:model-value="v => change(i, { converter: String(v) })" />
          </TFormField>
          <TFormField :error="issue(`${path}.conversions[${i}].source`)">
            <TSelect :model-value="c.source ?? anySource" :items="sourceItems" :disabled="!canEdit" :aria-label="`Converter ${i + 1}'s data source`"
              @update:model-value="v => change(i, { source: v === anySource ? null : String(v) })" />
          </TFormField>
        </div>
        <div v-if="canEdit" class="d-flex flex-column">
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square :disabled="i === 0" :aria-label="`Move ${c.converter} up`" @click="move(i, -1)" />
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-down" square :disabled="i === list.length - 1" :aria-label="`Move ${c.converter} down`" @click="move(i, 1)" />
          <TButton size="sm" variant="ghost" color="error" icon="trash" square :aria-label="`Remove ${c.converter}`" @click="remove(i)" />
        </div>
      </div>

      <div v-if="loading" class="small text-secondary">Loading the Converters…</div>
      <div v-else-if="!fitting.length" class="small text-secondary">
        No Converter gives a {{ p.type }} yet.
        <RouterLink :to="`/projects/${projectId}/converters`">Build one under Schema › Converters</RouterLink>.
      </div>
      <div v-else-if="canEdit" class="d-flex flex-wrap align-items-center gap-2">
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a Converter" :disabled="!next" @click="add" />
        <span v-if="!next" class="small text-secondary">Every Converter that gives a {{ p.type }} is used here, for each source.</span>
      </div>

      <!-- The order they're tried in. -->
      <div v-if="list.length" class="vstack gap-1 small">
        <div class="fw-medium">Tried in this order</div>
        <div v-for="chain in chains" :key="chain.from" class="text-secondary">{{ chain.from }}: {{ chain.names.join(', then ') }}.</div>
        <div class="text-secondary">
          A source's own Converters come first, then those for any source. The first that reads the value wins; if none does, the value is
          left empty and the problem is reported.
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.conversions-title { font-size: 0.875rem; font-weight: 600; }
.conversions-row { display: flex; gap: 0.5rem; align-items: flex-start; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.conversions-step { width: 1.25rem; padding-top: 0.45rem; font-variant-numeric: tabular-nums; }
.min-w-0 { min-width: 0; }
</style>
