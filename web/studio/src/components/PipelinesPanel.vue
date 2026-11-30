<script setup lang="ts">
// Automation › Pipelines and Workflows (`kind`): the project's pipelines (.gears/pipelines/{name}.json)
// or workflows (.gears/workflows), one format, on one canvas. A workflow starts at a Manual trigger,
// has only Gears' own node types, and runs on the Gears server: Run starts it with starting values
// and draws the run on the canvas, and the runs list shows any kept run the same way. The panels
// at the canvas's sides preview what came in (the first steps' output) and what went out (the
// last steps'), from the executions or the run shown.
//
// The
// side panel lists them (and hides); the work area is the canvas, with the right nav bar beside
// it: the node list (Gears' own node types, and the Worker's once it's built), which folds itself
// away, and its own settings. The Studio's menu folds while it's open. A node opens in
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
  api, errorText, formatDate,
  type NodeCatalogInfo, type PipelineChoices, type StepState, type PipelineDefinition, type PipelineIssue, type PipelineSet, type WorkflowRunInfo,
  type PipelineRunDetail, type PipelineRunSummary, type WorkItemStatus, type HeldCount, type RunEventInfo
} from '../api'
import { environmentName, session } from '../session'
import PipelineCanvas from './pipelines/PipelineCanvas.vue'
import PipelineInspector from './pipelines/PipelineInspector.vue'
import NodePanel from './pipelines/NodePanel.vue'
import NodeModal, { type Execution, type ShownRun, type StepInput } from './pipelines/NodeModal.vue'
import type { PipelineNodeData } from './pipelines/PipelineNodeCard.vue'
import StepItems, { type ShownItem } from './pipelines/StepItems.vue'
import SaveBuildGroup from './SaveBuildGroup.vue'
import AutomationList from './pipelines/AutomationList.vue'
import NewAutomationModal from './pipelines/NewAutomationModal.vue'
import ExportPieceModal from './sharing/ExportPieceModal.vue'
import ImportPieceModal from './sharing/ImportPieceModal.vue'
import AddNodePackageModal from './pipelines/AddNodePackageModal.vue'
import { projectSaved } from '../projectBuild'
import AiChatPanel from './ai/AiChatPanel.vue'
import { useAiStatus } from './ai/aiStatus'
import DraftNotice from './DraftNotice.vue'
import { draftKey, useEditorDraft, type StoredDraft } from '../editorDraft'

const props = withDefaults(defineProps<{ projectId: string; canEdit: boolean; kind?: 'pipeline' | 'workflow' }>(), { kind: 'pipeline' })
const toast = useToast()
const isWorkflow = computed(() => props.kind === 'workflow')
const noun = computed(() => props.kind)
const nouns = computed(() => `${props.kind}s`)
const icon = computed(() => isWorkflow.value ? 'git-merge' : 'route-2')
/** Its files' calls: .gears/pipelines or .gears/workflows. */
const files = computed(() => api.automation(isWorkflow.value ? 'workflows' : 'pipelines'))

