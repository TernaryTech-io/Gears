<script setup lang="ts">
// Items as a step gets or gives them, for the node modal's Input and Output: by output when there
// are several, as a table (a column per value, a field needing review marked with its message)
// or as JSON. Long lists show their first rows; the count says how many there are. The JSON is each
// item's values, as {{ }} reads them (Trigger-Models-Plan decision 12); its fields' results are the table's.
import { computed, ref, watch } from 'vue'
import type { StepState } from '../../api'

export interface ShownItem { output: string | null; state: StepState }

const props = withDefaults(defineProps<{ items: ShownItem[]; total?: number; empty?: string }>(), { empty: 'No items.' })

const view = ref<'table' | 'json'>('table')
const outputs = computed(() => [...new Set(props.items.map(i => i.output ?? ''))])
const output = ref('')
watch(outputs, list => { if (!list.includes(output.value)) output.value = list[0] ?? '' }, { immediate: true })
const shown = computed(() => props.items.filter(i => (i.output ?? '') === output.value))
const MAX = 100
const columns = computed(() => {
  const names: string[] = []
  for (const item of shown.value.slice(0, MAX))
    for (const key of Object.keys(item.state.values ?? {})) if (!names.includes(key)) names.push(key)
  return names
})
const fieldOf = (item: ShownItem, column: string) => {
  const fields = item.state.fields ?? {}
  const key = Object.keys(fields).find(k => k.toLowerCase() === column.toLowerCase())
  return key ? fields[key] : undefined
}
/** Fields needing review that aren't a column (the whole item, a model it couldn't be stored in). */
const otherProblems = (item: ShownItem) => Object.entries(item.state.fields ?? {})
  .filter(([k, f]) => f.status === 'needsReview' && !columns.value.some(c => c.toLowerCase() === k.toLowerCase()))
const text = (value: unknown) => value === null || value === undefined ? '' : typeof value === 'object' ? JSON.stringify(value) : String(value)
const json = computed(() => JSON.stringify(shown.value.slice(0, MAX).map(i => i.state.values ?? {}), null, 2))
</script>

<template>
  <div class="step-items">
    <div v-if="items.length" class="step-items-bar">
      <TSelect v-if="outputs.length > 1" v-model="output" size="sm" aria-label="Output" :items="outputs.map(o => ({ label: o || 'Unconnected', value: o }))" class="step-items-output" />
      <span v-else-if="outputs[0]" class="small text-secondary text-truncate">{{ outputs[0] }}</span>
      <span class="small text-secondary ms-auto text-nowrap">
        {{ shown.length }} {{ shown.length === 1 ? 'item' : 'items' }}<template v-if="total && total > items.length"> (of {{ total }})</template>
      </span>
      <TTabs v-model="view" variant="segmented" size="sm" :items="[{ label: 'Table', value: 'table' }, { label: 'JSON', value: 'json' }]" />
    </div>
    <div class="step-items-body">
      <p v-if="!items.length" class="small text-secondary p-3 mb-0">{{ empty }}</p>
      <pre v-else-if="view === 'json'" class="step-items-json">{{ json }}</pre>
      <table v-else class="table table-sm table-vcenter step-items-table mb-0">
        <thead>
          <tr><th class="text-secondary">#</th><th v-for="c in columns" :key="c">{{ c }}</th></tr>
        </thead>
        <tbody>
          <tr v-for="(item, i) in shown.slice(0, MAX)" :key="i">
            <td class="text-secondary">
              {{ i + 1 }}
              <TTooltip v-for="([k, f]) in otherProblems(item)" :key="k" :text="`${k}: ${f.message ?? 'Needs review.'}`">
                <TIcon name="alert-triangle" class="text-warning" />
              </TTooltip>
            </td>
            <td v-for="c in columns" :key="c" :class="{ 'step-items-review': fieldOf(item, c)?.status === 'needsReview' }"
              :title="fieldOf(item, c)?.status === 'needsReview' ? fieldOf(item, c)?.message ?? 'Needs review.' : undefined">
              <span class="text-truncate d-inline-block step-items-cell">{{ text(item.state.values?.[c]) }}</span>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-if="shown.length > MAX" class="small text-secondary px-3 py-2 mb-0">The first {{ MAX }} are shown.</p>
    </div>
  </div>
</template>

<style scoped>
.step-items { display: flex; flex-direction: column; min-height: 0; height: 100%; }
.step-items-bar { display: flex; align-items: center; gap: 0.5rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.step-items-output { max-width: 12rem; }
.step-items-body { flex: 1 1 auto; min-height: 0; overflow: auto; }
.step-items-json { margin: 0; padding: 0.75rem; font-size: 0.75rem; background: none; color: var(--tblr-body-color); white-space: pre; }
.step-items-table { font-size: 0.75rem; }
.step-items-table th { position: sticky; top: 0; background: var(--tblr-bg-surface); white-space: nowrap; font-weight: 600; z-index: 1; }
.step-items-cell { max-width: 14rem; vertical-align: bottom; }
.step-items-review { background: color-mix(in srgb, var(--tblr-warning) 16%, transparent); box-shadow: inset 2px 0 0 var(--tblr-warning); }
</style>
