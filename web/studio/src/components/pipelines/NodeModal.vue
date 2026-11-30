<script setup lang="ts">
// A node, opened from the canvas (double-click, or Enter on the selected node): what comes in on
// the left, its Parameters (the settings its node type declares) and Settings (name, id, stage,
// worker, retries, connections) in the middle with Execute step, and what it sent on, on the right.
// The input is what the steps before it sent this way the last time they were executed (executing
// one that hasn't been executes it first); a first step runs once, with sample values if it's given
// any. Execute step runs Gears' own node types on the server, as a dry run.
import { computed, ref, watch } from 'vue'
import { api, appStubOf, errorText, type TriggerItemsResult, type RunNodeProfile, type EnvironmentSlug, type JsonValue, type NodeTypeInfo, type PipelineChoices, type PipelineDefinition, type PipelineIssue, type StepResult, type WorkItemStatus } from '../../api'
import { session } from '../../session'
import PipelineInspector from './PipelineInspector.vue'
import StepItems, { type ShownItem } from './StepItems.vue'
import RunItems from './RunItems.vue'
import ItemPath from './ItemPath.vue'
import ProfileTable from './ProfileTable.vue'

/** A pipeline run shown on the canvas: the Output side lists the node's items in it. */
export interface ShownRun {
  kind: EnvironmentSlug; runId: string; counts: Record<string, { status: WorkItemStatus; count: number }[]>; version: number
  /** When its states were deleted (it can't be rerun or rolled back). */
  statesDeleted?: string | null
}

/** A node's last Execute step, and its settings then (to tell when it's changed since). */
export interface Execution { result: StepResult; settings: string; at: number }
/** Where the open node's input comes from. */
export type StepInput =
  | { kind: 'first' }
  | { kind: 'from'; sources: { id: string; label: string; output: string; items: ShownItem[] | null }[] }

const props = defineProps<{
  pipeline: PipelineDefinition; nodeId: string | null; nodeTypes: NodeTypeInfo[]; issues: PipelineIssue[]; readOnly: boolean
  choices?: PipelineChoices; projectId: string; executions: Record<string, Execution>; running: string | null; input: StepInput | null
  /** Sample values for a first step, as JSON (an object, or a list of them). */
  sample: string
  /** The pipeline run on the canvas, if one is. */
  run?: ShownRun | null
  /** Whether the viewer may decide held items. */
  canDecide?: boolean
  /** Whether it's a pipeline's or a workflow's: a Page action sends a workflow its rows together. */
  kind?: 'pipeline' | 'workflow'
}>()
const open = defineModel<boolean>('open', { default: false })
/** Execute step: the node, and with several sources the one shown, whose items alone it runs over (Trigger-Models-Plan decision 10). */
const emit = defineEmits<{ execute: [id: string, from?: { id: string; output: string }]; remove: [id: string]; 'update:sample': [text: string]; decided: [] }>()
/** The run item whose path the Output side shows, if one. */
const pathItem = ref<string | null>(null)
watch(() => [props.nodeId, props.run?.runId], () => { pathItem.value = null })
/** A node as the path names it: its name, its type's, or its id. */
const labelOf = (id: string) => {
  const n = props.pipeline.nodes.find(x => x.id === id)
  return n?.name || (n && props.nodeTypes.find(t => t.key.toLowerCase() === n.type.toLowerCase())?.name) || id
}

const node = computed(() => props.pipeline.nodes.find(n => n.id === props.nodeId) ?? null)