const set = ref<PipelineSet | null>(null)
const catalog = ref<NodeCatalogInfo | null>(null)
/** What settings pick from (models, shapes, data sources, files): read once the pipelines are. */
const choices = ref<PipelineChoices>({ models: [], dataSources: [], files: [], converters: [] })
async function loadChoices() {
  const [model, files, converters, vault, pipelines, storages] = await Promise.all([
    api.model(props.projectId).catch(() => null),
    props.canEdit ? api.files(props.projectId, 'development').catch(() => []) : Promise.resolve([]),
    api.converters(props.projectId).then(c => c.converters).catch(() => []),
    props.canEdit ? api.vault(props.projectId, 'development').catch(() => null) : Promise.resolve(null),
    api.pipelines(props.projectId).catch(() => null),
    api.storages(props.projectId, 'development').catch(() => null)
  ])
  choices.value = {
    models: model?.document.models ?? [],
    dataSources: (model?.document.dataSources ?? []).map(s => ({ name: s.name, kind: s.kind })),
    files: [...new Set(files.map(f => f.fileName))].sort(),
    converters: converters.map(c => ({ name: c.name, output: c.output })),
    secrets: (vault?.secrets ?? []).map(v => v.name).sort(),
    credentials: (vault?.secrets ?? []).filter(v => v.shape).map(v => ({ name: v.name, shape: v.shape! })).sort((a, b) => a.name.localeCompare(b.name)),
    pipelines: (pipelines?.pipelines ?? []).map(p => p.name).sort(),
    storages: (storages?.storages ?? []).map(s => ({ name: s.storage.name, kind: s.storage.kind, managed: s.storage.managed }))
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
// A workflow runs on the server, which has only Gears' own node types.
const nodeTypes = computed(() => (catalog.value?.nodeTypes ?? []).filter(t => !isWorkflow.value || (t.standard && !t.workerOnly)))
const dirty = computed(() => !!pipeline.value && (savedName.value === null || JSON.stringify(pipeline.value) !== JSON.stringify(loaded.value)))

// Ask AI (AI-Studio-Plan step 4): for workflows, in Development, a chat that works on them. It
// works on what's saved, so the builder's own changes come first; once it saves, they're read again.
const aiStatus = useAiStatus()
const aiOpen = ref(false)
const aiContext = computed(() => savedName.value ? `Automations, with the workflow ${savedName.value} open.`
  : pipeline.value ? 'Automations, with a new, unsaved workflow open.' : 'Automations, with no workflow open.')
const aiBlocked = computed(() => dirty.value ? 'Save or discard your changes first: the AI works on what\'s saved.' : null)
const copy = <T,>(value: T): T => JSON.parse(JSON.stringify(value))
const kind = () => isDevelopment.value ? undefined : session.environment

// Unsaved changes kept in this browser while you move around (editorDraft.ts): per pipeline, and
// one for a new pipeline that hasn't been saved. Drawn on Development only.
const NewDraft = '(new)'
const keyOf = (name: string | null) => draftKey(props.projectId, props.kind, name ?? NewDraft)
const draft = useEditorDraft<PipelineDefinition>(
  () => pipeline.value && !readOnly.value ? keyOf(savedName.value) : null,
  () => pipeline.value!,
  () => savedName.value === null ? '' : loaded.value ? JSON.stringify(loaded.value) : null,
  () => dirty.value,
  value => { pipeline.value = value })
/** A new pipeline kept from before: opened again rather than the first saved one. */
function newDraft(): StoredDraft<PipelineDefinition> | null {
  try {
    const text = localStorage.getItem(keyOf(null))
    return text ? JSON.parse(text) : null
  } catch {
    return null
  }
}

const items = computed<PanelListItem[]>(() => [
  ...(pipeline.value && savedName.value === null ? [{ value: '', label: pipeline.value.name || `New ${noun.value}`, icon: icon.value, trailing: 'new' }] : []),
  ...(set.value?.pipelines ?? []).map(p => ({
    value: p.name, label: p.name, icon: icon.value, title: p.description ?? undefined,
    trailing: p.name === savedName.value && dirty.value ? 'edited' : `${p.nodes}`,
    invalid: catalog.value?.pipelines.find(c => c.name === p.name)?.issues.some(i => i.severity === 'Error')
  }))
])

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [pipelines, nodes] = await Promise.all([files.value.list(props.projectId, kind()), api.nodes(props.projectId, kind()).catch(() => null)])
    set.value = pipelines
    catalog.value = nodes
    hasWorker.value = await api.projectWorker(props.projectId).then(w => w.hasWorker).catch(() => null)
    loadChoices()
    const keep = chosen.value && pipelines.pipelines.some(p => p.name === chosen.value) ? chosen.value : pipelines.pipelines[0]?.name ?? null
    // A new pipeline started while they were read stays open.
    if (pipeline.value && savedName.value === null) return
    // One kept in this browser from before is opened again.
    const unsaved = !readOnly.value && !chosen.value ? newDraft() : null
    if (unsaved) return openNew(unsaved.value, unsaved.at)
    if (keep) await open(keep, true)
    else close()
  } catch (e) {
    error.value = errorText(e, `The ${nouns.value} couldn't be read.`)
  } finally {
    loading.value = false
  }
}
watch(() => [props.projectId, session.environment, props.kind], load, { immediate: true })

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
  // Its changes stay in this browser (editorDraft.ts): opening another keeps them for later.
  draft.flush()
  try {
    const state = await files.value.get(props.projectId, name, kind())
    if (name !== chosen.value) forgetExecutions()
    chosen.value = name
    loaded.value = state.pipeline
    pipeline.value = copy(state.pipeline)
    savedName.value = state.pipeline.name
    issues.value = state.issues
    selected.value = null
    draft.check()
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be read.`)
  }
}

// The new pipeline kept in this browser, open again.
function openNew(value: PipelineDefinition, at: string) {
  forgetExecutions()
  chosen.value = ''
  loaded.value = null
  pipeline.value = value
  savedName.value = null
  issues.value = []
  selected.value = null
  draft.restored.value = at
}

// A new pipeline is an open canvas: stages are for those that want them (the inspector adds them),
// and a pipeline's stages can as well be pipelines of their own. A new workflow starts at a Manual trigger.
// New pipeline and New workflow: a blank one, or one from a template (NewAutomationModal).
const newOpen = ref(false)
const newName = computed(() => {
  let n = 1
  while (set.value?.pipelines.some(p => p.name.toLowerCase() === `${noun.value}-${n}`)) n++
  return `${noun.value}-${n}`
})
function create() {
  newOpen.value = true
}
function startNew(definition: PipelineDefinition, found: PipelineIssue[] = []) {
  // An open pipeline's changes stay in this browser; only a new one's would be replaced.
  if (savedName.value === null && dirty.value && !confirm(`Discard the new ${noun.value} ${pipeline.value?.name ?? ''}?`)) return
  draft.flush()
  forgetExecutions()
  chosen.value = ''
  loaded.value = null
  pipeline.value = definition
  savedName.value = null
  issues.value = found
  selected.value = null
}
function createBlank() {
  startNew({
    name: newName.value, description: null, stages: [], connections: [],
    nodes: isWorkflow.value
      ? [{ id: 'start', type: 'ManualTrigger', name: null, stage: null, worker: 'default', settings: {}, retry: { attempts: 3, delaySeconds: 30, whenQuiet: false }, position: { x: 24, y: 64 } }]
      : []
  })
}

async function save() {
  if (!pipeline.value) return
  busy.value = true
  error.value = ''
  try {
    const state = savedName.value === null
      ? await files.value.create(props.projectId, pipeline.value)
      : await files.value.save(props.projectId, savedName.value, pipeline.value)
    // Saved: its draft goes (a new one's too), before it takes its name.
    draft.clear()
    set.value = await files.value.list(props.projectId)
    chosen.value = state.pipeline.name
    loaded.value = state.pipeline
    pipeline.value = copy(state.pipeline)
    savedName.value = state.pipeline.name
    issues.value = state.issues
    const errors = state.issues.filter(i => i.severity === 'Error').length
    toast.add(errors
      ? { title: `Saved ${state.pipeline.name}, with ${errors} ${errors === 1 ? 'problem' : 'problems'} to fix before it runs.`, color: 'warning' }
      : { title: `Saved ${state.pipeline.name}.`, color: 'success' })
    void projectSaved(props.projectId)
  } catch (e) {
    // A refused save: show why on the canvas.
    issues.value = await files.value.check(props.projectId, pipeline.value).catch(() => issues.value)
    error.value = errorText(e, `The ${noun.value} couldn't be saved.`)
  } finally {
    busy.value = false
  }
}

