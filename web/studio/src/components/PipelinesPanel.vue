<script setup lang="ts">
// Automation › Pipelines: the project's pipelines (.gears/pipelines/{name}.json) on a canvas. The
// side panel lists them (and hides); the work area is the canvas, with the right nav bar beside
// it: the node list (Gears' own node types, and the Worker's once it's built), which folds itself
// away, and the pipeline's own settings. The Studio's menu folds while it's open. A node opens in
// the node modal (double-click, or Enter on the selected one), where Execute step runs it on the
// server over what the steps before it sent: their last executions are kept until another
// pipeline is opened, and the canvas shows each executed node's counts. Builders draw them on Development, where each save is a commit
// (no build needed: the Worker reads them when it next starts); other environments show the
// pipelines at their commit, read-only. A save is refused when the file would be broken (a bad
// name, two nodes with one id, a connection to nowhere); node types the Worker doesn't have yet
// are reported on the nodes but saved, so a pipeline can be drawn before its code is written.
// While it's drawn, it's checked as it changes (against the Worker's node types); Ctrl+S saves,
// Ctrl+Z and Ctrl+Shift+Z (or Ctrl+Y) undo and redo outside the text fields, Escape lets go of
// the selected node, and Tidy up lays the nodes out again.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useToast, type PanelListItem } from '@ternarytech-io/gears-ui'
import {
  api, errorText,
  type NodeCatalogInfo, type PipelineChoices, type StepState, type PipelineDefinition, type PipelineIssue, type PipelineSet
} from '../api'
import { environmentName, session } from '../session'
import PipelineCanvas from './pipelines/PipelineCanvas.vue'
import PipelineInspector from './pipelines/PipelineInspector.vue'
import NodePanel from './pipelines/NodePanel.vue'
import NodeModal, { type Execution, type StepInput } from './pipelines/NodeModal.vue'
import type { PipelineNodeData } from './pipelines/PipelineNodeCard.vue'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const set = ref<PipelineSet | null>(null)
const catalog = ref<NodeCatalogInfo | null>(null)
/** What settings pick from (models, shapes, data sources, files): read once the pipelines are. */
const choices = ref<PipelineChoices>({ models: [], dataSources: [], files: [], converters: [] })
async function loadChoices() {
  const [model, files, converters] = await Promise.all([
    api.model(props.projectId).catch(() => null),
    props.canEdit ? api.files(props.projectId, 'development').catch(() => []) : Promise.resolve([]),
    api.converters(props.projectId).then(c => c.converters).catch(() => [])
  ])
  choices.value = {
    models: model?.document.models ?? [],
    dataSources: (model?.document.dataSources ?? []).map(s => ({ name: s.name, kind: s.kind })),
    files: [...new Set(files.map(f => f.fileName))].sort(),
    converters: converters.map(c => ({ name: c.name, output: c.output }))
  }
}
/** Whether the project has a Worker (where node types are written); null until read. */
const hasWorker = ref<boolean | null>(null)
const chosen = ref<string | null>(null)
/** The pipeline as it was read or saved, and the copy being edited. */
const loaded = ref<PipelineDefinition | null>(null)
const pipeline = ref<PipelineDefinition | null>(null)
/** null while the chosen pipeline is a new one that hasn't been saved. */
const savedName = ref<string | null>(null)
const issues = ref<PipelineIssue[]>([])
const selected = ref<string | null>(null)
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const canvas = ref<InstanceType<typeof PipelineCanvas> | null>(null)

const isDevelopment = computed(() => session.environment === 'development')
const readOnly = computed(() => !props.canEdit || !isDevelopment.value)
const environment = computed(() => environmentName(session.environment))
const nodeTypes = computed(() => catalog.value?.nodeTypes ?? [])
const dirty = computed(() => !!pipeline.value && (savedName.value === null || JSON.stringify(pipeline.value) !== JSON.stringify(loaded.value)))
const copy = <T,>(value: T): T => JSON.parse(JSON.stringify(value))
const kind = () => isDevelopment.value ? undefined : session.environment