// ---- An Analyze node in a run: its profile, beside its items ----
const analyzes = computed(() => node.value?.type.toLowerCase() === 'analyze')
const runView = ref<'profile' | 'items'>('profile')
const profile = ref<RunNodeProfile | null>(null)
const profileError = ref('')
watch(() => [props.run?.runId, props.run?.version, node.value?.id, analyzes.value] as const, async () => {
  if (!props.run || !node.value || !analyzes.value) { profile.value = null; return }
  try {
    profile.value = (await api.runProfile(props.projectId, props.run.kind, props.run.runId, node.value.id))[0] ?? null
    profileError.value = ''
  } catch (e) {
    profileError.value = errorText(e, "The profile couldn't be read.")
  }
}, { immediate: true })
const info = computed(() => node.value ? props.nodeTypes.find(t => t.key.toLowerCase() === node.value!.type.toLowerCase()) ?? null : null)
const title = computed(() => node.value?.name || info.value?.name || node.value?.type || '')
const tab = ref('parameters')
watch(() => props.nodeId, () => { tab.value = 'parameters' })

/** Gears' own node types run here; a developer's (and Code, built into the Worker) only in the Worker. */
const executable = computed(() => !!info.value?.standard && !info.value.workerOnly)
const whyNot = computed(() => info.value?.workerOnly
  ? 'Its code is built into the Worker: start a run to see what it does. Its compile errors show with its parameters.'
  : 'It\'s your own node type: run the pipeline in the Worker to see what it does.')
const execution = computed(() => props.nodeId ? props.executions[props.nodeId] ?? null : null)
const stale = computed(() => !!execution.value && !!node.value && execution.value.settings !== JSON.stringify(node.value.settings))
const busy = computed(() => props.running !== null)

// The input: a source at a time when it comes from several.
const source = ref(0)
watch(() => props.nodeId, () => { source.value = 0 })
const sources = computed(() => props.input?.kind === 'from' ? props.input.sources : [])
const current = computed(() => sources.value[source.value] ?? sources.value[0] ?? null)
// ---- The first input item, for the {{ }} fields (Trigger-Models-Plan step 8) ----
type Values = Record<string, unknown>
const isValues = (v: unknown): v is Values => !!v && typeof v === 'object' && !Array.isArray(v)
/** The first item of test data (an object, or a list of them). */
const firstOf = (data: unknown): Values | null => isValues(data) ? data : Array.isArray(data) && isValues(data[0]) ? data[0] : null
/**
 * What the node gets: the source shown's items from the last execution; else, from a first step
 * before it, its test data or (a trigger with a model) its shape; for a first step, its own starting values.
 */
const inputSample = computed<Values | null>(() => {
  if (props.input?.kind === 'first') {
    try { return firstOf(props.sample.trim() ? JSON.parse(props.sample) : null) ?? (isValues(sends.value) ? sends.value : null) } catch { return null }
  }
  const shown = current.value
  if (!shown) return null
  const executed = shown.items?.[0]?.state.values
  if (isValues(executed)) return executed
  const before = props.pipeline.nodes.find(n => n.id === shown.id)
  if (before && !props.pipeline.connections.some(c => c.to === before.id)) return firstOf(before.testData) ?? null
  return null
})

function executeShown() {
  if (!node.value) return
  const shown = sources.value.length > 1 ? current.value : null
  emit('execute', node.value.id, shown ? { id: shown.id, output: shown.output } : undefined)
}
const sampleError = computed(() => {
  if (!props.sample.trim()) return undefined
  try {
    const parsed = JSON.parse(props.sample)
    const list = Array.isArray(parsed) ? parsed : [parsed]
    return list.every(v => v && typeof v === 'object' && !Array.isArray(v)) ? undefined : 'Write an object of values, or a list of them.'
  } catch (e) {
    return e instanceof Error ? e.message : 'It isn\'t JSON.'
  }
})

