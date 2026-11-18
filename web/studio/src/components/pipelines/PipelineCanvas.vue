<script setup lang="ts">
// The pipeline canvas (Vue Flow): the stages as lanes from left to right, the nodes in them, and
// the connections from a node's outputs to the next node. Dragging a node into another lane moves
// it to that stage; dragging from an output's handle to a node connects them; Delete removes the
// selected node or connection. Node types come from the palette (drag one onto a lane, or click it
// to add it to the selected node's lane). The pipeline is edited in place; positions are saved
// with it, for the canvas only.
import { computed, ref } from 'vue'
import { MarkerType, VueFlow, useVueFlow, type Connection, type Edge, type EdgeChange, type Node, type NodeChange, type NodeDragEvent } from '@vue-flow/core'
import { Background } from '@vue-flow/background'
import { Controls } from '@vue-flow/controls'
import '@vue-flow/core/dist/style.css'
import '@vue-flow/core/dist/theme-default.css'
import '@vue-flow/controls/dist/style.css'
import type { NodeTypeInfo, PipelineDefinition, PipelineIssue, PipelineNode } from '../../api'
import { GRID, LANE, NODE, STRIDE, arrange, laneOf as laneIn, onGrid } from './layout'
import PipelineNodeCard, { type PipelineNodeData } from './PipelineNodeCard.vue'

const props = defineProps<{ pipeline: PipelineDefinition; nodeTypes: NodeTypeInfo[]; issues: PipelineIssue[]; readOnly: boolean }>()
const selected = defineModel<string | null>('selected', { default: null })

const flowId = `pipeline-${Math.random().toString(36).slice(2)}`
const { screenToFlowCoordinate, fitView } = useVueFlow(flowId)

// ---- Layout: lanes of a fixed width, nodes placed in theirs until they're moved ----
const laneX = (index: number) => index * STRIDE
const typeOf = (key: string) => props.nodeTypes.find(t => t.key.toLowerCase() === key.toLowerCase()) ?? null
const laneOf = (node: PipelineNode) => laneIn(props.pipeline, node) // a node outside the stages sits after them
/** Where a node is drawn: where it was put, or laid out in its lane (see arrange). */
const positions = computed(() => arrange(props.pipeline, n => outputsOf(n).length))
/** A node's outputs: its type's, the values of the setting its outputs come from (a model each), and any its connections use. */
const outputsOf = (node: PipelineNode) => {
  const type = typeOf(node.type)
  const fromSetting = type?.outputsFrom ? settingValues(node, type.outputsFrom) : []
  const declared = [...(type?.outputs ?? ['Success', 'Failure']), ...fromSetting]
  const used = props.pipeline.connections.filter(c => c.from === node.id).map(c => c.output)
  return [...declared, ...used.filter(o => !declared.some(d => d.toLowerCase() === o.toLowerCase()))]
}
const issuesOf = (id: string) => props.issues.filter(i => i.path === `nodes[${id}]` || i.path.startsWith(`nodes[${id}].`))
const laneHeight = computed(() => Math.max(560, ...[...positions.value.values()].map(p => p.y + 260)))
const hasOutside = computed(() => props.pipeline.nodes.some(n => laneOf(n) === props.pipeline.stages.length))

const nodes = computed<Node[]>(() => [
  ...[...props.pipeline.stages, ...(hasOutside.value || !props.pipeline.stages.length ? [{ id: '', name: props.pipeline.stages.length ? 'No stage' : 'Nodes' }] : [])]
    .map((stage, i) => ({
      id: `lane:${stage.id}`, type: 'lane', position: { x: laneX(i), y: 0 }, data: { name: stage.name },
      draggable: false, selectable: false, connectable: false, focusable: false, deletable: false, zIndex: -1,
      style: { width: `${LANE}px`, height: `${laneHeight.value}px` }
    })),
  ...props.pipeline.nodes.map(n => ({
    id: n.id, type: 'pipeline', position: { ...positions.value.get(n.id)! }, selected: n.id === selected.value,
    draggable: !props.readOnly, connectable: !props.readOnly, deletable: !props.readOnly,
    data: { node: n, info: typeOf(n.type), outputs: outputsOf(n), issues: issuesOf(n.id), readOnly: props.readOnly } satisfies PipelineNodeData
  }))
])
const edges = computed<Edge[]>(() => props.pipeline.connections.map((c, i) => {
  const failure = c.output.toLowerCase() === 'failure'
  const broken = props.issues.some(x => x.path === `connections[${i}]` && x.severity === 'Error')
  return {
    id: `${c.from}:${c.output}->${c.to}`, source: c.from, sourceHandle: c.output, target: c.to, deletable: !props.readOnly,
    label: c.output.toLowerCase() === 'success' ? undefined : c.output, markerEnd: MarkerType.ArrowClosed,
    class: ['pipeline-edge', { failure, broken }]
  }
}))

