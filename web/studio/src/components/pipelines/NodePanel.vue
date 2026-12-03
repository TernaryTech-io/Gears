<script setup lang="ts">
// The node list, in the canvas's right nav bar: "Add a next step", by kind (External Connections,
// Map & Transform, Rules & Routing, Core, Validations, Timers & Triggers, AI), then each kind's node
// types by category. A search finds any node type. A node type is added by clicking it (beside
// the selected node) or dragging it onto the canvas. Gears' own node types are always here; a
// developer's come from the node projects in nodes/ (and any packages kept), listed once the Worker is built with them. It folds
// itself away (see the canvas's panel).
import { computed, nextTick, ref, watch } from 'vue'
import type { NodeCatalogInfo, NodeKind, NodeTypeInfo } from '../../api'

/** `serverOnly`: a workflow's list, which has only Gears' own node types (the server runs them). */
// `canAddPackage`: a Builder on Development, who can add a node package from a feed (Project-Export-Plan step 6).
const props = defineProps<{ nodeTypes: NodeTypeInfo[]; catalog: NodeCatalogInfo | null; hasWorker: boolean | null; refreshing: boolean; serverOnly?: boolean; canAddPackage?: boolean }>()
const emit = defineEmits<{ add: [key: string]; refresh: []; close: []; addPackage: [] }>()

type KindInfo = { kind: NodeKind; label: string; description: string; icon: string }
const kinds: KindInfo[] = [
  { kind: 'App', label: 'External Connections', description: 'Read or write another system: a database, an API, a connector.', icon: 'world' },
  { kind: 'Transform', label: 'Map & Transform', description: 'Convert, map and reshape the data.', icon: 'pencil' },
  { kind: 'Flow', label: 'Rules & Routing', description: 'Branch, merge, wait or check, and route by the result.', icon: 'arrows-split' },
  { kind: 'Core', label: 'Core', description: "The project's own data and files, code, and the basics.", icon: 'box' },
  { kind: 'HumanReview', label: 'Validations', description: 'Check the data, and hold items for a person to approve or correct.', icon: 'user-check' },
  { kind: 'Trigger', label: 'Timers & Triggers', description: 'Start a run when something happens, or on a schedule.', icon: 'bolt' },
  { kind: 'Ai', label: 'AI', description: 'Build agents, summarize or search documents, and more.', icon: 'sparkles' }
]
// A node type from a Worker built before kinds: by its category, as the stages had them.
const byCategory: Record<string, NodeKind> = { Extract: 'App', 'Transform & Map': 'Transform', 'Correction & Validation': 'Flow', Organize: 'Transform', Import: 'App' }
const kindOf = (t: NodeTypeInfo): NodeKind => t.kind ?? byCategory[t.category ?? ''] ?? 'App'

const filter = ref('')
const kind = ref<NodeKind | null>(null)
const search = ref<HTMLElement | null>(null)

const matches = computed(() => {
  const q = filter.value.trim().toLowerCase()
  return props.nodeTypes.filter(t => q
    ? t.name.toLowerCase().includes(q) || t.key.toLowerCase().includes(q) || (t.category ?? '').toLowerCase().includes(q) || (t.description ?? '').toLowerCase().includes(q)
    : kind.value === null || kindOf(t) === kind.value)
})
const counts = computed(() => Object.fromEntries(kinds.map(k => [k.kind, props.nodeTypes.filter(t => kindOf(t) === k.kind).length])))
/** The shown node types by category, in the stages' order, then by name. */
const groups = computed(() => {
  const by = new Map<string, NodeTypeInfo[]>()
  for (const t of matches.value) by.set(t.category ?? 'Other', [...(by.get(t.category ?? 'Other') ?? []), t])
  const stageOrder = ['Extract', 'Organize', 'Transform & Map', 'Correction & Validation', 'Import']
  const rank = (category: string) => { const i = stageOrder.indexOf(category); return i < 0 ? stageOrder.length : i }
  return [...by.entries()].sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b))
})
const listing = computed(() => filter.value.trim() !== '' || kind.value !== null)
const current = computed(() => kinds.find(k => k.kind === kind.value) ?? null)

// The node packages at the commit, and whether one waits for a Worker build to list its node types.
const packages = computed(() => props.catalog?.packages ?? [])
const unread = computed(() => packages.value.some(p => !p.read))

const customType = ref('')
function addCustom() {
  const key = customType.value.trim()
  if (!key) return
  emit('add', key)
  customType.value = ''
}
function onDrag(event: DragEvent, key: string) {
  event.dataTransfer?.setData('application/x-gears-node-type', key)
  if (event.dataTransfer) event.dataTransfer.effectAllowed = 'copy'
}
function back() {
  if (filter.value) filter.value = ''
  else kind.value = null
}
watch(filter, value => { if (value.trim()) kind.value = null })

/** Opened from the (+): back to the kinds, with the search ready. */
async function reset() {
  filter.value = ''
  kind.value = null
  await nextTick()
  search.value?.querySelector('input')?.focus()
}
defineExpose({ reset })
</script>