// A trigger with a model (Trigger-Models-Plan step 5): what it sends follows its model, asked of the
// server as its settings change; Generate test data makes items in that shape.
const modelTriggers = new Set(['manualtrigger', 'pageactiontrigger', 'recordchangedtrigger', 'exploreractiontrigger'])
const takesModel = computed(() => !!node.value && modelTriggers.has(node.value.type.toLowerCase()))
const shaped = ref<TriggerItemsResult | null>(null)
const shapeError = ref('')
let shapeTimer: ReturnType<typeof setTimeout> | undefined
const shapeKey = computed(() => takesModel.value && open.value && node.value ? `${node.value.type}|${JSON.stringify(node.value.settings)}|${props.kind}` : '')
watch(shapeKey, key => {
  clearTimeout(shapeTimer)
  if (!key) { shaped.value = null; return }
  shapeTimer = setTimeout(async () => {
    try {
      shaped.value = await api.triggerItems(props.projectId, { type: node.value!.type, settings: node.value!.settings, count: 1, seed: 1, kind: props.kind })
      shapeError.value = ''
    } catch (e) {
      shaped.value = null
      shapeError.value = errorText(e, 'What it sends couldn\'t be worked out.')
    }
  }, 300)
}, { immediate: true })
const testCount = ref(3)
let seed = 0
const generating = ref(false)
async function generate() {
  if (!node.value) return
  if (props.sample.trim() && !confirm('Replace its test data with new records?')) return
  generating.value = true
  try {
    const made = await api.triggerItems(props.projectId, { type: node.value.type, settings: node.value.settings, count: testCount.value, seed: ++seed, kind: props.kind })
    shapeError.value = ''
    emit('update:sample', JSON.stringify(made.items.length === 1 ? made.items[0] : made.items, null, 2))
  } catch (e) {
    shapeError.value = errorText(e, 'Test data couldn\'t be made.')
  } finally {
    generating.value = false
  }
}

// A trigger that says what it sends: its fields (each a path, its kind and an example), and an example to start with.
const sends = computed(() => (takesModel.value ? shaped.value?.sends : null) ?? info.value?.sends ?? null)
/** A field the steps after it read, as an expression shows it. */
const firstField = computed(() => sentFields.value.find(f => f.kind !== 'list')?.path ?? null)
const sentFields = computed(() => sends.value ? fieldsOf(sends.value) : [])
function fieldsOf(value: JsonValue, path = ''): { path: string; kind: string; example: string }[] {
  if (value && typeof value === 'object' && !Array.isArray(value))
    return Object.entries(value).flatMap(([key, v]) => fieldsOf(v, path ? `${path}.${key}` : key))
  const kind = value === null ? 'text or empty' : Array.isArray(value) ? 'list' : typeof value === 'number' ? 'number' : typeof value === 'boolean' ? 'yes or no'
    : typeof value === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(value) ? 'date and time' : 'text'
  return [{ path, kind, example: value === null ? 'empty' : JSON.stringify(value) }]
}
function fillExample() {
  if (sends.value) emit('update:sample', JSON.stringify(sends.value, null, 2))
}

// The output: how it went, what it would have written, then the items.
const outputItems = computed<ShownItem[]>(() => execution.value?.result.items.map(i => ({ output: i.output, state: i.state })) ?? [])
const summary = computed(() => {
  const outcomes = execution.value?.result.outcomes ?? []
  const by = new Map<string, number>()
  for (const o of outcomes) by.set(o.outcome, (by.get(o.outcome) ?? 0) + 1)
  return [...by.entries()]
})
const messages = computed(() => [...new Set((execution.value?.result.outcomes ?? []).filter(o => o.outcome !== 'Success' && o.message).map(o => o.message!))].slice(0, 5))
const outcomeColor = (outcome: string) => outcome === 'Success' ? 'success' : outcome === 'Review' ? 'warning' : outcome === 'Failure' ? 'error' : 'neutral'
// A web hook's address in the environment shown: each environment has its own.
const stub = ref('')
watch(() => props.projectId, async id => { stub.value = await appStubOf(id) }, { immediate: true })
const hookAddress = computed(() => {
  if (node.value?.type.toLowerCase() !== 'webhooktrigger') return null
  const path = String(node.value.settings.path ?? '').trim().replace(/^\/+|\/+$/g, '')
  return `${window.location.origin}/hooks/${session.environment}/${stub.value}/${path || '{path}'}`
})
const when = computed(() => execution.value ? new Date(execution.value.at).toLocaleTimeString() : '')
</script>

