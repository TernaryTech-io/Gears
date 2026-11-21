<script setup lang="ts">
// An item's way through a pipeline run (A5): its source record, each node it passed with how it
// went and what that node changed, and where its source record went (lineage, in every run).
import { computed, ref, watch } from 'vue'
import { api, errorText, type EnvironmentSlug, type PipelineItemPath, type PipelineRunItem, type WorkItemStatus } from '../../api'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; itemId: string | null; nodeLabel: (id: string) => string }>()
const emit = defineEmits<{ back: [] }>()

const path = ref<PipelineItemPath | null>(null)
const error = ref('')
const loading = ref(false)
const expanded = ref<string | null>(null)

watch(() => props.itemId, async () => {
  if (!props.itemId) return
  loading.value = true
  path.value = null
  error.value = ''
  try {
    path.value = await api.pipelineItemPath(props.projectId, props.kind, props.itemId)
    expanded.value = path.value.path.at(-1)?.id ?? null
  } catch (e) {
    error.value = errorText(e, 'The item couldn\'t be read.')
  } finally {
    loading.value = false
  }
}, { immediate: true })

const color = (s: WorkItemStatus) => s === 'Done' ? 'success' : s === 'Failed' ? 'error' : s === 'Review' ? 'warning' : s === 'Cancelled' || s === 'Skipped' ? 'neutral' : 'info'
const show = (v: unknown) => v === undefined ? '' : typeof v === 'object' && v !== null ? JSON.stringify(v) : String(v)

/** What a node changed in the item's values: added, changed and removed. */
function changes(step: PipelineRunItem) {
  if (!step.result) return []
  const before = step.input.values ?? {}
  const after = step.result.values ?? {}
  const keys = [...new Set([...Object.keys(before), ...Object.keys(after)])]
  return keys.filter(k => JSON.stringify(before[k]) !== JSON.stringify(after[k]))
    .map(k => ({ key: k, kind: !(k in before) ? 'added' : !(k in after) ? 'removed' : 'changed', before: show(before[k]), after: show(after[k]) }))
}
const problems = (step: PipelineRunItem) => Object.entries((step.result ?? step.input).fields ?? {}).filter(([, f]) => f.status === 'needsReview')
const imports = computed(() => path.value?.lineage ?? [])
const time = (iso: string | null) => iso ? new Date(iso).toLocaleString() : ''
</script>

<template>
  <div class="item-path-view">
    <div class="d-flex align-items-center gap-2 mb-2">
      <TButton size="sm" variant="ghost" color="neutral" icon="arrow-left" label="Back to the items" @click="emit('back')" />
      <span class="small fw-medium ms-auto">The item's path</span>
    </div>
    <div v-if="loading" class="text-secondary small">Loading…</div>
    <div v-else-if="error" class="text-danger small">{{ error }}</div>
    <div v-else-if="path" class="vstack gap-3">
      <div class="small">
        <span class="text-secondary">From </span>
        <code v-if="path.source">{{ path.source.type }} {{ path.source.id }}</code>
        <span v-else class="text-secondary">no source record (its starting values)</span>
      </div>

      <ol class="item-path">
        <li v-for="step in path.path" :key="step.id" class="item-step">
          <button type="button" class="item-step-head" :aria-expanded="expanded === step.id" @click="expanded = expanded === step.id ? null : step.id">
            <TBadge :color="color(step.status)" variant="soft" :label="step.status" />
            <span class="fw-medium text-truncate">{{ nodeLabel(step.nodeId) }}</span>
            <span v-if="step.output && step.status === 'Done'" class="small text-secondary">→ {{ step.output }}</span>
            <span v-if="step.attempt > 1" class="small text-secondary">try {{ step.attempt }}</span>
            <TIcon :name="expanded === step.id ? 'chevron-up' : 'chevron-down'" class="ms-auto text-secondary" />
          </button>
          <div v-if="step.message" :class="['small', step.status === 'Failed' ? 'text-danger' : step.status === 'Review' ? 'text-warning' : 'text-secondary']">{{ step.message }}</div>
          <div v-if="expanded === step.id" class="vstack gap-2 mt-1">
            <div class="small text-secondary">{{ time(step.started ?? step.created) }}<template v-if="step.finished"> – {{ time(step.finished) }}</template></div>
            <table v-if="changes(step).length" class="table table-sm mb-0 small">
              <thead><tr><th>Value</th><th>Before</th><th>After</th></tr></thead>
              <tbody>
                <tr v-for="c in changes(step)" :key="c.key">
                  <td><code>{{ c.key }}</code></td>
                  <td class="text-secondary text-break">{{ c.kind === 'added' ? '—' : c.before }}</td>
                  <td class="text-break">{{ c.kind === 'removed' ? '—' : c.after }}</td>
                </tr>
              </tbody>
            </table>
            <div v-else class="small text-secondary">{{ step.result ? 'It changed no values.' : 'It hasn\'t finished here.' }}</div>
            <div v-for="[field, result] in problems(step)" :key="field" class="small text-warning">
              <TIcon name="alert-triangle" /> {{ field }}: {{ result.message ?? result.status }}
            </div>
            <details class="small">
              <summary class="text-secondary">Its values as they {{ step.result ? 'left' : 'arrived' }} (JSON)</summary>
              <pre class="item-json">{{ JSON.stringify((step.result ?? step.input).values, null, 2) }}</pre>
            </details>
          </div>
        </li>
      </ol>

      <div v-if="path.source">
        <div class="small fw-medium mb-1">Where {{ path.source.type }} {{ path.source.id }} went</div>
        <p v-if="!imports.length" class="small text-secondary mb-0">Nothing was made from it yet.</p>
        <ul v-else class="list-unstyled small mb-0 vstack gap-1">
          <li v-for="(l, i) in imports" :key="i">
            <TBadge color="neutral" variant="soft" :label="l.kind" />
            <code v-if="l.targetType" class="ms-1">{{ l.targetType }} {{ l.targetId }}</code>
            <span class="text-secondary"> · {{ l.pipeline }}, {{ nodeLabel(l.nodeId) }}, {{ time(l.created) }}</span>
          </li>
        </ul>
      </div>
    </div>
  </div>
</template>

<style scoped>
.item-path-view { padding: 0.75rem; overflow-y: auto; flex: 1 1 auto; min-height: 0; }
.item-path { list-style: none; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 0.5rem; }
.item-step { border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); padding: 0.5rem 0.75rem; }
.item-step-head { display: flex; align-items: center; gap: 0.5rem; width: 100%; border: 0; background: none; padding: 0; text-align: start; color: var(--tblr-body-color); min-width: 0; }
.item-json { max-height: 16rem; overflow: auto; margin: 0.25rem 0 0; padding: 0.5rem; background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); border-radius: var(--tblr-border-radius); }
</style>