function discard() {
  draft.clear()
  if (savedName.value === null) {
    const first = set.value?.pipelines[0]?.name
    close()
    if (first) open(first, true)
    return
  }
  pipeline.value = copy(loaded.value)
  // Test data as typed goes back to what's saved, too.
  samples.value = {}
  issues.value = []
  selected.value = null
  open(savedName.value, true)
}

async function remove() {
  if (!pipeline.value || savedName.value === null) return discard()
  if (!confirm(`Delete the ${noun.value} ${savedName.value}? It's removed from Development in a commit; other environments keep theirs until it's promoted.`)) return
  busy.value = true
  try {
    await files.value.remove(props.projectId, savedName.value)
    toast.add({ title: `Deleted ${savedName.value}.`, color: 'success' })
    chosen.value = null
    await load()
  } catch (e) {
    error.value = errorText(e, `The ${noun.value} couldn't be deleted.`)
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
    if (pipeline.value) issues.value = await files.value.check(props.projectId, pipeline.value)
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
      const found = await files.value.check(props.projectId, drawn)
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
  return nodeOf(issue) ?? (c ? `${c.from} → ${c.to}` : isWorkflow.value ? 'Workflow' : 'Pipeline')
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
    // The node modal has the keys; Escape closes it even when the focus is still on the canvas.
    if (key === 'escape' && !(event.target instanceof Element && event.target.closest('.modal'))) modalOpen.value = false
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
/**
 * A first step's starting values as they're typed, by node: its test data, saved with the flow
 * (Trigger-Models-Plan step 4). What parses goes into the node, so it's saved like a setting;
 * what doesn't stays here until it does.
 */
const samples = ref<Record<string, string>>({})
const nodeById = (id: string) => pipeline.value?.nodes.find(n => n.id === id)
const testDataText = (id: string) => {
  const data = nodeById(id)?.testData
  return data == null ? '' : JSON.stringify(data, null, 2)
}
function setSample(id: string, text: string) {
  samples.value[id] = text
  const node = nodeById(id)
  if (!node) return
  if (!text.trim()) {
    delete node.testData
    return
  }
  try {
    const parsed = JSON.parse(text)
    const objects = (v: unknown) => !!v && typeof v === 'object' && !Array.isArray(v)
    if (objects(parsed) || (Array.isArray(parsed) && parsed.every(objects))) node.testData = parsed
  } catch {
    // Kept as typed until it parses.
  }
}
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
  shownRun.value = null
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
  const text = (samples.value[id] ?? testDataText(id)).trim()
  if (!text) return []
  const parsed = JSON.parse(text)
  return (Array.isArray(parsed) ? parsed : [parsed]).map(values => ({ values }))
}
/**
 * A node's input: its sample values for a first step, else what its connections brought (null until
 * they've all been executed); with `from`, only that connection's.
 */
function inputsOf(id: string, from?: { id: string; output: string }): StepState[] | null {
  const parents = parentsOf(id).filter(c => !from || (c.from === from.id && c.output === from.output))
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
async function execute(id: string, depth = 0, from?: { id: string; output: string }) {
  if (!pipeline.value || depth > 25) return
  let inputs = inputsOf(id, from)
  if (inputs === null) {
    for (const c of parentsOf(id).filter(c => !from || c.from === from.id))
      if (!executions.value[c.from]) await execute(c.from, depth + 1)
    inputs = inputsOf(id, from)
    if (inputs === null) return // one before it couldn't be executed
  }
  running.value = id
  shownRun.value = null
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
  const run = pipelineRun.value
  if (run) {
    for (const node of pipeline.value?.nodes ?? []) {
      const counts: Record<string, number> = {}
      for (const c of run.outputs.filter(o => o.nodeId === node.id)) counts[c.output] = c.count
      const statuses = run.nodes.filter(c => c.nodeId === node.id && c.count > 0).map(c => c.status)
      if (!statuses.length) continue
      result[node.id] = { counts, stale: false, status: statuses.includes('Failed') ? 'failed' : statuses.includes('Review') ? 'review' : 'ok' }
    }
    return result
  }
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
// ---- Workflows: Run, and the runs kept ----
/** The run drawn on the canvas, if one is (rather than Execute step's executions). */
const shownRun = ref<WorkflowRunInfo | null>(null)
const runOpen = ref(false)
const runValues = ref('')
const runError = computed(() => {
  if (!runValues.value.trim()) return undefined
  try {
    const parsed = JSON.parse(runValues.value)
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? undefined : 'Write an object of values.'
  } catch (e) {
    return e instanceof Error ? e.message : 'It isn\'t JSON.'
  }
})
const runBusy = ref(false)
/** The item a trigger of it says it sends (a file trigger's), for the Run dialog's Example. */
const runExample = computed(() => {
  for (const n of pipeline.value?.nodes ?? []) {
    const sends = nodeTypes.value.find(t => t.key.toLowerCase() === n.type.toLowerCase())?.sends
    if (sends) return { node: nodeLabel(n.id), values: sends }
  }
  return null
})
// The Run dialog starts from a trigger's test data (its first item), when there's no value typed yet.
watch(runOpen, open => {
  if (!open || runValues.value.trim()) return
  const data = pipeline.value?.nodes.map(n => n.testData).find(d => d != null)
  const first = Array.isArray(data) ? data[0] : data
  if (first) runValues.value = JSON.stringify(first, null, 2)
})
async function runWorkflow() {
  if (!isWorkflow.value) return runPipeline()
  if (!pipeline.value || runError.value) return
  runBusy.value = true
  try {
    const values = runValues.value.trim() ? JSON.parse(runValues.value) : undefined
    const run = await api.runWorkflow(props.projectId, pipeline.value, values)
    runOpen.value = false
    show(run)
    toast.add(run.status === 'Completed'
      ? { title: `Ran ${pipeline.value.name} in ${run.milliseconds ?? 0} ms.`, color: 'success' }
      : { title: `${pipeline.value.name} failed.`, description: run.error ?? undefined, color: 'error' })
    if (runsOpen.value) loadRuns()
  } catch (e) {
    toast.add({ title: 'It couldn\'t be run.', description: errorText(e, 'Run failed.'), color: 'error' })
  } finally {
    runBusy.value = false
  }
}
/** Draws a run on the canvas: each step's trace as that node's execution. */
function show(run: WorkflowRunInfo) {
  const next: Record<string, Execution> = {}
  for (const step of run.trace ?? []) {
    const node = pipeline.value?.nodes.find(n => n.id === step.node)
    next[step.node] = {
      result: { outcomes: step.outcomes, items: step.items, total: step.total, writes: [], log: [], milliseconds: step.milliseconds },
      settings: JSON.stringify(node?.settings ?? {}), at: Date.parse(step.started)
    }
  }
  executions.value = next
  shownRun.value = run
}
const runsOpen = ref(false)
const runs = ref<WorkflowRunInfo[]>([])
const runsLoading = ref(false)
async function loadRuns() {
  if (!savedName.value) { runs.value = []; pipelineRuns.value = []; return }
  runsLoading.value = true
  try {
    if (isWorkflow.value) runs.value = await api.workflowRuns(props.projectId, savedName.value)
    else pipelineRuns.value = await api.pipelineRuns(props.projectId, session.environment, savedName.value)
  } catch (e) {
    toast.add({ title: 'The runs couldn\'t be read.', description: errorText(e, ''), color: 'error' })
  } finally {
    runsLoading.value = false
  }
}
function openRuns() {
  runsOpen.value = true
  loadRuns()
}
async function showRun(id: string) {
  try {
    show(await api.workflowRun(props.projectId, id))
    runsOpen.value = false
  } catch (e) {
    toast.add({ title: 'The run couldn\'t be read.', description: errorText(e, ''), color: 'error' })
  }
}
const time = (iso: string | null) => iso ? new Date(iso).toLocaleString() : ''
const statusColor = (status: string) => status === 'Completed' ? 'success' : status === 'Failed' ? 'error' : status === 'Cancelled' ? 'neutral' : 'info'

// ---- Pipelines: Run in the environment's Worker; runs read from its database (A5) ----
const pipelineRuns = ref<PipelineRunSummary[]>([])
/** The pipeline run drawn on the canvas: its counts, read again every 2 s while it has work. */
const pipelineRun = ref<PipelineRunDetail | null>(null)
const runVersion = ref(0)
let runPoll: ReturnType<typeof setTimeout> | undefined
const ACTIVE: WorkItemStatus[] = ['Queued', 'Running', 'Delayed']
const runTotals = computed(() => {
  const totals = { done: 0, held: 0, failed: 0, active: 0 }
  for (const c of pipelineRun.value?.nodes ?? []) {
    if (c.status === 'Review') totals.held += c.count
    else if (c.status === 'Failed') totals.failed += c.count
    else if (ACTIVE.includes(c.status)) totals.active += c.count
  }
  // Items done at a last node: through the whole pipeline.
  const ends = new Set(lastSteps.value.map(n => n.id))
  totals.done = (pipelineRun.value?.nodes ?? []).filter(c => c.status === 'Done' && ends.has(c.nodeId)).reduce((s, c) => s + c.count, 0)
  return totals
})
const live = computed(() => !!pipelineRun.value && pipelineRun.value.status === 'Running' && runTotals.value.active > 0)
function pollRun() {
  clearTimeout(runPoll)
  if (live.value) runPoll = setTimeout(refreshRun, 2000)
}
async function refreshRun() {
  if (!pipelineRun.value) return
  try {
    pipelineRun.value = await api.pipelineRun(props.projectId, session.environment, pipelineRun.value.runId)
    runVersion.value++
    loadHeld()
  } catch (e) {
    toast.add({ title: 'The run couldn\'t be read.', description: errorText(e, ''), color: 'error' })
  }
  pollRun()
}
async function showPipelineRun(runId: string) {
  try {
    pipelineRun.value = await api.pipelineRun(props.projectId, session.environment, runId)
    executions.value = {}
    shownRun.value = null
    runsOpen.value = false
    runVersion.value++
    pollRun()
  } catch (e) {
    toast.add({ title: 'The run couldn\'t be read.', description: errorText(e, ''), color: 'error' })
  }
}
function clearPipelineRun() {
  clearTimeout(runPoll)
  pipelineRun.value = null
}
async function runPipeline() {
  if (!pipeline.value || runError.value || savedName.value === null) return
  runBusy.value = true
  try {
    const values = runValues.value.trim() ? JSON.parse(runValues.value) : undefined
    const started = await api.startPipelineRun(props.projectId, session.environment, savedName.value, values)
    runOpen.value = false
    toast.add({ title: `Started ${savedName.value}.`, description: 'Its counts show on the canvas as the Worker takes its items.', color: 'success' })
    await showPipelineRun(started.runId)
  } catch (e) {
    toast.add({ title: 'It couldn\'t be started.', description: errorText(e, 'Run failed.'), color: 'error' })
  } finally {
    runBusy.value = false
  }
}
const cancelling = ref(false)
async function cancelPipelineRun() {
  if (!pipelineRun.value) return
  cancelling.value = true
  try {
    const { cancelled } = await api.cancelPipelineRun(props.projectId, session.environment, pipelineRun.value.runId)
    toast.add({ title: `Cancelled the run: ${cancelled} ${cancelled === 1 ? 'item' : 'items'} won't go on.`, color: 'success' })
    await refreshRun()
  } catch (e) {
    toast.add({ title: 'It couldn\'t be cancelled.', description: errorText(e, ''), color: 'error' })
  } finally {
    cancelling.value = false
  }
}
/** The run as the node modal lists its items. */
const modalRun = computed<ShownRun | null>(() => {
  if (!pipelineRun.value) return null
  const counts: ShownRun['counts'] = {}
  for (const c of pipelineRun.value.nodes) (counts[c.nodeId] ??= []).push({ status: c.status, count: c.count })
  return { kind: session.environment, runId: pipelineRun.value.runId, counts, version: runVersion.value, statesDeleted: pipelineRun.value.statesDeleted }
})
// ---- Held items (decision 35): this pipeline's, in this environment; and a run's history ----
const held = ref<HeldCount[]>([])
const heldOpen = ref(false)
const heldTotal = computed(() => held.value.reduce((sum, h) => sum + h.count, 0))
async function loadHeld() {
  if (isWorkflow.value || !savedName.value) { held.value = []; return }
  try {
    held.value = await api.heldItems(props.projectId, session.environment, savedName.value)
  } catch {
    held.value = []
  }
}
watch([savedName, () => session.environment], loadHeld, { immediate: true })
/** Opens a run's node with its held items. */
async function openHeld(h: HeldCount) {
  heldOpen.value = false
  await showPipelineRun(h.runId)
  openNode(h.nodeId)
}
async function decided() {
  await refreshRun()
  await loadHeld()
}
/** What a run's event says, after who did it. */
function eventText(e: RunEventInfo) {
  const items = `${e.count} ${e.count === 1 ? 'item' : 'items'}`
  if (e.action === 'Started') return 'started it'
  if (e.action === 'Cancelled') return `cancelled it (${items} stopped)`
  return `${e.action.toLowerCase()} ${items}${e.nodeId ? ` at ${nodeLabel(e.nodeId)}` : ''}`
}
const historyOpen = ref(false)
const history = ref<RunEventInfo[]>([])
async function openHistory() {
  if (!pipelineRun.value) return
  historyOpen.value = true
  try {
    history.value = await api.runHistory(props.projectId, session.environment, pipelineRun.value.runId)
  } catch (e) {
    toast.add({ title: 'The history couldn\'t be read.', description: errorText(e, ''), color: 'error' })
  }
}

watch(savedName, clearPipelineRun)
watch(() => session.environment, clearPipelineRun)
onBeforeUnmount(() => clearTimeout(runPoll))

// ---- The sides: what came in (the first steps' output) and what went out (the last steps') ----
const sideIn = ref(false)
const sideOut = ref(false)
const executedIds = computed(() => Object.keys(executions.value))
const firstSteps = computed(() => pipeline.value?.nodes.filter(n => !pipeline.value!.connections.some(c => c.to === n.id)) ?? [])
const lastSteps = computed(() => pipeline.value?.nodes.filter(n => !pipeline.value!.connections.some(c => c.from === n.id)) ?? [])
const sideItems = (nodes: { id: string }[]): ShownItem[] => nodes.flatMap(n => (executions.value[n.id]?.result.items ?? [])
  .map(i => ({ output: `${nodeLabel(n.id)}${i.output ? ` · ${i.output}` : ''}`, state: i.state })))
const cameIn = computed(() => sideItems(firstSteps.value))
const wentOut = computed(() => sideItems(lastSteps.value))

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
// Export and Import (Project-Export-Plan step 5): this one as saved, and what it uses; or an export into the project.
const exportOpen = ref(false)
const importOpen = ref(false)
// A node package from a feed (Project-Export-Plan step 6): the palette lists it once it's read.
const packageOpen = ref(false)
async function packageAdded() {
  try {
    catalog.value = await api.nodes(props.projectId, kind())
  } catch (e) {
    error.value = errorText(e, 'The node types couldn\'t be read.')
  }
}
</script>

<template>
  <Teleport defer to="#project-actions">
    <!-- Build is the project's: shown with nothing open too -->
    <template v-if="!readOnly && canEdit">
      <span v-if="pipeline" class="small text-secondary text-nowrap d-none d-md-inline">{{ dirty ? 'Unsaved changes' : 'Saved' }}</span>
      <TButton v-if="isWorkflow && aiStatus?.available" color="neutral" variant="outline" icon="sparkles" label="Ask AI" @click="aiOpen = true" />
      <SaveBuildGroup :project-id="projectId" :dirty="!!pipeline && dirty" :busy="busy" @save="save" @discard="discard" />
    </template>
  </Teleport>

  <ExportPieceModal v-if="savedName" v-model:open="exportOpen" :project-id="projectId" :items="[{ kind: isWorkflow ? 'workflow' : 'pipeline', name: savedName }]" />
  <ImportPieceModal v-model:open="importOpen" :project-id="projectId" @imported="load" />
  <AiChatPanel v-if="isWorkflow && aiStatus?.available && !readOnly && canEdit" v-model:open="aiOpen" :project-id="projectId" place="automations" :context="aiContext"
    :blocked="aiBlocked" @saved="load" />
  <AddNodePackageModal v-model:open="packageOpen" :project-id="projectId" @added="packageAdded" />
  <NewAutomationModal v-model:open="newOpen" :project-id="projectId" :kind="props.kind" :name="newName" @blank="createBlank" @created="(p, found) => startNew(p, found)" />
  <TSectionLayout :title="isWorkflow ? 'Workflows' : 'Pipelines'">
    <template #panel-actions>
      <TTooltip v-if="canEdit && isDevelopment" :text="`Import from a Gears export`">
        <TButton icon="package-import" size="sm" color="neutral" variant="ghost" aria-label="Import" @click="importOpen = true" />
      </TTooltip>
      <TTooltip v-if="canEdit && isDevelopment" :text="`New ${noun}`">
        <TButton icon="plus" size="sm" color="neutral" variant="ghost" :aria-label="`New ${noun}`" @click="create" />
      </TTooltip>
    </template>
    <template #panel>
      <AutomationList :project-id="projectId" :folder="isWorkflow ? 'workflows' : 'pipelines'" :items="items" :selected="chosen" :editable="!readOnly"
        :environment="session.environment" :noun="noun" :empty="loading ? 'Loading…' : `No ${nouns} yet.`" @select="name => open(name)" @error="message => error = message" />
      <div v-if="set?.unreadable.length" class="p-3 vstack gap-2">
        <TAlert v-for="u in set.unreadable" :key="u.file" color="error" :title="`${u.file} isn't a ${noun}.`" :description="u.error" class="mb-0" />
      </div>
    </template>

    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0 flex-shrink-0" @close="error = ''" />
    <DraftNotice :draft="draft" :what="pipeline?.name" class="flex-shrink-0" @discard="discard" />
    <TAlert v-if="!isDevelopment && set" color="info" class="mb-0 flex-shrink-0" icon="eye"
      :title="`The ${nouns} of ${environment}, at its commit.`"
      description="They're read-only here: draw them on Development, then promote them with the project's files." />

    <TCard v-if="!pipeline && !loading" class="mb-0">
      <TEmpty :icon="icon" :title="`No ${nouns} yet`"
        :description="isWorkflow
          ? 'A workflow runs a few steps at once, for one item, on the Gears server: started by hand, and soon by a web hook, a schedule or a record changing.'
          : 'A pipeline moves records in bulk: it reads them, transforms and checks them, and imports them to their target. Its nodes run in the project\'s Worker, and one pipeline can add its items to another\'s queue.'">
        <TButton v-if="canEdit && isDevelopment" icon="plus" :label="`New ${noun}`" @click="create" />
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
        <TTooltip v-if="isDevelopment" :text="dirty ? 'Save it first: what\'s saved is exported' : `This ${noun} as a Gears export, with what it uses`">
          <TButton size="sm" variant="ghost" color="neutral" icon="package-export" aria-label="Export" :disabled="savedName === null || dirty" @click="exportOpen = true" />
        </TTooltip>
        <template v-if="isWorkflow">
          <TButton size="sm" variant="ghost" color="neutral" icon="history" label="Runs" :disabled="savedName === null" @click="openRuns" />
          <TButton v-if="!readOnly" size="sm" icon="player-play" label="Run" :disabled="!pipeline.nodes.length" @click="runOpen = true" />
        </template>
        <template v-else>
          <TButton v-if="heldTotal" size="sm" variant="soft" color="warning" icon="hand-stop" :label="`${heldTotal} held`" @click="heldOpen = true; loadHeld()" />
          <TButton size="sm" variant="ghost" color="neutral" icon="history" label="Runs" :disabled="savedName === null || dirty" @click="openRuns" />
          <TTooltip :text="dirty ? 'Save it first: the Worker runs what\'s saved.' : `Start a run in ${environment}'s Worker`">
            <TButton v-if="canEdit" size="sm" icon="player-play" label="Run" :disabled="!pipeline.nodes.length || savedName === null || dirty" @click="runOpen = true" />
          </TTooltip>
        </template>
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

      <!-- A pipeline run on the canvas -->
      <div v-if="pipelineRun" class="pipeline-run-bar border-bottom" aria-label="The run on the canvas">
        <TBadge :color="statusColor(pipelineRun.status)" variant="soft" :label="pipelineRun.status" />
        <span class="small text-truncate">
          The run of {{ time(pipelineRun.started) }} ·
          {{ runTotals.done }} through<template v-if="runTotals.held"> · {{ runTotals.held }} held</template><template v-if="runTotals.failed"> · {{ runTotals.failed }} failed</template><template v-if="runTotals.active"> · {{ runTotals.active }} to go</template>
        </span>
        <TSpinner v-if="live" size="sm" class="text-secondary" aria-label="Updating" />
        <TButton class="ms-auto" size="sm" variant="ghost" color="neutral" icon="refresh" aria-label="Read the counts again" @click="refreshRun" />
        <TTooltip v-if="pipelineRun.statesDeleted" :text="`Deleted ${formatDate(pipelineRun.statesDeleted)}, after the days its pipeline keeps them: its items can't be run again or rolled back.`">
          <TBadge color="neutral" variant="soft" label="States deleted" />
        </TTooltip>
        <TButton size="sm" variant="ghost" color="neutral" icon="list-details" label="History" @click="openHistory" />
        <TButton v-if="canEdit && pipelineRun.status === 'Running'" size="sm" variant="ghost" color="error" icon="player-stop" label="Cancel" :loading="cancelling" @click="cancelPipelineRun" />
        <TButton size="sm" variant="ghost" color="neutral" icon="x" label="Clear" @click="clearPipelineRun" />
      </div>
      <!-- The run on the canvas -->
      <div v-if="shownRun" class="pipeline-run-bar border-bottom">
        <TBadge :color="statusColor(shownRun.status)" variant="soft" :label="shownRun.status" />
        <span class="small text-truncate">
          The run of {{ time(shownRun.started) }}<template v-if="shownRun.milliseconds !== null"> · {{ shownRun.milliseconds }} ms</template>
          <template v-if="shownRun.error"> · {{ shownRun.error }}</template>
        </span>
        <TButton class="ms-auto" size="sm" variant="ghost" color="neutral" icon="x" label="Clear" @click="executions = {}; shownRun = null" />
      </div>

      <div class="pipeline-work">
        <div class="pipeline-stage">
          <!-- What came in: the first steps' output -->
          <aside v-show="sideIn" class="pipeline-side pipeline-side-in" aria-label="Data in">
            <div class="pipeline-side-heading">In <TButton class="ms-auto" size="sm" variant="ghost" color="neutral" icon="x" aria-label="Close" @click="sideIn = false" /></div>
            <StepItems :items="cameIn" :empty="executedIds.length ? 'The first steps sent nothing.' : 'Execute a step, or run it, to see what comes in.'" />
          </aside>
          <!-- What went out: the last steps' output -->
          <aside v-show="sideOut" class="pipeline-side pipeline-side-out" aria-label="Data out">
            <div class="pipeline-side-heading">Out <TButton class="ms-auto" size="sm" variant="ghost" color="neutral" icon="x" aria-label="Close" @click="sideOut = false" /></div>
            <StepItems :items="wentOut" :empty="executedIds.length ? 'Nothing reached the last steps.' : 'Execute the last steps, or run it, to see what goes out.'" />
          </aside>
          <PipelineCanvas ref="canvas" :key="`${savedName ?? 'new'}`" v-model:selected="selected" :pipeline="pipeline" :node-types="nodeTypes" :issues="issues" :read-only="readOnly"
            :ran="ran" @open-nodes="openNodes" @open-node="openNode" />
          <!-- The node list: over the canvas's right edge, folding itself away -->
          <aside v-if="!readOnly" v-show="nodesOpen" class="pipeline-nodes" aria-label="Node types" @mouseenter="holdOpen" @mouseleave="foldSoon">
            <NodePanel ref="nodePanel" :node-types="nodeTypes" :catalog="catalog" :has-worker="hasWorker" :refreshing="refreshing" :server-only="isWorkflow"
              :can-add-package="canEdit && isDevelopment" @add="addNode" @refresh="refreshCatalog" @close="nodesOpen = false" @add-package="packageOpen = true" />
          </aside>
        </div>
        <PipelineInspector v-show="inspectorOpen" :kind="props.kind" :pipeline="pipeline" :node="null" :node-types="nodeTypes" :issues="issues" :read-only="readOnly" :choices="choices" :project-id="projectId" />
        <!-- The right nav bar -->
        <nav class="pipeline-rail" aria-label="Canvas panels">
          <TTooltip v-if="!readOnly" text="Nodes (N)" placement="start">
            <TButton size="sm" :variant="nodesOpen ? 'soft' : 'ghost'" :color="nodesOpen ? 'primary' : 'neutral'" icon="components" aria-label="Nodes" :aria-pressed="nodesOpen" @click="toggleNodes" />
          </TTooltip>
          <TTooltip v-if="!readOnly && nodesOpen" :text="nodesPinned ? 'Let the node list fold away' : 'Keep the node list open'" placement="start">
            <TButton size="sm" variant="ghost" :color="nodesPinned ? 'primary' : 'neutral'" :icon="nodesPinned ? 'pinned' : 'pin'" :aria-label="nodesPinned ? 'Unpin the node list' : 'Pin the node list'" :aria-pressed="nodesPinned"
              @click="nodesPinned = !nodesPinned" />
          </TTooltip>
          <TTooltip :text="sideIn ? 'Hide what came in' : 'What came in: the first steps\' output'" placement="start">
            <TButton size="sm" :variant="sideIn ? 'soft' : 'ghost'" :color="sideIn ? 'primary' : 'neutral'" icon="login-2" aria-label="Data in" :aria-pressed="sideIn" @click="sideIn = !sideIn" />
          </TTooltip>
          <TTooltip :text="sideOut ? 'Hide what went out' : 'What went out: the last steps\' output'" placement="start">
            <TButton size="sm" :variant="sideOut ? 'soft' : 'ghost'" :color="sideOut ? 'primary' : 'neutral'" icon="logout-2" aria-label="Data out" :aria-pressed="sideOut" @click="sideOut = !sideOut" />
          </TTooltip>
          <TTooltip :text="inspectorOpen ? `Hide the ${noun}'s settings` : `The ${noun}'s settings: name, description, stages`" placement="start">
            <TButton size="sm" :variant="inspectorOpen ? 'soft' : 'ghost'" :color="inspectorOpen ? 'primary' : 'neutral'" icon="adjustments-horizontal" :aria-label="`${isWorkflow ? 'Workflow' : 'Pipeline'} settings`" :aria-pressed="inspectorOpen"
              @click="inspectorOpen = !inspectorOpen" />
          </TTooltip>
        </nav>
      </div>
      <NodeModal v-model:open="modalOpen" :pipeline="pipeline" :node-id="modalNode" :node-types="nodeTypes" :issues="issues" :read-only="readOnly"
        :choices="choices" :project-id="projectId" :executions="executions" :running="running" :input="modalInput" :kind="isWorkflow ? 'workflow' : 'pipeline'"
        :sample="modalNode ? samples[modalNode] ?? testDataText(modalNode) : ''" @update:sample="v => modalNode && setSample(modalNode, v)"
        :run="modalRun" :can-decide="canEdit" @decided="decided" @execute="(id, from) => execute(id, 0, from)" @remove="removeFromModal" />

      <!-- Run: the values it starts with -->
      <TModal v-model:open="runOpen" :title="`Run ${pipeline.name}`"
        :description="isWorkflow ? 'On Development, as it\'s drawn now. It writes for real.' : `In ${environment}'s Worker, as it was saved. It writes for real.`">
        <TFormField label="Starting values (JSON)" :error="runError" hint="What the trigger sends on: an object of values.">
          <TTextarea v-model="runValues" class="font-monospace" :rows="6" placeholder='{ "Amount": 120 }' />
        </TFormField>
        <div v-if="runExample" class="d-flex align-items-center gap-2 mt-2">
          <span class="small text-secondary flex-fill">{{ runExample.node }} sends an item in this shape. Change its values to a real file's.</span>
          <TButton size="sm" variant="outline" color="neutral" icon="wand" label="Example" @click="runValues = JSON.stringify(runExample.values, null, 2)" />
        </div>
        <template #footer="{ close }">
          <TButton color="neutral" label="Cancel" @click="close" />
          <TButton icon="player-play" label="Run" :loading="runBusy" :disabled="!!runError" @click="runWorkflow" />
        </template>
      </TModal>

      <!-- Held items: this pipeline's in this environment -->
      <TSlideover v-model:open="heldOpen" :title="`Held in ${environment}`" description="Items waiting for a person, by run and node. Open one to approve, correct or reject them.">
        <p v-if="!held.length" class="text-secondary small mb-0">Nothing is held.</p>
        <div v-else class="list-group list-group-flush">
          <button v-for="h in held" :key="`${h.runId}/${h.nodeId}`" type="button" class="list-group-item list-group-item-action d-flex align-items-center gap-2" @click="openHeld(h)">
            <TBadge color="warning" variant="soft" :label="`${h.count} held`" />
            <span class="flex-fill text-truncate small">{{ nodeLabel(h.nodeId) }} · run {{ h.runId.slice(0, 8) }}</span>
            <TIcon name="chevron-right" class="text-secondary" />
          </button>
        </div>
      </TSlideover>

      <!-- A run's history -->
      <TSlideover v-model:open="historyOpen" title="The run's history" description="Who started it, cancelled it, decided its held items, and ran or rolled back its items again.">
        <p v-if="!history.length" class="text-secondary small mb-0">Nothing yet: it was started by a trigger or the CLI, and nobody has acted on it.</p>
        <ol v-else class="list-unstyled vstack gap-2 mb-0">
          <li v-for="(e, i) in history" :key="i" class="small">
            <div><strong>{{ e.by }}</strong> {{ eventText(e) }}</div>
            <div v-if="e.details" class="text-secondary">{{ e.details }}</div>
            <div class="text-secondary">{{ time(e.at) }}</div>
          </li>
        </ol>
      </TSlideover>

      <!-- The runs kept -->
      <TSlideover v-model:open="runsOpen" :title="`Runs of ${savedName ?? ''}`">
        <div v-if="runsLoading" class="text-secondary small p-2">Loading…</div>
        <template v-else-if="!isWorkflow">
          <p v-if="!pipelineRuns.length" class="text-secondary small mb-0">No runs in {{ environment }} yet. Run it, and each run shows here with its counts.</p>
          <div v-else class="list-group list-group-flush">
            <button v-for="r in pipelineRuns" :key="r.runId" type="button" class="list-group-item list-group-item-action d-flex align-items-center gap-2" @click="showPipelineRun(r.runId)">
              <TBadge :color="statusColor(r.status)" variant="soft" :label="r.status" />
              <span class="flex-fill text-truncate small">{{ time(r.started) }}<template v-if="r.startedBy"> · {{ r.startedBy }}</template></span>
              <TIcon name="chevron-right" class="text-secondary" />
            </button>
          </div>
        </template>
        <p v-else-if="!runs.length" class="text-secondary small mb-0">No runs yet. Run it, and each run is kept here with its trace.</p>
        <div v-else class="list-group list-group-flush">
          <button v-for="r in runs" :key="r.id" type="button" class="list-group-item list-group-item-action d-flex align-items-center gap-2" @click="showRun(r.id)">
            <TBadge :color="statusColor(r.status)" variant="soft" :label="r.status" />
            <span class="flex-fill text-truncate small">
              {{ time(r.started) }} · {{ r.trigger }}<template v-if="r.milliseconds !== null"> · {{ r.milliseconds }} ms</template>
              <span v-if="r.error" class="d-block text-danger text-truncate">{{ r.error }}</span>
            </span>
            <TIcon name="chevron-right" class="text-secondary" />
          </button>
        </div>
      </TSlideover>
    </TCard>
  </TSectionLayout>
</template>

<style scoped>
.pipeline-work { display: flex; flex: 1 1 auto; min-height: 0; }
.pipeline-stage { position: relative; display: flex; flex: 1 1 auto; min-width: 0; min-height: 0; }
.pipeline-nodes { position: absolute; top: 0; right: 0; bottom: 0; z-index: 10; width: 320px; max-width: 100%; background: var(--tblr-bg-surface);
  border-inline-start: 1px solid var(--tblr-border-color); box-shadow: -8px 0 24px rgba(0, 0, 0, 0.08); }
.pipeline-side { position: absolute; top: 0; bottom: 0; z-index: 8; width: 320px; max-width: 100%; display: flex; flex-direction: column;
  background: var(--tblr-bg-surface); box-shadow: 0 0 24px rgba(0, 0, 0, 0.08); }
.pipeline-side-in { left: 0; border-inline-end: 1px solid var(--tblr-border-color); }
.pipeline-side-out { right: 0; border-inline-start: 1px solid var(--tblr-border-color); }
.pipeline-side-heading { display: flex; align-items: center; padding: 0.375rem 0.5rem 0.375rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color);
  font-size: 0.75rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary); }
.pipeline-run-bar { display: flex; align-items: center; gap: 0.5rem; padding: 0.375rem 1rem; flex-shrink: 0; background: var(--tblr-bg-surface-secondary, transparent); }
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
