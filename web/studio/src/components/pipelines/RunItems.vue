<script setup lang="ts">
// A node's items in a pipeline run (A5): filtered by status, a page at a time, each with how it
// went and the values it arrived with. Choosing one opens its path (ItemPath). Held items can be
// checked and approved or rejected together, or every one held at the node (decision 35); finished
// ones run again or rolled back to before the node, with everything after them (A5 step 3).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentSlug, type HeldRequest, type PipelineRunItem, type WorkItemStatus } from '../../api'

const props = defineProps<{
  projectId: string; kind: EnvironmentSlug; runId: string; nodeId: string
  /** The node's items by status, from the run's counts. */
  counts: { status: WorkItemStatus; count: number }[]
  /** Bumped when the run's counts are read again, so the page is too. */
  version?: number
  /** Whether the viewer may decide held items, rerun and roll back. */
  canDecide?: boolean
  /** The node's name, for what the buttons say. */
  nodeLabel?: string
  /** When the run's states were deleted: nothing can be rerun or rolled back. */
  statesDeleted?: string | null
}>()
const emit = defineEmits<{ open: [itemId: string]; decided: [] }>()
const toast = useToast()

const PAGE = 50
const status = ref<WorkItemStatus | null>(null)
const skip = ref(0)
const items = ref<PipelineRunItem[]>([])
const total = ref(0)
const loading = ref(false)
const error = ref('')

const all = computed(() => props.counts.reduce((sum, c) => sum + c.count, 0))
const filters = computed(() => [{ label: `All · ${all.value}`, value: null as WorkItemStatus | null },
  ...props.counts.filter(c => c.count > 0).map(c => ({ label: `${statusLabel(c.status)} · ${c.count}`, value: c.status as WorkItemStatus | null }))])