<template>
  <div class="node-panel">
    <div class="node-panel-header">
      <TButton v-if="listing" size="sm" variant="ghost" color="neutral" icon="chevron-left" aria-label="Back to the kinds" @click="back" />
      <h3 class="mb-0 text-truncate flex-fill">{{ current?.label ?? 'Add a next step' }}</h3>
      <TButton size="sm" variant="ghost" color="neutral" icon="x" aria-label="Close the node list" @click="emit('close')" />
    </div>
    <div ref="search" class="px-3 pb-2">
      <TInput v-model="filter" size="sm" icon="search" placeholder="Search nodes…" aria-label="Search nodes" @keydown.escape.stop="back" />
    </div>

    <div class="flex-fill overflow-auto" style="min-height: 0">
      <!-- The kinds -->
      <template v-if="!listing">
        <button v-for="k in kinds" :key="k.kind" type="button" class="node-panel-kind" :disabled="!counts[k.kind]" @click="kind = k.kind">
          <TIcon :name="k.icon" class="node-panel-kind-icon" />
          <span class="flex-fill" style="min-width: 0">
            <span class="d-block fw-medium">{{ k.label }}</span>
            <span class="d-block small text-secondary">{{ counts[k.kind] ? k.description : 'None yet.' }}</span>
          </span>
          <TIcon v-if="counts[k.kind]" name="chevron-right" class="text-secondary" />
        </button>
      </template>

      <!-- A kind's node types, or what the search found -->
      <template v-else>
        <p v-if="current" class="small text-secondary px-3 mb-1">{{ current.description }}</p>
        <template v-for="[category, types] in groups" :key="category">
          <div class="node-panel-heading">{{ category }}</div>
          <button v-for="t in types" :key="t.key" type="button" class="node-panel-item" draggable="true" :title="t.key"
            @dragstart="onDrag($event, t.key)" @click="emit('add', t.key)">
            <TIcon :name="t.gather === 'Item' ? 'box' : 'hourglass'" class="text-secondary flex-shrink-0" />
            <span class="flex-fill" style="min-width: 0">
              <span class="d-block text-truncate">{{ t.name }}</span>
              <span v-if="t.description" class="d-block small text-secondary node-panel-description">{{ t.description }}</span>
              <span v-if="t.integration" class="d-block small text-secondary text-truncate" :title="`Part of the ${t.integration} integration`"><TIcon name="plug-connected" class="me-1" />{{ t.integration }}</span>
              <span v-if="t.package" class="d-block small text-secondary text-truncate"><TIcon name="package" class="me-1" />{{ t.package }}</span>
            </span>
          </button>
        </template>
        <p v-if="!groups.length" class="p-3 small text-secondary mb-0">No node types match.</p>
      </template>
    </div>

    <div class="p-3 border-top vstack gap-2">
      <div v-if="serverOnly" class="small text-secondary">Workflows run on the Gears server, with Gears' own node types.</div>
      <div v-else class="small text-secondary">
        <template v-if="packages.length">
          <div class="mb-1">Packages kept in <code>.gears/nodes</code>:</div>
          <ul class="list-unstyled mb-1">
            <li v-for="p in packages" :key="p.id" class="d-flex align-items-baseline gap-1">
              <TIcon name="package" class="flex-shrink-0" />
              <span class="text-truncate"><span class="text-body">{{ p.id }}</span> {{ p.version }}</span>
              <span class="ms-auto flex-shrink-0">{{ p.read ? `${p.nodeTypes.length} node type${p.nodeTypes.length === 1 ? '' : 's'}` : 'not read yet' }}</span>
            </li>
          </ul>
          <template v-if="unread">A package the Worker hasn't been built with yet: read them to list its node types.{{ ' ' }}</template>
        </template>
        <template v-else-if="hasWorker === false">Your own node types come from node projects, once the project's model is saved.</template>
        <template v-else>Your own node types come from node projects in <code>nodes/</code>: <code>gears nodes new</code> in a clone, then <code>gears push</code>. Once the Worker is built with them, they're listed here.{{ ' ' }}</template>
        <TButton v-if="hasWorker && (unread || catalog?.complete === false)" size="sm" variant="link" class="p-0 align-baseline" :loading="refreshing" label="Read them" @click="emit('refresh')" />
        <div v-if="canAddPackage && hasWorker !== false" class="mt-1">
          <TButton size="sm" variant="link" class="p-0 align-baseline" icon="package" label="Add a node package…" @click="emit('addPackage')" />
        </div>
      </div>
      <div v-if="!serverOnly" class="d-flex gap-1">
        <TInput v-model="customType" size="sm" placeholder="Add by a node type's key" aria-label="Node type key" class="flex-fill" @keydown.enter="addCustom" />
        <TButton size="sm" color="neutral" icon="plus" aria-label="Add the node" :disabled="!customType.trim()" @click="addCustom" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.node-panel { display: flex; flex-direction: column; height: 100%; min-height: 0; }
.node-panel-header { display: flex; align-items: center; gap: 0.25rem; padding: 0.75rem 0.75rem 0.5rem 1rem; }
.node-panel-kind { display: flex; align-items: center; gap: 0.75rem; width: 100%; padding: 0.625rem 1rem; border: 0; background: none; text-align: start; color: var(--tblr-body-color); }
.node-panel-kind:hover:not(:disabled) { background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); }
.node-panel-kind:disabled { opacity: 0.55; cursor: default; }
.node-panel-kind-icon { font-size: 1.25rem; color: var(--tblr-secondary); flex-shrink: 0; }
.node-panel-heading { padding: 0.75rem 1rem 0.25rem; font-size: 0.6875rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary); }
.node-panel-item { display: flex; align-items: flex-start; gap: 0.625rem; width: 100%; padding: 0.5rem 1rem; border: 0; background: none; text-align: start;
  font-size: 0.8125rem; color: var(--tblr-body-color); cursor: grab; }
.node-panel-item:hover { background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); }
.node-panel-item :deep(.ti) { margin-top: 0.125rem; }
.node-panel-description { display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
</style>
