<script setup lang="ts">
// An item's way through a pipeline run (A5): its source record, each node it passed with how it
// went and what that node changed, and where its source record went (lineage, in every run). From a
// step: run it again from that node, or roll it back to before it (A5 step 3).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentSlug, type HeldRequest, type PipelineItemPath, type PipelineRunItem, type WorkItemStatus } from '../../api'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; itemId: string | null; nodeLabel: (id: string) => string; canDecide?: boolean }>()
const emit = defineEmits<{ back: []; decided: [] }>()
const toast = useToast()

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

const color = (s: WorkItemStatus) => s === 'Done' ? 'success' : s === 'Failed' ? 'error' : s === 'Review' ? 'warning'
  : s === 'Cancelled' || s === 'Skipped' || s === 'Replaced' || s === 'RolledBack' ? 'neutral' : 'info'
const statusLabel = (s: WorkItemStatus) => s === 'RolledBack' ? 'Rolled back' : s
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

// ---- A held item: correct its values, then approve it, run its node again, or reject it ----
const held = computed(() => path.value?.path.at(-1)?.status === 'Review' ? path.value.path.at(-1)! : null)
const edits = ref<Record<string, string>>({})
watch(held, step => {
  edits.value = Object.fromEntries(Object.entries((step?.result ?? step?.input)?.values ?? {})
    .map(([k, v]) => [k, typeof v === 'object' && v !== null ? JSON.stringify(v) : v === null || v === undefined ? '' : String(v)]))
})
const decideReason = ref('')
const deciding = ref(false)
/** The values changed, typed as they were (a number stays a number). */
const corrections = computed(() => {
  const step = held.value
  if (!step) return {}
  const before = (step.result ?? step.input).values ?? {}
  const changed: Record<string, unknown> = {}
  for (const [k, text] of Object.entries(edits.value)) {
    const old = before[k]
    const shown = typeof old === 'object' && old !== null ? JSON.stringify(old) : old === null || old === undefined ? '' : String(old)
    if (text === shown) continue
    if (typeof old === 'number' && text.trim() !== '' && !Number.isNaN(Number(text))) changed[k] = Number(text)
    else if (typeof old === 'boolean' && (text === 'true' || text === 'false')) changed[k] = text === 'true'
    else if (typeof old === 'object' && old !== null) { try { changed[k] = JSON.parse(text) } catch { changed[k] = text } }
    else changed[k] = text === '' && old === null ? null : text
  }
  return changed
})
const changedCount = computed(() => Object.keys(corrections.value).length)
async function decide(decision: HeldRequest['decision']) {
  if (!held.value || !path.value) return
  deciding.value = true
  try {
    const result = await api.decideHeld(props.projectId, props.kind, path.value.runId, {
      decision, items: [held.value.id], corrections: changedCount.value ? corrections.value : undefined, reason: decideReason.value.trim() || undefined
    })
    if (!result.decided) toast.add({ title: 'Someone else decided it meanwhile.', color: 'warning' })
    else toast.add({ title: decision === 'Approve' ? 'Approved: it goes on.' : decision === 'Retry' ? 'Corrected: its node runs it again.' : 'Rejected: it fails.', color: 'success' })
    emit('decided')
    emit('back')
  } catch (e) {
    toast.add({ title: 'It couldn\'t be decided.', description: errorText(e, ''), color: 'error' })
  } finally {
    deciding.value = false
  }
}
const time = (iso: string | null) => iso ? new Date(iso).toLocaleString() : ''