async function load() {
  loading.value = true
  try {
    const page = await api.pipelineRunItems(props.projectId, props.kind, props.runId, props.nodeId, status.value, skip.value, PAGE)
    items.value = page.items
    total.value = page.total
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The items couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [props.runId, props.nodeId], () => { status.value = null; skip.value = 0; load() }, { immediate: true })
watch(status, () => { skip.value = 0; load() })
watch(() => props.version, () => load())

// ---- Choosing items: held ones to decide, finished ones to run again or roll back ----
const chosen = ref<string[]>([])
watch(() => [props.runId, props.nodeId, status.value, skip.value], () => { chosen.value = [] })
const heldCount = computed(() => props.counts.find(c => c.status === 'Review')?.count ?? 0)
/** Finished at the node: it can be run again (a corrected one was sent here again, and the newer one stands for it). */
const FINISHED: WorkItemStatus[] = ['Done', 'Failed', 'Skipped', 'Cancelled', 'Review', 'RolledBack']
const canRerun = (i: PipelineRunItem) => FINISHED.includes(i.status) && i.output !== 'Corrected'
const canRollBack = (i: PipelineRunItem) => canRerun(i) && i.status !== 'RolledBack'
const replayable = computed(() => !props.statesDeleted)
const choosable = computed(() => items.value.filter(i => i.status === 'Review' || (replayable.value && canRerun(i))))
const choosableIds = computed(() => new Set(choosable.value.map(i => i.id)))
const allChosen = computed(() => choosable.value.length > 0 && choosable.value.every(i => chosen.value.includes(i.id)))
function toggleAll() {
  chosen.value = allChosen.value ? [] : choosable.value.map(i => i.id)
}
const chosenItems = computed(() => items.value.filter(i => chosen.value.includes(i.id)))
const heldChosen = computed(() => chosenItems.value.filter(i => i.status === 'Review').map(i => i.id))
const rerunChosen = computed(() => chosenItems.value.filter(canRerun).map(i => i.id))
const rollBackChosen = computed(() => chosenItems.value.filter(canRollBack).map(i => i.id))
/** Finished items at the node, from the run's counts. */
const finishedCount = computed(() => props.counts.filter(c => FINISHED.includes(c.status)).reduce((sum, c) => sum + c.count, 0))
function toggle(id: string) {
  chosen.value = chosen.value.includes(id) ? chosen.value.filter(x => x !== id) : [...chosen.value, id]
}
const reason = ref('')
const deciding = ref(false)
async function decide(decision: HeldRequest['decision'], every: boolean) {
  deciding.value = true
  try {
    const result = await api.decideHeld(props.projectId, props.kind, props.runId, {
      decision, reason: reason.value.trim() || undefined, ...(every ? { node: props.nodeId } : { items: heldChosen.value })
    })
    const verb = decision === 'Approve' ? 'Approved' : 'Rejected'
    toast.add({
      title: `${verb} ${result.decided} ${result.decided === 1 ? 'item' : 'items'}.`,
      description: result.skipped ? `${result.skipped} had been decided by someone else meanwhile.` : undefined, color: 'success'
    })
    chosen.value = []
    reason.value = ''
    emit('decided')
    await load()
  } catch (e) {
    toast.add({ title: 'It couldn\'t be decided.', description: errorText(e, ''), color: 'error' })
  } finally {
    deciding.value = false
  }
}

// ---- Run again, or roll back to before the node ----
const replaying = ref(false)
const plural = (n: number, one: string, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`
async function rerun(every: boolean) {
  replaying.value = true
  try {
    const result = await api.rerunItems(props.projectId, props.kind, props.runId, props.nodeId, every ? undefined : rerunChosen.value)
    toast.add({
      title: result.items ? `Sent ${plural(result.items, 'item')} to ${props.nodeLabel ?? props.nodeId} again.` : 'Nothing here could be run again.',
      description: [result.after ? `${plural(result.after, 'item')} after ${result.items === 1 ? 'it' : 'them'} replaced; the nodes after run again.` : '',
        result.skipped ? `${plural(result.skipped, 'item')} still to run, so left.` : ''].filter(Boolean).join(' ') || undefined,
      color: result.items ? 'success' : 'warning'
    })
    chosen.value = []
    emit('decided')
    await load()
  } catch (e) {
    toast.add({ title: 'It couldn\'t be run again.', description: errorText(e, ''), color: 'error' })
  } finally {
    replaying.value = false
  }
}
async function rollBack(every: boolean) {
  const count = every ? finishedCount.value : rollBackChosen.value.length
  if (!confirm(`Roll back ${plural(count, 'item')} to before ${props.nodeLabel ?? props.nodeId}, with everything after ${count === 1 ? 'it' : 'them'}? `
    + 'Records their imports created are deleted, and records they changed get their earlier values back.')) return
  replaying.value = true
  try {
    const result = await api.rollBackItems(props.projectId, props.kind, props.runId, props.nodeId, every ? undefined : rollBackChosen.value)
    const undone = [result.deleted ? `${plural(result.deleted, 'record')} deleted` : '', result.restored ? `${plural(result.restored, 'record')} restored` : '']
      .filter(Boolean).join(', ')
    toast.add({
      title: result.items ? `Rolled back ${plural(result.items, 'item')}${result.after ? ` and ${plural(result.after, 'item')} after` : ''}.` : 'Nothing here could be rolled back.',
      description: [undone ? `${undone.charAt(0).toUpperCase()}${undone.slice(1)}.` : '', ...(result.left ?? [])].filter(Boolean).join(' ') || undefined,
      color: result.items ? ((result.left?.length ?? 0) > 0 ? 'warning' : 'success') : 'warning'
    })
    chosen.value = []
    emit('decided')
    await load()
  } catch (e) {
    toast.add({ title: 'It couldn\'t be rolled back.', description: errorText(e, ''), color: 'error' })
  } finally {
    replaying.value = false
  }
}

const color = (s: WorkItemStatus) => s === 'Done' ? 'success' : s === 'Failed' ? 'error' : s === 'Review' ? 'warning'
  : s === 'Cancelled' || s === 'Skipped' || s === 'Replaced' || s === 'RolledBack' ? 'neutral' : 'info'
const statusLabel = (s: WorkItemStatus) => s === 'RolledBack' ? 'Rolled back' : s
/** A line of the values it arrived with. */
const preview = (item: PipelineRunItem) => Object.entries(item.input.values ?? {}).slice(0, 4)
  .map(([k, v]) => `${k}: ${typeof v === 'object' && v !== null ? JSON.stringify(v) : String(v)}`).join(' · ')
</script>

<template>
  <div class="run-items">
    <div class="run-items-filters">
      <button v-for="f in filters" :key="f.label" type="button" :class="['run-items-filter', { active: status === f.value }]" :aria-pressed="status === f.value"
        @click="status = f.value">{{ f.label }}</button>
    </div>
    <div v-if="canDecide && (heldCount > 0 || (replayable && finishedCount > 0))" class="run-items-act">
      <TCheckbox v-if="choosable.length" :model-value="allChosen" :label="chosen.length ? `${chosen.length} chosen` : 'Choose items'" @update:model-value="toggleAll" />
      <div v-if="heldCount > 0" class="run-items-decide" aria-label="Decide held items">
        <span class="small text-secondary">{{ heldCount }} held here{{ heldChosen.length ? ` · ${heldChosen.length} chosen` : '' }}</span>
        <TInput v-model="reason" size="sm" placeholder="Why (optional)" aria-label="Why" />
        <div class="d-flex flex-wrap gap-1">
          <TButton size="sm" color="success" icon="check" :label="`Approve ${heldChosen.length || ''}`.trim()" :disabled="!heldChosen.length || deciding" @click="decide('Approve', false)" />
          <TButton size="sm" variant="soft" color="error" icon="x" :label="`Reject ${heldChosen.length || ''}`.trim()" :disabled="!heldChosen.length || deciding" @click="decide('Reject', false)" />
          <TButton size="sm" variant="ghost" color="success" :label="`Approve all ${heldCount}`" :disabled="deciding" @click="decide('Approve', true)" />
          <TButton size="sm" variant="ghost" color="error" :label="`Reject all ${heldCount}`" :disabled="deciding" @click="decide('Reject', true)" />
        </div>
      </div>
      <div v-if="replayable && finishedCount > 0" class="run-items-replay" aria-label="Run again or roll back">
        <TButton size="sm" variant="soft" color="primary" icon="player-play" :label="`Run again ${rerunChosen.length || ''}`.trim()" :disabled="!rerunChosen.length || replaying"
          @click="rerun(false)" />
        <TButton size="sm" variant="soft" color="warning" icon="arrow-back-up" :label="`Roll back ${rollBackChosen.length || ''}`.trim()" :disabled="!rollBackChosen.length || replaying"
          @click="rollBack(false)" />
        <TButton size="sm" variant="ghost" color="primary" :label="`Run all ${finishedCount.toLocaleString()} again`" :disabled="replaying" @click="rerun(true)" />
        <TButton size="sm" variant="ghost" color="warning" label="Roll back all" :disabled="replaying" @click="rollBack(true)" />
      </div>
    </div>
    <p v-else-if="canDecide && statesDeleted" class="small text-secondary px-3 py-2 mb-0 border-bottom">
      This run's states were deleted after the time its pipeline keeps them, so its items can't be run again or rolled back.
    </p>
    <div v-if="error" class="text-danger small p-3">{{ error }}</div>
    <div v-else-if="loading && !items.length" class="text-secondary small p-3">Loading…</div>
    <div v-else-if="!items.length" class="text-secondary small p-3">No items here{{ status ? ` that are ${status}` : '' }}.</div>
    <div v-else class="run-items-list" role="list">
      <button v-for="item in items" :key="item.id" type="button" role="listitem" class="run-item" @click="emit('open', item.id)">
        <span class="d-flex align-items-center gap-2">
          <input v-if="canDecide && choosableIds.has(item.id)" type="checkbox" class="form-check-input m-0" :checked="chosen.includes(item.id)"
            :aria-label="`Choose ${item.source ? `${item.source.type} ${item.source.id}` : 'this item'}`" @click.stop="toggle(item.id)" />
          <TBadge :color="color(item.status)" variant="soft" :label="statusLabel(item.status)" />
          <span v-if="item.output && item.status === 'Done'" class="small text-secondary">{{ item.output }}</span>
          <code v-if="item.source" class="small text-truncate ms-auto">{{ item.source.type }} {{ item.source.id }}</code>
        </span>
        <span v-if="item.message" :class="['small', item.status === 'Failed' ? 'text-danger' : item.status === 'Review' ? 'text-warning' : 'text-secondary']">{{ item.message }}</span>
        <span class="small text-secondary text-truncate">{{ preview(item) }}</span>
      </button>
    </div>
    <div v-if="total > PAGE" class="run-items-pages">
      <TButton size="sm" variant="ghost" color="neutral" icon="chevron-left" aria-label="Previous page" :disabled="skip === 0 || loading" @click="skip -= PAGE; load()" />
      <span class="small text-secondary">{{ skip + 1 }}–{{ Math.min(skip + PAGE, total) }} of {{ total }}</span>
      <TButton size="sm" variant="ghost" color="neutral" icon="chevron-right" aria-label="Next page" :disabled="skip + PAGE >= total || loading" @click="skip += PAGE; load()" />
    </div>
  </div>
</template>

<style scoped>
.run-items { display: flex; flex-direction: column; min-height: 0; flex: 1 1 auto; }
.run-items-filters { display: flex; flex-wrap: wrap; gap: 0.25rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.run-items-filter { border: 1px solid var(--tblr-border-color); background: none; border-radius: 999px; padding: 0.125rem 0.5rem; font-size: 0.75rem; color: var(--tblr-body-color); }
.run-items-filter.active { border-color: var(--tblr-primary); color: var(--tblr-primary); background: var(--tblr-primary-lt, transparent); }
.run-items-act { display: flex; flex-direction: column; gap: 0.5rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color);
  background: var(--tblr-bg-surface-secondary, transparent); }
.run-items-decide { display: flex; flex-direction: column; gap: 0.375rem; }
.run-items-replay { display: flex; flex-wrap: wrap; gap: 0.25rem; }
.run-items-list { overflow-y: auto; flex: 1 1 auto; min-height: 0; }
.run-item { display: flex; flex-direction: column; gap: 0.125rem; width: 100%; padding: 0.5rem 0.75rem; border: 0; border-bottom: 1px solid var(--tblr-border-color);
  background: none; text-align: start; min-width: 0; color: var(--tblr-body-color); }
.run-item:hover { background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); }
.run-items-pages { display: flex; align-items: center; justify-content: center; gap: 0.5rem; padding: 0.25rem; border-top: 1px solid var(--tblr-border-color); }
</style>