const items = computed<PanelListItem[]>(() => [
  ...(pipeline.value && savedName.value === null ? [{ value: '', label: pipeline.value.name || 'New pipeline', icon: 'route-2', trailing: 'new' }] : []),
  ...(set.value?.pipelines ?? []).map(p => ({
    value: p.name, label: p.name, icon: 'route-2', title: p.description ?? undefined,
    trailing: p.name === savedName.value && dirty.value ? 'edited' : `${p.nodes}`,
    invalid: catalog.value?.pipelines.find(c => c.name === p.name)?.issues.some(i => i.severity === 'Error')
  }))
])

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [pipelines, nodes] = await Promise.all([api.pipelines(props.projectId, kind()), api.nodes(props.projectId, kind()).catch(() => null)])
    set.value = pipelines
    catalog.value = nodes
    hasWorker.value = await api.projectWorker(props.projectId).then(w => w.hasWorker).catch(() => null)
    loadChoices()
    const keep = chosen.value && pipelines.pipelines.some(p => p.name === chosen.value) ? chosen.value : pipelines.pipelines[0]?.name ?? null
    // A new pipeline started while they were read stays open.
    if (pipeline.value && savedName.value === null) return
    if (keep) await open(keep, true)
    else close()
  } catch (e) {
    error.value = errorText(e, 'The pipelines couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [props.projectId, session.environment], load, { immediate: true })

function close() {
  forgetExecutions()
  chosen.value = null
  loaded.value = pipeline.value = null
  savedName.value = null
  issues.value = []
  selected.value = null
}

async function open(name: string, force = false) {
  if (!name) return // the unsaved one, already open
  if (!force && name === chosen.value) return
  if (!force && dirty.value && !confirm(`Discard the changes to ${pipeline.value?.name || 'the new pipeline'}?`)) return
  try {
    const state = await api.pipeline(props.projectId, name, kind())
    if (name !== chosen.value) forgetExecutions()
    chosen.value = name
    loaded.value = state.pipeline
    pipeline.value = copy(state.pipeline)
    savedName.value = state.pipeline.name
    issues.value = state.issues
    selected.value = null
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be read.`)
  }
}

// A new pipeline is an open canvas: stages are for those that want them (the inspector adds them),
// and a pipeline's stages can as well be pipelines of their own.
function create() {
  if (dirty.value && !confirm(`Discard the changes to ${pipeline.value?.name || 'the new pipeline'}?`)) return
  let n = 1
  while (set.value?.pipelines.some(p => p.name.toLowerCase() === `pipeline-${n}`)) n++
  forgetExecutions()
  chosen.value = ''
  loaded.value = null
  pipeline.value = { name: `pipeline-${n}`, description: null, stages: [], nodes: [], connections: [] }
  savedName.value = null
  issues.value = []
  selected.value = null
}

async function save() {
  if (!pipeline.value) return
  busy.value = true
  error.value = ''
  try {
    const state = savedName.value === null
      ? await api.createPipeline(props.projectId, pipeline.value)
      : await api.savePipeline(props.projectId, savedName.value, pipeline.value)
    set.value = await api.pipelines(props.projectId)
    chosen.value = state.pipeline.name
    loaded.value = state.pipeline
    pipeline.value = copy(state.pipeline)
    savedName.value = state.pipeline.name
    issues.value = state.issues
    const errors = state.issues.filter(i => i.severity === 'Error').length
    toast.add(errors
      ? { title: `Saved ${state.pipeline.name}, with ${errors} ${errors === 1 ? 'problem' : 'problems'} to fix before it runs.`, color: 'warning' }
      : { title: `Saved ${state.pipeline.name}.`, color: 'success' })
  } catch (e) {
    // A refused save: show why on the canvas.
    issues.value = await api.checkPipeline(props.projectId, pipeline.value).catch(() => issues.value)
    error.value = errorText(e, 'The pipeline couldn\'t be saved.')
  } finally {
    busy.value = false
  }
}

function discard() {
  if (savedName.value === null) {
    const first = set.value?.pipelines[0]?.name
    close()
    if (first) open(first, true)
    return
  }
  pipeline.value = copy(loaded.value)
  issues.value = []
  selected.value = null
  open(savedName.value, true)
}

async function remove() {
  if (!pipeline.value || savedName.value === null) return discard()
  if (!confirm(`Delete the pipeline ${savedName.value}? It's removed from Development in a commit; other environments keep theirs until it's promoted.`)) return
  busy.value = true
  try {
    await api.deletePipeline(props.projectId, savedName.value)
    toast.add({ title: `Deleted ${savedName.value}.`, color: 'success' })
    chosen.value = null
    await load()
  } catch (e) {
    error.value = errorText(e, 'The pipeline couldn\'t be deleted.')
  } finally {
    busy.value = false
  }
}

/** Builds the Worker at the head of Development and reads its node types again. */
const refreshing = ref(false)
async function refreshCatalog() {
  refreshing.value = true
  try {
    let { run } = await api.refreshNodes(props.projectId)
    while (run.status === 'Queued' || run.status === 'Running') {
      await new Promise(resolve => setTimeout(resolve, 1500))
      run = await api.build(props.projectId, run.id)
    }
    if (run.status === 'Failed') {
      error.value = "The Worker's build failed. Its log is in Environment › History."
      return
    }
    catalog.value = await api.nodes(props.projectId, kind())
    if (pipeline.value) issues.value = await api.checkPipeline(props.projectId, pipeline.value)
    toast.add({ title: 'Read the node types again.', color: 'success' })
  } catch (e) {
    error.value = errorText(e, "The node types couldn't be read.")
  } finally {
    refreshing.value = false
  }
}

// ---- Undo and redo: snapshots of the pipeline, taken when it stops changing for a moment ----
const undoStack = ref<string[]>([])
const redoStack = ref<string[]>([])
let last = ''
let restoring = false
let recordTimer: ReturnType<typeof setTimeout> | undefined
function record() {
  clearTimeout(recordTimer)
  if (!pipeline.value) return
  const now = JSON.stringify(pipeline.value)
  if (now === last) return
  undoStack.value.push(last)
  if (undoStack.value.length > 100) undoStack.value.shift()
  redoStack.value = []
  last = now
}
function restore(from: string[], to: string[]) {
  record()
  const snapshot = from.pop()
  if (snapshot === undefined) return
  to.push(last)
  restoring = true
  pipeline.value = JSON.parse(snapshot)
  if (selected.value && !pipeline.value!.nodes.some(n => n.id === selected.value)) selected.value = null
}
const undo = () => restore(undoStack.value, redoStack.value)
const redo = () => restore(redoStack.value, undoStack.value)

// ---- Checks as it's drawn (on Development, against the Worker's node types) ----
let checkTimer: ReturnType<typeof setTimeout> | undefined
let checkRun = 0
function checkSoon() {
  clearTimeout(checkTimer)
  if (!isDevelopment.value || !pipeline.value) return
  checkTimer = setTimeout(async () => {
    const run = ++checkRun
    const drawn = pipeline.value
    if (!drawn) return
    try {
      const found = await api.checkPipeline(props.projectId, drawn)
      if (run === checkRun && drawn === pipeline.value) issues.value = found
    } catch { /* the next change checks again */ }
  }, 500)
}

watch(pipeline, (value, previous) => {
  if (value !== previous) {
    // Another pipeline (opened, new or saved), or a snapshot put back.
    if (!restoring) { undoStack.value = []; redoStack.value = [] }
    else checkSoon()
    restoring = false
    last = value ? JSON.stringify(value) : ''
    return
  }
  clearTimeout(recordTimer)
  recordTimer = setTimeout(record, 350)
  checkSoon()
}, { deep: true })

// ---- Problems: listed under the header; each one shows its node ----
const showProblems = ref(false)
const nodeOf = (issue: PipelineIssue) => /^nodes\[(.+?)\]/.exec(issue.path)?.[1]
const connectionOf = (issue: PipelineIssue) => {
  const index = /^connections\[(\d+)\]/.exec(issue.path)?.[1]
  return index === undefined ? undefined : pipeline.value?.connections[Number(index)]
}
function goTo(issue: PipelineIssue) {
  const id = nodeOf(issue) ?? connectionOf(issue)?.from
  if (id) canvas.value?.focus(id)
  else selected.value = null
}
const where = (issue: PipelineIssue) => {
  const c = connectionOf(issue)
  return nodeOf(issue) ?? (c ? `${c.from} → ${c.to}` : 'Pipeline')
}

// ---- Keys ----
const typing = (target: EventTarget | null) => target instanceof HTMLElement && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))
function onKey(event: KeyboardEvent) {
  if (!pipeline.value) return
  const mod = event.ctrlKey || event.metaKey
  const key = event.key.toLowerCase()
  if (mod && key === 's') {
    event.preventDefault()
    if (!readOnly.value && dirty.value && !busy.value) save()
  } else if (modalOpen.value) {
    // The node modal has the keys.
  } else if (key === 'enter' && !mod && !typing(event.target) && selected.value) {
    event.preventDefault()
    openNode(selected.value)
  } else if (mod && !readOnly.value && !typing(event.target) && (key === 'z' || key === 'y')) {
    event.preventDefault()
    if (key === 'y' || event.shiftKey) redo()
    else undo()
  } else if (key.startsWith('arrow') && !mod && !readOnly.value && !typing(event.target) && selected.value) {
    // The selected node moves: 8 pixels, or 40 with Shift.
    event.preventDefault()
    const step = event.shiftKey ? 40 : 8
    const [dx, dy] = { arrowleft: [-step, 0], arrowright: [step, 0], arrowup: [0, -step], arrowdown: [0, step] }[key] ?? [0, 0]
    canvas.value?.nudge(dx, dy)
  } else if (key === 'escape' && canvas.value?.cancel()) {
    // Stopped drawing a group, or renaming one.
  } else if (key === 'escape' && !typing(event.target) && nodesOpen.value && !nodesPinned.value) {
    nodesOpen.value = false
  } else if (key === 'escape' && !typing(event.target) && selected.value) {
    selected.value = null
  } else if (key === 'n' && !mod && !readOnly.value && !typing(event.target)) {
    // N opens the node list, as the (+) does.
    event.preventDefault()
    openNodes()
  }
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKey)
  clearTimeout(recordTimer)
  clearTimeout(checkTimer)
})

// ---- The right nav bar: the node list (over the canvas, folding itself away) and the inspector ----
const nodesOpen = ref(false)
/** Kept open: it doesn't fold after a node is added or the pointer leaves it. */
const nodesPinned = ref(false)
const nodePanel = ref<InstanceType<typeof NodePanel> | null>(null)
/** The pipeline's own settings (name, description, stages), beside the canvas. */
const inspectorOpen = ref(false)
let foldTimer: ReturnType<typeof setTimeout> | undefined
function openNodes() {
  clearTimeout(foldTimer)
  if (readOnly.value) return
  nodesOpen.value = true
  nodePanel.value?.reset()
}
function toggleNodes() {
  if (nodesOpen.value) nodesOpen.value = false
  else openNodes()
}
/** Folds after the pointer has left it a moment, unless it's pinned or being typed in. */
function foldSoon() {
  clearTimeout(foldTimer)
  if (nodesPinned.value) return
  foldTimer = setTimeout(() => {
    const panel = document.querySelector('.pipeline-nodes')
    if (!nodesPinned.value && !(panel && panel.contains(document.activeElement) && document.activeElement?.tagName === 'INPUT')) nodesOpen.value = false
  }, 700)
}
const holdOpen = () => clearTimeout(foldTimer)
function addNode(key: string) {
  canvas.value?.add(key)
  if (!nodesPinned.value) nodesOpen.value = false
}

// ---- The node modal, and Execute step ----
const modalOpen = ref(false)
const modalNode = ref<string | null>(null)
const executions = ref<Record<string, Execution>>({})
/** A first step's starting values, as JSON, by node. */
const samples = ref<Record<string, string>>({})
const running = ref<string | null>(null)
function openNode(id: string) {
  modalNode.value = id
  selected.value = id
  modalOpen.value = true
}
function forgetExecutions() {
  executions.value = {}
  samples.value = {}
  modalOpen.value = false
}
const parentsOf = (id: string) => pipeline.value?.connections.filter(c => c.to === id) ?? []
const nodeLabel = (id: string) => {
  const n = pipeline.value?.nodes.find(x => x.id === id)
  return n?.name || nodeTypes.value.find(t => t.key.toLowerCase() === n?.type.toLowerCase())?.name || n?.type || id
}
/** What a connection brought from its node's last execution; null when it hasn't been executed. */
function itemsFrom(c: { from: string; output: string }) {
  const done = executions.value[c.from]
  return done ? done.result.items.filter(i => (i.output ?? '').toLowerCase() === c.output.toLowerCase()).map(i => ({ output: i.output, state: i.state })) : null
}
function sampleStates(id: string): StepState[] {
  const text = samples.value[id]?.trim()
  if (!text) return []
  const parsed = JSON.parse(text)
  return (Array.isArray(parsed) ? parsed : [parsed]).map(values => ({ values }))
}
/** A node's input: its sample values for a first step, else what its connections brought (null until they've all been executed). */
function inputsOf(id: string): StepState[] | null {
  const parents = parentsOf(id)
  if (!parents.length) return sampleStates(id)
  const items = parents.map(itemsFrom)
  return items.some(i => i === null) ? null : items.flatMap(i => i!.map(x => x.state))
}
const modalInput = computed<StepInput | null>(() => {
  const id = modalNode.value
  if (!id || !pipeline.value) return null
  const parents = parentsOf(id)
  return parents.length
    ? { kind: 'from', sources: parents.map(c => ({ id: c.from, label: nodeLabel(c.from), output: c.output, items: itemsFrom(c) })) }
    : { kind: 'first' }
})
/** Executes a node on the server over its input, executing the steps before it first when they haven't been. */
async function execute(id: string, depth = 0) {
  if (!pipeline.value || depth > 25) return
  let inputs = inputsOf(id)
  if (inputs === null) {
    for (const c of parentsOf(id))
      if (!executions.value[c.from]) await execute(c.from, depth + 1)
    inputs = inputsOf(id)
    if (inputs === null) return // one before it couldn't be executed
  }
  running.value = id
  try {
    const result = await api.executeStep(props.projectId, pipeline.value, id, inputs)
    const node = pipeline.value.nodes.find(n => n.id === id)
    executions.value = { ...executions.value, [id]: { result, settings: JSON.stringify(node?.settings ?? {}), at: Date.now() } }
  } catch (e) {
    toast.add({ title: `${nodeLabel(id)} couldn't be executed.`, description: errorText(e, 'Execute step failed.'), color: 'error' })
  } finally {
    running.value = null
  }
}
/** Each executed node's counts and how it went, for the canvas. */
const ran = computed(() => {
  const result: Record<string, PipelineNodeData['ran']> = {}
  for (const [id, done] of Object.entries(executions.value)) {
    const node = pipeline.value?.nodes.find(n => n.id === id)
    if (!node) continue
    const counts: Record<string, number> = {}
    for (const item of done.result.items) counts[item.output ?? ''] = (counts[item.output ?? ''] ?? 0) + 1
    const outcomes = done.result.outcomes.map(o => o.outcome)
    result[id] = {
      counts, stale: done.settings !== JSON.stringify(node.settings),
      status: outcomes.includes('Failure') ? 'failed' : outcomes.includes('Review') ? 'review' : 'ok'
    }
  }
  return result
})
function removeFromModal(id: string) {
  modalOpen.value = false
  canvas.value?.removeNode(id)
}
onBeforeUnmount(() => clearTimeout(foldTimer))
const errorCount = computed(() => issues.value.filter(i => i.severity === 'Error').length)
const warningCount = computed(() => issues.value.filter(i => i.severity === 'Warning').length)
const problemLabel = computed(() => [
  errorCount.value ? `${errorCount.value} ${errorCount.value === 1 ? 'problem' : 'problems'}` : '',
  warningCount.value ? `${warningCount.value} ${warningCount.value === 1 ? 'warning' : 'warnings'}` : ''
].filter(Boolean).join(', '))
</script>

<template>
  <Teleport defer to="#project-actions">
    <template v-if="pipeline && !readOnly">
      <span class="small text-secondary text-nowrap d-none d-md-inline">{{ dirty ? 'Unsaved changes' : 'Saved' }}</span>
      <TButton color="neutral" icon="arrow-back-up" label="Discard" :disabled="!dirty || busy" @click="discard" />
      <TButton icon="device-floppy" label="Save" :loading="busy" :disabled="!dirty" @click="save" />
    </template>
  </Teleport>

  <TSectionLayout title="Pipelines">
    <template #panel-actions>
      <TTooltip v-if="canEdit && isDevelopment" text="New pipeline">
        <TButton icon="plus" size="sm" color="neutral" variant="ghost" aria-label="New pipeline" @click="create" />
      </TTooltip>
    </template>
    <template #panel>
      <TPanelList :model-value="chosen ?? undefined" :items="items" :empty="loading ? 'Loading…' : 'No pipelines yet.'" @update:model-value="v => open(v as string)" />
      <div v-if="set?.unreadable.length" class="p-3 vstack gap-2">
        <TAlert v-for="u in set.unreadable" :key="u.file" color="error" :title="`${u.file} isn't a pipeline.`" :description="u.error" class="mb-0" />
      </div>
    </template>

    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0 flex-shrink-0" @close="error = ''" />
    <TAlert v-if="!isDevelopment && set" color="info" class="mb-0 flex-shrink-0" icon="eye"
      :title="`The pipelines of ${environment}, at its commit.`"
      description="They're read-only here: draw them on Development, then promote them with the project's files." />

    <TCard v-if="!pipeline && !loading" class="mb-0">
      <TEmpty icon="route-2" title="No pipelines yet"
        description="A pipeline moves records in bulk, stage by stage: extract them, organize, transform and map, correct and validate, then import them to their target. Its nodes run in the project's Worker.">
        <TButton v-if="canEdit && isDevelopment" icon="plus" label="New pipeline" @click="create" />
      </TEmpty>
    </TCard>

    <TCard v-else-if="pipeline" flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
      <template #header>
        <div style="min-width: 0">
          <h3 class="card-title font-monospace text-truncate">{{ pipeline.name || 'Unnamed' }}</h3>
          <div v-if="pipeline.description" class="small text-secondary text-truncate">{{ pipeline.description }}</div>
        </div>
      </template>
      <template #actions>
        <TButton v-if="issues.length" size="sm" variant="soft" :color="errorCount ? 'error' : 'warning'" :icon="errorCount ? 'alert-circle' : 'alert-triangle'"
          :trailing-icon="showProblems ? 'chevron-up' : 'chevron-down'" :aria-expanded="showProblems" :label="problemLabel"
          @click="showProblems = !showProblems" />
        <TBadge v-if="readOnly" color="neutral" icon="lock" label="Read-only" />
        <template v-if="!readOnly">
          <TTooltip text="Undo (Ctrl+Z)">
            <TButton size="sm" variant="ghost" color="neutral" icon="corner-up-left" aria-label="Undo" :disabled="!undoStack.length && !dirty" @click="undo" />
          </TTooltip>
          <TTooltip text="Redo (Ctrl+Shift+Z)">
            <TButton size="sm" variant="ghost" color="neutral" icon="corner-up-right" aria-label="Redo" :disabled="!redoStack.length" @click="redo" />
          </TTooltip>
          <TTooltip text="Lay the nodes out again, in the order items reach them">
            <TButton size="sm" variant="ghost" color="neutral" icon="layout-grid" label="Tidy up" :disabled="!pipeline.nodes.length" @click="canvas?.tidy()" />
          </TTooltip>
          <TTooltip text="Draw a group around nodes: a labelled divider, only for looks">
            <TButton size="sm" variant="ghost" color="neutral" icon="square-dashed" label="Group" @click="canvas?.startGroup()" />
          </TTooltip>
        </template>
        <TTooltip text="Show the nodes">
          <TButton size="sm" variant="ghost" color="neutral" icon="focus-centered" aria-label="Show the nodes" @click="canvas?.fit()" />
        </TTooltip>
        <TTooltip v-if="pipeline.stages.length" text="Show every stage">
          <TButton size="sm" variant="ghost" color="neutral" icon="arrows-maximize" aria-label="Show every stage" @click="canvas?.fitAll()" />
        </TTooltip>
        <TButton v-if="!readOnly" size="sm" variant="ghost" color="error" icon="trash" :label="savedName === null ? 'Remove' : 'Delete'" :disabled="busy" @click="remove" />
      </template>

      <div v-if="showProblems && issues.length" class="pipeline-problems border-bottom" role="list" aria-label="Problems">
        <button v-for="(issue, i) in issues" :key="i" type="button" role="listitem" class="pipeline-problem" @click="goTo(issue)">
          <TIcon :name="issue.severity === 'Error' ? 'alert-circle' : 'alert-triangle'" :class="issue.severity === 'Error' ? 'text-danger' : 'text-warning'" />
          <code class="text-secondary">{{ where(issue) }}</code>
          <span class="text-truncate">{{ issue.message }}</span>
        </button>
      </div>

      <div class="pipeline-work">
        <div class="pipeline-stage">
          <PipelineCanvas ref="canvas" :key="`${savedName ?? 'new'}`" v-model:selected="selected" :pipeline="pipeline" :node-types="nodeTypes" :issues="issues" :read-only="readOnly"
            :ran="ran" @open-nodes="openNodes" @open-node="openNode" />
          <!-- The node list: over the canvas's right edge, folding itself away -->
          <aside v-if="!readOnly" v-show="nodesOpen" class="pipeline-nodes" aria-label="Node types" @mouseenter="holdOpen" @mouseleave="foldSoon">
            <NodePanel ref="nodePanel" :node-types="nodeTypes" :catalog="catalog" :has-worker="hasWorker" :refreshing="refreshing"
              @add="addNode" @refresh="refreshCatalog" @close="nodesOpen = false" />
          </aside>
        </div>
        <PipelineInspector v-show="inspectorOpen" :pipeline="pipeline" :node="null" :node-types="nodeTypes" :issues="issues" :read-only="readOnly" :choices="choices" :project-id="projectId" />
        <!-- The right nav bar -->
        <nav class="pipeline-rail" aria-label="Canvas panels">
          <TTooltip v-if="!readOnly" text="Nodes (N)" placement="start">
            <TButton size="sm" :variant="nodesOpen ? 'soft' : 'ghost'" :color="nodesOpen ? 'primary' : 'neutral'" icon="components" aria-label="Nodes" :aria-pressed="nodesOpen" @click="toggleNodes" />
          </TTooltip>
          <TTooltip v-if="!readOnly && nodesOpen" :text="nodesPinned ? 'Let the node list fold away' : 'Keep the node list open'" placement="start">
            <TButton size="sm" variant="ghost" :color="nodesPinned ? 'primary' : 'neutral'" :icon="nodesPinned ? 'pinned' : 'pin'" :aria-label="nodesPinned ? 'Unpin the node list' : 'Pin the node list'" :aria-pressed="nodesPinned"
              @click="nodesPinned = !nodesPinned" />
          </TTooltip>
          <TTooltip :text="inspectorOpen ? 'Hide the pipeline\'s settings' : 'The pipeline\'s settings: name, description, stages'" placement="start">
            <TButton size="sm" :variant="inspectorOpen ? 'soft' : 'ghost'" :color="inspectorOpen ? 'primary' : 'neutral'" icon="adjustments-horizontal" aria-label="Pipeline settings" :aria-pressed="inspectorOpen"
              @click="inspectorOpen = !inspectorOpen" />
          </TTooltip>
        </nav>
      </div>
      <NodeModal v-model:open="modalOpen" :pipeline="pipeline" :node-id="modalNode" :node-types="nodeTypes" :issues="issues" :read-only="readOnly"
        :choices="choices" :project-id="projectId" :executions="executions" :running="running" :input="modalInput"
        :sample="modalNode ? samples[modalNode] ?? '' : ''" @update:sample="v => modalNode && (samples[modalNode] = v)"
        @execute="id => execute(id)" @remove="removeFromModal" />
    </TCard>
  </TSectionLayout>
</template>

<style scoped>
.pipeline-work { display: flex; flex: 1 1 auto; min-height: 0; }
.pipeline-stage { position: relative; display: flex; flex: 1 1 auto; min-width: 0; min-height: 0; }
.pipeline-nodes { position: absolute; top: 0; right: 0; bottom: 0; z-index: 10; width: 320px; max-width: 100%; background: var(--tblr-bg-surface);
  border-inline-start: 1px solid var(--tblr-border-color); box-shadow: -8px 0 24px rgba(0, 0, 0, 0.08); }
.pipeline-rail { display: flex; flex-direction: column; align-items: center; gap: 0.25rem; width: 44px; flex: 0 0 44px; padding: 0.5rem 0;
  border-inline-start: 1px solid var(--tblr-border-color); background: var(--tblr-bg-surface); }
.pipeline-problems { max-height: 9.5rem; overflow-y: auto; padding: 0.25rem 0; flex-shrink: 0; }
.pipeline-problem { display: flex; align-items: center; gap: 0.5rem; width: 100%; padding: 0.25rem 1rem; border: 0; background: none; text-align: start;
  font-size: 0.8125rem; color: var(--tblr-body-color); min-width: 0; }
.pipeline-problem:hover { background: var(--tblr-bg-surface-secondary, rgba(0, 0, 0, 0.04)); }
.pipeline-problem code { flex-shrink: 0; }
/* Narrow screens: the canvas, then the inspector below it; nodes are added on a wider one. */
@media (max-width: 991.98px) {
  .pipeline-work { flex-direction: column; overflow-y: auto; }
  .pipeline-stage { flex: none; }
  .pipeline-nodes, .pipeline-rail { display: none; }
}
</style>