function settingValues(node: PipelineNode, name: string): string[] {
  const key = Object.keys(node.settings).find(k => k.toLowerCase() === name.toLowerCase())
  const value = key === undefined ? undefined : node.settings[key]
  return Array.isArray(value) ? value.map(String).filter(Boolean) : typeof value === 'string' && value ? [value] : []
}

// ---- Editing ----
/** A node moved (dragged, or nudged with the arrow keys): it stays there, in the stage of the lane it's in. */
function place(id: string, at: { x: number; y: number }) {
  const node = props.pipeline.nodes.find(n => n.id === id)
  if (!node) return
  const position = { x: onGrid(at.x), y: onGrid(at.y) }
  if (node.position?.x !== position.x || node.position?.y !== position.y) node.position = position
  const lane = Math.floor((at.x + NODE / 2) / STRIDE)
  const stage = props.pipeline.stages[lane]
  if (stage) { if (node.stage !== stage.id) node.stage = stage.id }
  else if (lane >= props.pipeline.stages.length && node.stage) node.stage = null
}
function onDragStop(event: NodeDragEvent) {
  for (const moved of event.nodes) place(moved.id, moved.position)
}
function onConnect(connection: Connection) {
  if (props.readOnly || !connection.sourceHandle || connection.source === connection.target) return
  const output = connection.sourceHandle
  if (props.pipeline.connections.some(c => c.from === connection.source && c.output === output && c.to === connection.target)) return
  props.pipeline.connections.push({ from: connection.source, output, to: connection.target })
}
function onNodesChange(changes: NodeChange[]) {
  for (const change of changes) {
    if (change.type === 'remove' && !change.id.startsWith('lane:')) removeNode(change.id)
    // Selected with the keyboard. Letting go is the pane's click or Escape: Vue Flow also lets go
    // when the nodes are drawn again after a change, which would lose the node just clicked.
    if (change.type === 'select' && change.selected && !change.id.startsWith('lane:')) selected.value = change.id
  }
}
function onEdgesChange(changes: EdgeChange[]) {
  for (const change of changes) {
    if (change.type !== 'remove') continue
    const i = props.pipeline.connections.findIndex(c => `${c.from}:${c.output}->${c.to}` === change.id)
    if (i >= 0) props.pipeline.connections.splice(i, 1)
  }
}
function removeNode(id: string) {
  const i = props.pipeline.nodes.findIndex(n => n.id === id)
  if (i < 0) return
  props.pipeline.nodes.splice(i, 1)
  props.pipeline.connections = props.pipeline.connections.filter(c => c.from !== id && c.to !== id)
  if (selected.value === id) selected.value = null
}