<template>
  <TModal v-model:open="open" size="full" :title="title">
    <template #header>
      <div v-if="node" class="d-flex align-items-center gap-2 w-100 me-2" style="min-width: 0">
        <TIcon :name="info ? 'box' : 'box-off'" class="text-secondary fs-2" />
        <div style="min-width: 0">
          <h5 class="modal-title text-truncate">{{ title }}</h5>
          <div class="small text-secondary text-truncate"><code>{{ node.id }}</code><template v-if="node.name || !info"> · {{ info?.name ?? node.type }}</template><template v-if="info?.category"> · {{ info.category }}</template></div>
        </div>
        <div class="ms-auto d-flex align-items-center gap-2">
          <TTooltip :text="executable ? 'Run it over the input, on the server. A dry run: nothing is written.' : info?.workerOnly ? 'Code runs only in the Worker.' : 'Your own node types run only in the Worker.'">
            <TButton icon="player-play" label="Execute step" :loading="running === node.id" :disabled="!executable || busy || readOnly || !!sampleError" @click="executeShown" />
          </TTooltip>
          <TButton v-if="!readOnly" variant="ghost" color="error" icon="trash" aria-label="Remove the node" @click="emit('remove', node.id)" />
        </div>
      </div>
    </template>

    <div v-if="node" class="node-modal">
      <!-- Input -->
      <section class="node-modal-pane" aria-label="Input">
        <div class="node-modal-heading">
          <span>Input</span>
          <TSelect v-if="sources.length > 1" v-model="source" size="sm" aria-label="From" class="ms-auto node-modal-from"
            :items="sources.map((s, i) => ({ label: `${s.label} · ${s.output}`, value: i }))" />
          <span v-else-if="current" class="ms-auto small text-secondary text-truncate">From <code>{{ current.id }}</code> · {{ current.output }}</span>
        </div>
        <TEmpty v-if="run" icon="route" title="Each item's own way in"
          description="This node's items in the run are on the right. Open one to see the values it arrived with, and what each node before it changed." />
        <div v-else-if="input?.kind === 'first'" class="p-3 vstack gap-2 overflow-auto">
          <p v-if="takesModel" class="small text-secondary mb-0">
            Nothing comes before it: a run starts here with what it sends{{ shaped?.model ? `, in ${shaped.model}'s shape` : '' }}. Generate test data in that shape, or write your own.
          </p>
          <p v-else-if="sends" class="small text-secondary mb-0">
            Nothing comes before it: a run starts here with the item it sends. Fill in an example to test the steps after it, and change its values to a real file's.
          </p>
          <p v-else class="small text-secondary mb-0">Nothing comes before it: it runs once, with an empty item, as a run starts it. Give it values to start with, if it reads them.</p>
          <TAlert v-if="shapeError" color="warning" :title="shapeError" class="mb-0" />
          <div v-else-if="takesModel && shaped?.note" class="small text-secondary" data-testid="trigger-note">{{ shaped.note }}</div>
          <div v-if="takesModel && sends" class="d-flex align-items-end gap-2" data-testid="generate-test-data">
            <TFormField label="Records" class="mb-0" style="width: 6rem">
              <TInput v-model.number="testCount" type="number" min="1" max="50" size="sm" :disabled="readOnly" aria-label="How many records" />
            </TFormField>
            <TButton size="sm" icon="wand" label="Generate test data" :loading="generating" :disabled="readOnly || !(testCount >= 1 && testCount <= 50)" @click="generate" />
          </div>
          <div v-if="sends" class="vstack gap-1">
            <div class="d-flex align-items-center gap-2">
              <span class="small fw-medium">What it sends</span>
              <TButton v-if="!takesModel" class="ms-auto" size="sm" variant="outline" color="neutral" icon="wand" label="Example" :disabled="readOnly"
                title="Fill Starting values with an example of the item, in its shape" @click="fillExample" />
            </div>
            <table class="table table-sm small mb-0 sent-fields">
              <thead><tr><th>Field</th><th>Kind</th><th>Example</th></tr></thead>
              <tbody>
                <tr v-for="f in sentFields" :key="f.path">
                  <td><code>{{ f.path }}</code></td><td class="text-secondary">{{ f.kind }}</td><td class="text-secondary text-break">{{ f.example }}</td>
                </tr>
              </tbody>
            </table>
            <div v-if="firstField" class="small text-secondary">The steps after it read these as <code>{{ '{' + '{ ' + firstField + ' }' + '}' }}</code>.</div>
          </div>
          <TFormField label="Starting values (JSON)" :error="sampleError"
            hint="An object, or a list of them for several items. Saved with the flow as its test data: Execute step and Run start from it, real runs never do.">
            <TTextarea class="font-monospace" :rows="8" :model-value="sample" :disabled="readOnly" :placeholder="sends ? 'Example fills this in' : '{ &quot;Account&quot;: &quot;A-1&quot; }'"
              @update:model-value="v => emit('update:sample', v ?? '')" />
          </TFormField>
        </div>
        <TEmpty v-else-if="current && current.items === null" icon="player-play" :title="`${current.label} hasn't been executed`"
          description="Its output is this step's input. Executing this step executes it first.">
          <TButton size="sm" color="neutral" icon="player-play" :label="`Execute ${current.label}`" :disabled="busy || readOnly" :loading="running === current.id" @click="emit('execute', current.id)" />
        </TEmpty>
        <StepItems v-else-if="current" :items="current.items ?? []" :empty="`${current.label} sent nothing out of ${current.output}.`" />
      </section>

      <!-- Parameters and Settings -->
      <section class="node-modal-pane node-modal-middle" aria-label="Parameters and settings">
        <div class="px-3 pt-2">
          <TTabs v-model="tab" :items="[{ label: 'Parameters', value: 'parameters' }, { label: 'Settings', value: 'settings' }]" />
        </div>
        <div class="flex-fill overflow-auto p-3" style="min-height: 0">
          <p v-if="info?.description && tab === 'parameters'" class="small text-secondary">{{ info.description }}</p>
          <div v-if="hookAddress && tab === 'parameters'" class="node-modal-address mb-3">
            <div class="small text-secondary mb-1">Its address in this environment (each has its own)</div>
            <div class="d-flex align-items-center gap-2">
              <code class="text-truncate flex-fill" :title="hookAddress">{{ hookAddress }}</code>
              <TCopyButton :text="hookAddress" size="sm" />
            </div>
          </div>
          <PipelineInspector embedded :section="tab === 'parameters' ? 'parameters' : 'settings'" :pipeline="pipeline" :node="node" :node-types="nodeTypes"
            :issues="issues" :read-only="readOnly" :choices="choices" :project-id="projectId" :sample="inputSample" />
        </div>
      </section>

      <!-- Output -->
      <section class="node-modal-pane" aria-label="Output">
        <div class="node-modal-heading">
          <span>Output</span>
          <span v-if="run" class="ms-auto small text-secondary">In the run on the canvas</span>
          <span v-else-if="execution" class="ms-auto small text-secondary text-truncate">
            {{ when }} · {{ execution.result.milliseconds }} ms
            <TBadge v-if="stale" color="warning" variant="soft" label="Changed since" class="ms-1" />
          </span>
        </div>
        <div v-if="run && analyzes && !pathItem" class="d-flex align-items-center gap-2 px-3 py-2 border-bottom">
          <TTabs v-model="runView" variant="segmented" size="sm" :items="[{ label: 'Profile', value: 'profile' }, { label: 'Items', value: 'items' }]" />
          <span v-if="profile && runView === 'profile'" class="small text-secondary text-truncate">
            {{ profile.items.toLocaleString() }} {{ profile.items === 1 ? 'item' : 'items' }}<template v-if="profile.target"> · against {{ profile.target }}</template>
          </span>
        </div>
        <div v-if="run && analyzes && !pathItem && runView === 'profile'" class="node-modal-profile">
          <div v-if="profileError" class="text-danger small p-3">{{ profileError }}</div>
          <ProfileTable v-else compact :properties="profile?.properties ?? []" :target="profile?.target" />
        </div>
        <ItemPath v-else-if="run && pathItem" :project-id="projectId" :kind="run.kind" :item-id="pathItem" :node-label="labelOf" :can-decide="canDecide"
          @back="pathItem = null" @decided="emit('decided')" />
        <RunItems v-else-if="run" :project-id="projectId" :kind="run.kind" :run-id="run.runId" :node-id="node.id" :counts="run.counts[node.id] ?? []"
          :version="run.version" :can-decide="canDecide" :node-label="labelOf(node.id)" :states-deleted="run.statesDeleted" @open="id => pathItem = id" @decided="emit('decided')" />
        <div v-else-if="running === node.id" class="d-flex align-items-center justify-content-center gap-2 p-4 text-secondary"><TSpinner size="sm" /> Executing…</div>
        <TEmpty v-else-if="!execution" icon="player-play" :title="executable ? 'Not executed yet' : 'Runs only in the Worker'"
          :description="executable ? 'Execute step runs it over the input on the server, writing nothing, and shows what it sends on.' : whyNot" />
        <template v-else>
          <div class="node-modal-summary">
            <div class="d-flex flex-wrap gap-1">
              <TBadge v-for="[outcome, count] in summary" :key="outcome" :color="outcomeColor(outcome)" variant="soft" :label="`${count} ${outcome}`" />
            </div>
            <ul v-if="messages.length" class="small mb-0 ps-3">
              <li v-for="m in messages" :key="m">{{ m }}</li>
            </ul>
            <div v-for="w in execution.result.writes" :key="w.model" class="small text-secondary">
              <TIcon name="database" /> Would {{ [w.inserted ? `add ${w.inserted}` : '', w.updated ? `update ${w.updated}` : ''].filter(Boolean).join(' and ') }}
              in <code>{{ w.model }}</code>: a dry run writes nothing.
            </div>
            <TAlert v-for="(line, i) in execution.result.log" :key="i" color="warning" :title="line" class="mb-0" />
          </div>
          <StepItems :items="outputItems" :total="execution.result.total" empty="It sent nothing on." class="flex-fill" />
        </template>
      </section>
    </div>
  </TModal>