// ---- From a step: run it again from there, or roll it back to before it ----
const FINISHED: WorkItemStatus[] = ['Done', 'Failed', 'Skipped', 'Cancelled', 'Review', 'RolledBack']
const canRerun = (step: PipelineRunItem) => FINISHED.includes(step.status) && step.output !== 'Corrected'
const replaying = ref(false)
async function replay(step: PipelineRunItem, back: boolean) {
  if (!path.value) return
  if (back && !confirm(`Roll this item back to before ${props.nodeLabel(step.nodeId)}, with everything after it? `
    + 'Records its imports created are deleted, and records they changed get their earlier values back.')) return
  replaying.value = true
  try {
    const result = back
      ? await api.rollBackItems(props.projectId, props.kind, path.value.runId, step.nodeId, [step.id])
      : await api.rerunItems(props.projectId, props.kind, path.value.runId, step.nodeId, [step.id])
    if (!result.items) toast.add({ title: back ? "It couldn't be rolled back: it isn't finished there." : "It couldn't be run again: it isn't finished there.", color: 'warning' })
    else if (back) toast.add({
      title: `Rolled back to before ${props.nodeLabel(step.nodeId)}.`,
      description: [result.deleted ? `${result.deleted} ${result.deleted === 1 ? 'record' : 'records'} deleted.` : '',
        result.restored ? `${result.restored} ${result.restored === 1 ? 'record' : 'records'} restored.` : '', ...(result.left ?? [])].filter(Boolean).join(' ') || undefined,
      color: (result.left?.length ?? 0) > 0 ? 'warning' : 'success'
    })
    else toast.add({ title: `Sent to ${props.nodeLabel(step.nodeId)} again.`, description: 'The nodes after it run again.', color: 'success' })
    emit('decided')
    emit('back')
  } catch (e) {
    toast.add({ title: back ? "It couldn't be rolled back." : "It couldn't be run again.", description: errorText(e, ''), color: 'error' })
  } finally {
    replaying.value = false
  }
}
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
            <TBadge :color="color(step.status)" variant="soft" :label="statusLabel(step.status)" />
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
            <div v-if="canDecide && canRerun(step)" class="d-flex flex-wrap gap-1" :aria-label="`From ${nodeLabel(step.nodeId)}`">
              <TButton size="sm" variant="soft" color="primary" icon="player-play" label="Run again from here" :disabled="replaying" @click="replay(step, false)" />
              <TButton v-if="step.status !== 'RolledBack'" size="sm" variant="soft" color="warning" icon="arrow-back-up" label="Roll back to before this" :disabled="replaying"
                @click="replay(step, true)" />
            </div>
          </div>
        </li>
      </ol>

      <div v-if="held && canDecide" class="item-decide" aria-label="Decide this item">
        <div class="small fw-medium">Held at {{ nodeLabel(held.nodeId) }}<template v-if="held.message">: {{ held.message }}</template></div>
        <p class="small text-secondary mb-0">Correct its values, then approve it to send it on, or run {{ nodeLabel(held.nodeId) }} again on it.</p>
        <div class="item-decide-values">
          <template v-for="(_, key) in edits" :key="key">
            <label class="small text-secondary" :for="`fix-${key}`">{{ key }}</label>
            <TInput :id="`fix-${key}`" v-model="edits[key]" size="sm" :class="{ 'item-decide-changed': key in corrections }" />
          </template>
        </div>
        <TInput v-model="decideReason" size="sm" placeholder="Why (optional)" aria-label="Why" />
        <div class="d-flex flex-wrap gap-1">
          <TButton size="sm" color="success" icon="check" :label="changedCount ? 'Approve, corrected' : 'Approve'" :loading="deciding" @click="decide('Approve')" />
          <TButton size="sm" variant="soft" icon="refresh" :label="`Correct and run ${nodeLabel(held.nodeId)} again`" :disabled="!changedCount || deciding" @click="decide('Retry')" />
          <TButton size="sm" variant="soft" color="error" icon="x" label="Reject" :disabled="deciding" @click="decide('Reject')" />
        </div>
      </div>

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
.item-decide { display: flex; flex-direction: column; gap: 0.5rem; padding: 0.75rem; border: 1px solid var(--tblr-warning); border-radius: var(--tblr-border-radius); }
.item-decide-values { display: grid; grid-template-columns: minmax(5rem, max-content) 1fr; gap: 0.25rem 0.5rem; align-items: center; }
.item-decide-changed :deep(input), :deep(.item-decide-changed) { border-color: var(--tblr-primary); }
.item-json { max-height: 16rem; overflow: auto; margin: 0.25rem 0 0; padding: 0.5rem; background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); border-radius: var(--tblr-border-radius); }
</style>