/** An id from the node type's key ("SplitNames" → "split-names"), unique in the pipeline. */
function newId(key: string) {
  const base = key.replace(/([a-z0-9])([A-Z])/g, '$1-$2').replace(/[^A-Za-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '').toLowerCase().slice(0, 56) || 'node'
  let id = base
  for (let n = 2; props.pipeline.nodes.some(x => x.id === id); n++) id = `${base}-${n}`
  return id
}
function add(key: string, at?: { x: number; y: number }) {
  if (props.readOnly) return
  const near = props.pipeline.nodes.find(n => n.id === selected.value)
  const lane = at ? Math.floor((at.x + NODE / 2) / STRIDE) : near ? laneOf(near) : 0
  const stage = props.pipeline.stages[lane]?.id ?? null
  const node: PipelineNode = {
    id: newId(key), type: key, name: null, stage, worker: 'default', settings: {},
    retry: { attempts: 3, delaySeconds: 30, whenQuiet: false },
    position: at ? { x: onGrid(at.x), y: onGrid(at.y) } : null
  }
  props.pipeline.nodes.push(node)
  // Clicked in the palette: the next place in its lane, kept.
  if (!at) node.position = arrange(props.pipeline, n => outputsOf(n).length).get(node.id) ?? null
  selected.value = node.id
}
/** Lays every node out again, lane by lane in the order items reach them. */
function tidy() {
  if (props.readOnly) return
  for (const [id, at] of arrange(props.pipeline, n => outputsOf(n).length, true)) {
    const node = props.pipeline.nodes.find(n => n.id === id)
    if (node) node.position = at
  }
  setTimeout(fitNodes, 0)
}
/** Moves the selected node by a few pixels (the arrow keys). */
function nudge(dx: number, dy: number) {
  const at = selected.value ? positions.value.get(selected.value) : undefined
  if (!props.readOnly && at && selected.value) place(selected.value, { x: at.x + dx, y: at.y + dy })
}
/** Selects a node and brings it into view. */
function focus(id: string) {
  if (!props.pipeline.nodes.some(n => n.id === id)) return
  selected.value = id
  fitView({ nodes: [id], maxZoom: 1, padding: 1.2, duration: 250 })
}
/** Shows the pipeline's nodes at up to full size (the lanes run on); with none, the first lanes. */
function fitNodes() {
  const ids = props.pipeline.nodes.map(n => n.id)
  if (ids.length) fitView({ nodes: ids, padding: 0.25, maxZoom: 1 })
  else fitView({ nodes: props.pipeline.stages.slice(0, 2).map(s => `lane:${s.id}`), padding: 0.1, maxZoom: 1 })
}
defineExpose({ add, removeNode, tidy, focus, nudge, fit: fitNodes, fitAll: () => fitView({ padding: 0.05 }) })

// ---- Dropping from the palette ----
const dragging = ref(false)
function onDragOver(event: DragEvent) {
  if (props.readOnly || !event.dataTransfer?.types.includes('application/x-gears-node-type')) return
  event.preventDefault()
  event.dataTransfer.dropEffect = 'copy'
  dragging.value = true
}
function onDrop(event: DragEvent) {
  dragging.value = false
  const key = event.dataTransfer?.getData('application/x-gears-node-type')
  if (!key || props.readOnly) return
  event.preventDefault()
  const at = screenToFlowCoordinate({ x: event.clientX, y: event.clientY })
  add(key, { x: at.x - NODE / 2, y: at.y - 24 })
}
</script>

<template>
  <div :class="['pipeline-canvas', { dragging }]" @dragover="onDragOver" @dragleave="dragging = false" @drop="onDrop">
    <VueFlow :id="flowId" :nodes="nodes" :edges="edges" :min-zoom="0.25" :max-zoom="1.75" :default-viewport="{ x: 24, y: 16, zoom: 0.9 }"
      :nodes-draggable="!readOnly" :nodes-connectable="!readOnly" :elements-selectable="true" :delete-key-code="readOnly ? null : ['Delete', 'Backspace']"
      :select-nodes-on-drag="false" disable-keyboard-a11y :snap-to-grid="true" :snap-grid="[GRID, GRID]"
      @node-drag-stop="onDragStop" @connect="onConnect" @nodes-change="onNodesChange" @edges-change="onEdgesChange" @node-click="({ node }) => { if (node.type === 'pipeline') selected = node.id }" @pane-click="selected = null" @pane-ready="fitNodes">
      <template #node-lane="{ data }">
        <div class="pipeline-lane"><div class="pipeline-lane-title">{{ data.name }}</div></div>
      </template>
      <template #node-pipeline="{ data, selected: isSelected }">
        <PipelineNodeCard :data="data" :selected="isSelected" />
      </template>
      <Background :gap="16" pattern-color="var(--tblr-border-color)" />
      <Controls :show-interactive="false" position="bottom-right" />
    </VueFlow>
  </div>
</template>

<style scoped>
.pipeline-canvas { position: relative; flex: 1 1 auto; min-height: 0; min-width: 0; background: var(--tblr-bg-surface-secondary, var(--tblr-body-bg)); }
@media (max-width: 991.98px) { .pipeline-canvas { flex: none; height: 420px; } }
.pipeline-canvas.dragging { outline: 2px dashed var(--tblr-primary); outline-offset: -4px; }
.pipeline-lane { width: 100%; height: 100%; border-radius: var(--tblr-border-radius-lg, 8px); background: color-mix(in srgb, var(--tblr-bg-surface) 70%, transparent);
  border: 1px solid var(--tblr-border-color); pointer-events: none; }
.pipeline-lane-title { padding: 0.625rem 0.875rem; font-size: 0.75rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary);
  border-bottom: 1px solid var(--tblr-border-color); }
:deep(.vue-flow__node-lane) { pointer-events: none; }
:deep(.vue-flow__node-pipeline) { padding: 0; border: 0; background: none; box-shadow: none; }
:deep(.vue-flow__edge.pipeline-edge .vue-flow__edge-path) { stroke: var(--tblr-primary); stroke-width: 2; }
:deep(.vue-flow__edge.pipeline-edge.failure .vue-flow__edge-path) { stroke: var(--tblr-danger); stroke-dasharray: 5 4; }
:deep(.vue-flow__edge.pipeline-edge.broken .vue-flow__edge-path) { stroke: var(--tblr-danger); stroke-dasharray: 2 3; }
:deep(.vue-flow__edge.selected .vue-flow__edge-path) { stroke-width: 3; }
:deep(.vue-flow__edge-textbg) { fill: var(--tblr-bg-surface); }
:deep(.vue-flow__edge-text) { fill: var(--tblr-secondary); font-size: 11px; }
:deep(.vue-flow__controls) { box-shadow: none; border: 1px solid var(--tblr-border-color); border-radius: 6px; overflow: hidden; }
:deep(.vue-flow__controls-button) { background: var(--tblr-bg-surface); border-color: var(--tblr-border-color); fill: var(--tblr-body-color); }
:deep(.vue-flow__arrowhead polyline) { stroke: var(--tblr-secondary); fill: var(--tblr-secondary); }
</style>