</template>

<style scoped>
/* A trigger's fields: what it sends. */
.sent-fields th { font-weight: 500; color: var(--tblr-secondary); }
.sent-fields td, .sent-fields th { padding: 0.2rem 0.4rem; }
.node-modal { display: grid; grid-template-columns: minmax(0, 1fr) minmax(22rem, 1.1fr) minmax(0, 1fr); height: calc(100vh - 11rem); min-height: 24rem;
  margin: calc(-1 * var(--tblr-modal-padding, 1rem)); }
.node-modal-pane { display: flex; flex-direction: column; min-height: 0; min-width: 0; background: var(--tblr-bg-surface-secondary, var(--tblr-body-bg)); }
.node-modal-profile { flex: 1 1 auto; min-height: 0; overflow: auto; background: var(--tblr-bg-surface); }
.node-modal-middle { background: var(--tblr-bg-surface); border-inline: 1px solid var(--tblr-border-color); }
.node-modal-heading { display: flex; align-items: center; gap: 0.5rem; padding: 0.625rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color);
  font-size: 0.75rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary); min-height: 2.75rem; }
.node-modal-heading > :not(:first-child) { text-transform: none; letter-spacing: normal; font-weight: normal; }
.node-modal-from { max-width: 16rem; }
.node-modal-address { padding: 0.5rem 0.75rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary, transparent); }
.node-modal-summary { display: flex; flex-direction: column; gap: 0.5rem; padding: 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
@media (max-width: 991.98px) {
  .node-modal { grid-template-columns: minmax(0, 1fr); height: auto; }
  .node-modal-middle { border-inline: 0; border-block: 1px solid var(--tblr-border-color); }
  .node-modal-pane { min-height: 16rem; }
}
</style>
