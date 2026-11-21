<script setup lang="ts">
// A node's items in a pipeline run (A5): filtered by status, a page at a time, each with how it
// went and the values it arrived with. Choosing one opens its path (ItemPath). Held items can be
// checked and approved or rejected together, or every one held at the node (decision 35).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentSlug, type HeldRequest, type PipelineRunItem, type WorkItemStatus } from '../../api'

const props = defineProps<{
  projectId: string; kind: EnvironmentSlug; runId: string; nodeId: string
  /** The node's items by status, from the run's counts. */
  counts: { status: WorkItemStatus; count: number }[]
  /** Bumped when the run's counts are read again, so the page is too. */
  version?: number
  /** Whether the viewer may decide held items. */
  canDecide?: boolean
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
  ...props.counts.filter(c => c.count > 0).map(c => ({ label: `${c.status} · ${c.count}`, value: c.status as WorkItemStatus | null }))])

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

// ---- Held items: choose some, or all held here ----
const chosen = ref<string[]>([])
watch(() => [props.runId, props.nodeId, status.value, skip.value], () => { chosen.value = [] })
const heldCount = computed(() => props.counts.find(c => c.status === 'Review')?.count ?? 0)
const heldShown = computed(() => items.value.filter(i => i.status === 'Review'))
const allChosen = computed(() => heldShown.value.length > 0 && heldShown.value.every(i => chosen.value.includes(i.id)))
function toggleAll() {
  chosen.value = allChosen.value ? [] : heldShown.value.map(i => i.id)
}
function toggle(id: string) {
  chosen.value = chosen.value.includes(id) ? chosen.value.filter(x => x !== id) : [...chosen.value, id]
}
const reason = ref('')
const deciding = ref(false)
async function decide(decision: HeldRequest['decision'], every: boolean) {
  deciding.value = true
  try {
    const result = await api.decideHeld(props.projectId, props.kind, props.runId, {
      decision, reason: reason.value.trim() || undefined, ...(every ? { node: props.nodeId } : { items: chosen.value })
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

const color = (s: WorkItemStatus) => s === 'Done' ? 'success' : s === 'Failed' ? 'error' : s === 'Review' ? 'warning' : s === 'Cancelled' || s === 'Skipped' ? 'neutral' : 'info'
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
    <div v-if="canDecide && heldCount > 0" class="run-items-decide" aria-label="Decide held items">
      <div class="d-flex align-items-center gap-2">
        <TCheckbox v-if="heldShown.length" :model-value="allChosen" :label="chosen.length ? `${chosen.length} chosen` : 'Choose the held ones'" @update:model-value="toggleAll" />
        <span v-else class="small text-secondary">{{ heldCount }} held here</span>
      </div>
      <TInput v-model="reason" size="sm" placeholder="Why (optional)" aria-label="Why" />
      <div class="d-flex flex-wrap gap-1">
        <TButton size="sm" color="success" icon="check" :label="`Approve ${chosen.length || ''}`.trim()" :disabled="!chosen.length || deciding" @click="decide('Approve', false)" />
        <TButton size="sm" variant="soft" color="error" icon="x" :label="`Reject ${chosen.length || ''}`.trim()" :disabled="!chosen.length || deciding" @click="decide('Reject', false)" />
        <TButton size="sm" variant="ghost" color="success" :label="`Approve all ${heldCount}`" :disabled="deciding" @click="decide('Approve', true)" />
        <TButton size="sm" variant="ghost" color="error" :label="`Reject all ${heldCount}`" :disabled="deciding" @click="decide('Reject', true)" />
      </div>
    </div>
    <div v-if="error" class="text-danger small p-3">{{ error }}</div>
    <div v-else-if="loading && !items.length" class="text-secondary small p-3">Loading…</div>
    <div v-else-if="!items.length" class="text-secondary small p-3">No items here{{ status ? ` that are ${status}` : '' }}.</div>
    <div v-else class="run-items-list" role="list">
      <button v-for="item in items" :key="item.id" type="button" role="listitem" class="run-item" @click="emit('open', item.id)">
        <span class="d-flex align-items-center gap-2">
          <input v-if="canDecide && item.status === 'Review'" type="checkbox" class="form-check-input m-0" :checked="chosen.includes(item.id)"
            :aria-label="`Choose ${item.source ? `${item.source.type} ${item.source.id}` : 'this item'}`" @click.stop="toggle(item.id)" />
          <TBadge :color="color(item.status)" variant="soft" :label="item.status" />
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
.run-items-decide { display: flex; flex-direction: column; gap: 0.375rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color);
  background: var(--tblr-bg-surface-secondary, transparent); }
.run-items-list { overflow-y: auto; flex: 1 1 auto; min-height: 0; }
.run-item { display: flex; flex-direction: column; gap: 0.125rem; width: 100%; padding: 0.5rem 0.75rem; border: 0; border-bottom: 1px solid var(--tblr-border-color);
  background: none; text-align: start; min-width: 0; color: var(--tblr-body-color); }
.run-item:hover { background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); }
.run-items-pages { display: flex; align-items: center; justify-content: center; gap: 0.5rem; padding: 0.25rem; border-top: 1px solid var(--tblr-border-color); }
</style>
