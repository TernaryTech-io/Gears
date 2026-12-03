<script setup lang="ts">
// The pipeline canvas (Vue Flow): its nodes, the connections from a node's outputs to the next
// node, and, when the pipeline has stages, the stages as lanes from left to right (dragging a node
// into another lane moves it to that stage). Without stages the canvas is open, and the layout puts
// a column per step. Dragging from an output's handle to a node connects them; Delete removes the
// selected node, connection or group. Node types come from the node list (the round + opens it):
// drag one onto the canvas, or click it to add it after the selected node, connected to it.
// Double-clicking a node opens it (the node modal).
// Groups are labelled rectangles drawn around nodes, only for looks: drawn with Group, renamed by
// double-clicking their label, resized from their corner, and moved with what's inside them.
// The pipeline is edited in place; positions and groups are saved with it, for the canvas only.
import { computed, ref } from 'vue'
import { MarkerType, VueFlow, useVueFlow, type Connection, type Edge, type EdgeChange, type Node, type NodeChange, type NodeDragEvent } from '@vue-flow/core'
import { Background } from '@vue-flow/background'
import { Controls } from '@vue-flow/controls'
import '@vue-flow/core/dist/style.css'
import '@vue-flow/core/dist/theme-default.css'
import '@vue-flow/controls/dist/style.css'
import type { CanvasGroup, NodeTypeInfo, PipelineDefinition, PipelineIssue, PipelineNode } from '../../api'
import { GRID, LANE, NODE, STRIDE, arrange, heightOf, laneOf as laneIn, onGrid } from './layout'
import PipelineNodeCard, { type PipelineNodeData } from './PipelineNodeCard.vue'

const props = defineProps<{
  pipeline: PipelineDefinition; nodeTypes: NodeTypeInfo[]; issues: PipelineIssue[]; readOnly: boolean
  /** Each executed node's last Execute step, for its counts. */
  ran?: Record<string, PipelineNodeData['ran']>
}>()
const selected = defineModel<string | null>('selected', { default: null })
const emit = defineEmits<{ 'open-nodes': []; 'open-node': [id: string] }>()

const flowId = `pipeline-${Math.random().toString(36).slice(2)}`
const { screenToFlowCoordinate, fitView, viewport } = useVueFlow(flowId)

// ---- Layout: lanes of a fixed width when there are stages, nodes placed until they're moved ----
const laneX = (index: number) => index * STRIDE
const typeOf = (key: string) => props.nodeTypes.find(t => t.key.toLowerCase() === key.toLowerCase()) ?? null
const laneOf = (node: PipelineNode) => laneIn(props.pipeline, node) // a node outside the stages sits after them
const staged = computed(() => props.pipeline.stages.length > 0)
/** Where a node is drawn: where it was put, or laid out (see arrange). */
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
const groups = computed(() => props.pipeline.groups ?? [])
const selectedGroup = ref<string | null>(null)

const nodes = computed<Node[]>(() => [
  ...(staged.value ? [...props.pipeline.stages, ...(hasOutside.value ? [{ id: '', name: 'No stage' }] : [])] : [])
    .map((stage, i) => ({
      id: `lane:${stage.id}`, type: 'lane', position: { x: laneX(i), y: 0 }, data: { name: stage.name },
      draggable: false, selectable: false, connectable: false, focusable: false, deletable: false, zIndex: -2,
      style: { width: `${LANE}px`, height: `${laneHeight.value}px` }
    })),
  ...groups.value.map(g => ({
    id: `group:${g.id}`, type: 'group', position: { x: g.x, y: g.y }, data: { group: g }, selected: g.id === selectedGroup.value,
    draggable: !props.readOnly, selectable: true, connectable: false, deletable: !props.readOnly, zIndex: -1,
    style: { width: `${g.width}px`, height: `${g.height}px` }
  })),
  ...props.pipeline.nodes.map(n => ({
    id: n.id, type: 'pipeline', position: { ...positions.value.get(n.id)! }, selected: n.id === selected.value,
    draggable: !props.readOnly, connectable: !props.readOnly, deletable: !props.readOnly,
    data: { node: n, info: typeOf(n.type), outputs: outputsOf(n), issues: issuesOf(n.id), readOnly: props.readOnly, ran: props.ran?.[n.id] ?? null } satisfies PipelineNodeData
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
  // Texts, or objects with a name (a Branch node's cases).
  const nameOf = (v: unknown) => v && typeof v === 'object' ? String((v as Record<string, unknown>).name ?? '').trim() : String(v ?? '').trim()
  return Array.isArray(value) ? value.map(nameOf).filter(Boolean) : typeof value === 'string' && value ? [value] : []
}

// ---- Editing ----
/** A node moved (dragged, or nudged with the arrow keys): it stays there, in the stage of the lane it's in. */
function place(id: string, at: { x: number; y: number }) {
  const node = props.pipeline.nodes.find(n => n.id === id)
  if (!node) return
  const position = { x: onGrid(at.x), y: onGrid(at.y) }
  if (node.position?.x !== position.x || node.position?.y !== position.y) node.position = position
  if (!staged.value) return
  const lane = Math.floor((at.x + NODE / 2) / STRIDE)
  const stage = props.pipeline.stages[lane]
  if (stage) { if (node.stage !== stage.id) node.stage = stage.id }
  else if (lane >= props.pipeline.stages.length && node.stage) node.stage = null
}
function onDragStop(event: NodeDragEvent) {
  for (const moved of event.nodes) {
    if (moved.id.startsWith('group:')) moveGroup(moved.id.slice(6), moved.position, true)
    else place(moved.id, moved.position)
  }
  carried = null
}
function onConnect(connection: Connection) {
  if (props.readOnly || !connection.sourceHandle || connection.source === connection.target) return
  const output = connection.sourceHandle
  if (props.pipeline.connections.some(c => c.from === connection.source && c.output === output && c.to === connection.target)) return
  props.pipeline.connections.push({ from: connection.source, output, to: connection.target })
}
function onNodesChange(changes: NodeChange[]) {
  for (const change of changes) {
    if (change.type === 'remove' && change.id.startsWith('group:')) removeGroup(change.id.slice(6))
    else if (change.type === 'remove' && !change.id.startsWith('lane:')) removeNode(change.id)
    // Selected with the keyboard. Letting go is the pane's click or Escape: Vue Flow also lets go
    // when the nodes are drawn again after a change, which would lose the node just clicked.
    if (change.type === 'select' && change.selected && !change.id.startsWith('lane:') && !change.id.startsWith('group:')) selected.value = change.id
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
function onNodeClick(node: Node) {
  if (node.type === 'pipeline') { selected.value = node.id; selectedGroup.value = null }
  else if (node.type === 'group') { selectedGroup.value = node.id.slice(6); selected.value = null }
}
function onPaneClick() {
  selected.value = null
  selectedGroup.value = null
}

/** An id from the node type's key ("SplitNames" → "split-names"), unique in the pipeline. */
function newId(key: string) {
  const base = key.replace(/([a-z0-9])([A-Z])/g, '$1-$2').replace(/[^A-Za-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '').toLowerCase().slice(0, 56) || 'node'
  let id = base
  for (let n = 2; props.pipeline.nodes.some(x => x.id === id); n++) id = `${base}-${n}`
  return id
}
/**
 * Adds a node of a type: where it was dropped, or (clicked in the node list) after the selected
 * node, connected from its Success, in the next column or its lane.
 */
function add(key: string, at?: { x: number; y: number }) {
  if (props.readOnly) return
  const near = props.pipeline.nodes.find(n => n.id === selected.value)
  const lane = at ? Math.floor((at.x + NODE / 2) / STRIDE) : near ? laneOf(near) : 0
  const stage = staged.value ? props.pipeline.stages[lane]?.id ?? null : null
  const node: PipelineNode = {
    id: newId(key), type: key, name: null, stage, worker: 'default', settings: {},
    retry: { attempts: 3, delaySeconds: 30, whenQuiet: false },
    position: at ? { x: onGrid(at.x), y: onGrid(at.y) } : null
  }
  props.pipeline.nodes.push(node)
  if (!at && near && outputsOf(near).some(o => o.toLowerCase() === 'success'))
    props.pipeline.connections.push({ from: near.id, output: 'Success', to: node.id })
  if (!at) {
    // Clicked: without stages, to the right of the node it follows; otherwise the next place in its lane.
    const from = near ? positions.value.get(near.id) : undefined
    node.position = !staged.value && from
      ? { x: onGrid(from.x + STRIDE), y: onGrid(freeY(from.x + STRIDE, from.y)) }
      : arrange(props.pipeline, n => outputsOf(n).length).get(node.id) ?? null
  }
  selected.value = node.id
  selectedGroup.value = null
}
/** The first y at or below `y` where a node fits in the column at `x`. */
function freeY(x: number, y: number) {
  const column = props.pipeline.nodes.filter(n => n.position && Math.abs(n.position.x - x) < NODE)
    .map(n => ({ top: n.position!.y, bottom: n.position!.y + heightOf(outputsOf(n).length) + 32 })).sort((a, b) => a.top - b.top)
  for (const n of column) if (y + 120 > n.top && y < n.bottom) y = n.bottom
  return y
}
/** Lays every node out again, in the order items reach them. */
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
/** Shows the pipeline's nodes and groups at up to full size; with none, the first lanes. */
function fitNodes() {
  const ids = [...props.pipeline.nodes.map(n => n.id), ...groups.value.map(g => `group:${g.id}`)]
  if (ids.length) fitView({ nodes: ids, padding: 0.25, maxZoom: 1 })
  else if (staged.value) fitView({ nodes: props.pipeline.stages.slice(0, 2).map(s => `lane:${s.id}`), padding: 0.1, maxZoom: 1 })
}

// ---- Groups ----
const groupColors = ['', 'blue', 'green', 'yellow', 'red', 'purple'] as const
/** The nodes inside a group being dragged, and where they and it started. */
let carried: { group: { x: number; y: number }; nodes: { node: PipelineNode; x: number; y: number }[] } | null = null
function groupOf(id: string) { return groups.value.find(g => g.id === id) }
function inside(g: CanvasGroup, node: PipelineNode) {
  const p = positions.value.get(node.id)
  return !!p && p.x >= g.x && p.y >= g.y && p.x + NODE <= g.x + g.width && p.y + 40 <= g.y + g.height
}
function onDragStart(event: NodeDragEvent) {
  const g = event.node.id.startsWith('group:') ? groupOf(event.node.id.slice(6)) : undefined
  carried = g ? {
    group: { x: g.x, y: g.y },
    nodes: props.pipeline.nodes.filter(n => inside(g, n)).map(n => ({ node: n, ...positions.value.get(n.id)! }))
  } : null
}
function onDrag(event: NodeDragEvent) {
  if (carried && event.node.id.startsWith('group:')) moveGroup(event.node.id.slice(6), event.node.position, false)
}
/** A group moved: it, and the nodes that were inside it, by as much. */
function moveGroup(id: string, at: { x: number; y: number }, done: boolean) {
  const g = groupOf(id)
  if (!g) return
  const x = done ? onGrid(at.x) : at.x
  const y = done ? onGrid(at.y) : at.y
  g.x = x
  g.y = y
  if (!carried) return
  const dx = x - carried.group.x
  const dy = y - carried.group.y
  for (const c of carried.nodes) c.node.position = { x: onGrid(c.x + dx), y: onGrid(c.y + dy) }
}
function addGroup(rect: { x: number; y: number; width: number; height: number }) {
  if (props.readOnly) return
  const taken = new Set(groups.value.map(g => g.id))
  let n = 1
  while (taken.has(`group-${n}`)) n++
  const group: CanvasGroup = { id: `group-${n}`, label: 'Group', x: onGrid(rect.x), y: onGrid(rect.y), width: Math.max(160, onGrid(rect.width)), height: Math.max(96, onGrid(rect.height)), color: null }
  props.pipeline.groups = [...groups.value, group]
  selectedGroup.value = group.id
  selected.value = null
  editing.value = group.id
}
function removeGroup(id: string) {
  props.pipeline.groups = groups.value.filter(g => g.id !== id)
  if (!props.pipeline.groups.length) props.pipeline.groups = null
  if (selectedGroup.value === id) selectedGroup.value = null
}
function colorGroup(g: CanvasGroup, color: string) { g.color = color || null }

// The label, renamed by double-clicking it.
const editing = ref<string | null>(null)
function rename(g: CanvasGroup, event: Event) {
  if (editing.value !== g.id) return
  g.label = (event.target as HTMLInputElement).value.trim() || null
  editing.value = null
}
/** Focuses the label's box with its text selected, as it opens. */
// Vue Flow keeps a new node hidden until it's measured, and a hidden box can't take the focus:
// try for a few frames.
const vSelectAll = {
  mounted: (el: HTMLInputElement) => {
    let tries = 0
    const attempt = () => {
      el.focus()
      if (document.activeElement === el) el.select()
      else if (el.isConnected && ++tries < 20) requestAnimationFrame(attempt)
    }
    attempt()
  }
}

// Resizing from the corner, in the canvas's units (the pointer's movement over the zoom).
function startResize(event: PointerEvent, g: CanvasGroup) {
  if (props.readOnly) return
  const start = { x: event.clientX, y: event.clientY, width: g.width, height: g.height }
  const move = (e: PointerEvent) => {
    const zoom = viewport.value.zoom || 1
    g.width = Math.max(160, onGrid(start.width + (e.clientX - start.x) / zoom))
    g.height = Math.max(96, onGrid(start.height + (e.clientY - start.y) / zoom))
  }
  const up = () => { window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up) }
  window.addEventListener('pointermove', move)
  window.addEventListener('pointerup', up)
}

// Drawing one: Group, then drag out a rectangle (or click for one of the usual size); Escape stops.
const drawing = ref(false)
const sketch = ref<{ x0: number; y0: number; x1: number; y1: number } | null>(null)
const surface = ref<HTMLElement | null>(null)
function startGroup() {
  if (props.readOnly) return
  drawing.value = true
  sketch.value = null
}
function local(event: PointerEvent) {
  const box = surface.value!.getBoundingClientRect()
  return { x: event.clientX - box.left, y: event.clientY - box.top }
}
function onSketchDown(event: PointerEvent) {
  const p = local(event)
  sketch.value = { x0: p.x, y0: p.y, x1: p.x, y1: p.y }
  ;(event.target as HTMLElement).setPointerCapture(event.pointerId)
}
function onSketchMove(event: PointerEvent) {
  if (!sketch.value) return
  const p = local(event)
  sketch.value.x1 = p.x
  sketch.value.y1 = p.y
}
function onSketchUp(event: PointerEvent) {
  const s = sketch.value
  drawing.value = false
  sketch.value = null
  if (!s) return
  const box = surface.value!.getBoundingClientRect()
  const a = screenToFlowCoordinate({ x: box.left + Math.min(s.x0, s.x1), y: box.top + Math.min(s.y0, s.y1) })
  const b = screenToFlowCoordinate({ x: box.left + Math.max(s.x0, s.x1), y: box.top + Math.max(s.y0, s.y1) })
  const small = b.x - a.x < 40 && b.y - a.y < 40
  addGroup(small ? { x: a.x, y: a.y, width: 320, height: 200 } : { x: a.x, y: a.y, width: b.x - a.x, height: b.y - a.y })
  event.stopPropagation()
}
const sketchStyle = computed(() => {
  const s = sketch.value
  return s ? { left: `${Math.min(s.x0, s.x1)}px`, top: `${Math.min(s.y0, s.y1)}px`, width: `${Math.abs(s.x1 - s.x0)}px`, height: `${Math.abs(s.y1 - s.y0)}px` } : {}
})
function cancel() {
  if (!drawing.value && !editing.value) return false
  drawing.value = false
  sketch.value = null
  editing.value = null
  return true
}

defineExpose({ add, removeNode, tidy, focus, nudge, startGroup, cancel, fit: fitNodes, fitAll: () => fitView({ padding: 0.05 }) })

// ---- Dropping from the node list ----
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
  <div ref="surface" :class="['pipeline-canvas', { dragging }]" @dragover="onDragOver" @dragleave="dragging = false" @drop="onDrop">
    <!-- An open canvas: zoom far in and out, and pan anywhere -->
    <VueFlow :id="flowId" :nodes="nodes" :edges="edges" :min-zoom="0.05" :max-zoom="4" :default-viewport="{ x: 24, y: 16, zoom: 0.9 }"
      :nodes-draggable="!readOnly" :nodes-connectable="!readOnly" :elements-selectable="true" :delete-key-code="readOnly || editing ? null : ['Delete', 'Backspace']"
      :select-nodes-on-drag="false" disable-keyboard-a11y :snap-to-grid="true" :snap-grid="[GRID, GRID]"
      @node-drag-start="onDragStart" @node-drag="onDrag" @node-drag-stop="onDragStop" @connect="onConnect" @nodes-change="onNodesChange" @edges-change="onEdgesChange"
      @node-click="({ node }) => onNodeClick(node)" @node-double-click="({ node }) => node.type === 'pipeline' && emit('open-node', node.id)" @pane-click="onPaneClick" @pane-ready="fitNodes">
      <template #node-lane="{ data }">
        <div class="pipeline-lane"><div class="pipeline-lane-title">{{ data.name }}</div></div>
      </template>
      <template #node-group="{ data, selected: isSelected }">
        <div :class="['canvas-group', data.group.color ? `canvas-group-${data.group.color}` : '', { selected: isSelected }]">
          <div class="canvas-group-header">
            <input v-if="editing === data.group.id" v-select-all class="canvas-group-input nodrag" :value="data.group.label ?? ''" aria-label="The group's label"
              @keydown.enter.prevent="rename(data.group, $event)" @keydown.escape.stop.prevent="editing = null" @blur="rename(data.group, $event)" />
            <span v-else class="canvas-group-label" :title="readOnly ? undefined : 'Double-click to rename'"
              @dblclick.stop="!readOnly && (editing = data.group.id)">{{ data.group.label || 'Group' }}</span>
            <div v-if="isSelected && !readOnly" class="canvas-group-tools nodrag">
              <button v-for="c in groupColors" :key="c || 'none'" type="button" :class="['canvas-group-swatch', c ? `canvas-group-${c}` : '', { on: (data.group.color ?? '') === c }]"
                :aria-label="c ? `Color: ${c}` : 'No color'" @click.stop="colorGroup(data.group, c)" />
              <button type="button" class="canvas-group-remove" aria-label="Remove the group" @click.stop="removeGroup(data.group.id)"><TIcon name="trash" /></button>
            </div>
          </div>
          <div v-if="!readOnly" class="canvas-group-resize nodrag" aria-hidden="true" @pointerdown.stop.prevent="startResize($event, data.group)" />
        </div>
      </template>
      <template #node-pipeline="{ data, selected: isSelected }">
        <PipelineNodeCard :data="data" :selected="isSelected" />
      </template>
      <Background :gap="16" pattern-color="var(--tblr-border-color)" />
      <Controls :show-interactive="false" position="bottom-left" />
    </VueFlow>

    <div v-if="drawing" class="canvas-sketch" @pointerdown="onSketchDown" @pointermove="onSketchMove" @pointerup="onSketchUp">
      <div v-if="sketch" class="canvas-sketch-rect" :style="sketchStyle" />
      <div v-else class="canvas-sketch-hint">Drag out the group, or click for one of the usual size. <kbd>Esc</kbd> stops.</div>
    </div>

    <TTooltip v-if="!readOnly" text="Add a node">
      <button type="button" class="canvas-add" aria-label="Add a node" @click="emit('open-nodes')"><TIcon name="plus" /></button>
    </TTooltip>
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
:deep(.vue-flow__node-group) { padding: 0; border: 0; background: none; box-shadow: none; border-radius: 0; }

/* Groups: a tinted rectangle, the label at its top */
.canvas-group { --group: var(--tblr-secondary); position: relative; width: 100%; height: 100%; border-radius: var(--tblr-border-radius-lg, 8px);
  border: 1px dashed color-mix(in srgb, var(--group) 55%, transparent); background: color-mix(in srgb, var(--group) 7%, transparent); }
.canvas-group.selected { border-style: solid; border-color: var(--group); }
.canvas-group-blue { --group: var(--tblr-blue); }
.canvas-group-green { --group: var(--tblr-green); }
.canvas-group-yellow { --group: var(--tblr-yellow); }
.canvas-group-red { --group: var(--tblr-red); }
.canvas-group-purple { --group: var(--tblr-purple); }
.canvas-group-header { display: flex; align-items: center; gap: 0.5rem; padding: 0.375rem 0.625rem; min-height: 2rem; }
.canvas-group-label { font-size: 0.8125rem; font-weight: 600; color: var(--tblr-body-color); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; cursor: text; }
.canvas-group-input { font: inherit; font-size: 0.8125rem; font-weight: 600; padding: 0 0.25rem; border: 1px solid var(--tblr-border-color); border-radius: 4px;
  background: var(--tblr-bg-surface); color: var(--tblr-body-color); min-width: 8rem; }
.canvas-group-tools { display: flex; align-items: center; gap: 0.25rem; margin-inline-start: auto; }
.canvas-group-swatch { width: 14px; height: 14px; border-radius: 50%; border: 1px solid var(--tblr-border-color); padding: 0;
  background: color-mix(in srgb, var(--group) 45%, var(--tblr-bg-surface)); }
.canvas-group-swatch.on { outline: 2px solid var(--tblr-primary); outline-offset: 1px; }
.canvas-group-remove { border: 0; background: none; padding: 0 0.125rem; color: var(--tblr-secondary); line-height: 1; }
.canvas-group-remove:hover { color: var(--tblr-danger); }
.canvas-group-resize { position: absolute; right: 0; bottom: 0; width: 16px; height: 16px; cursor: nwse-resize;
  background: linear-gradient(135deg, transparent 50%, color-mix(in srgb, var(--group) 60%, transparent) 50%); border-bottom-right-radius: var(--tblr-border-radius-lg, 8px); }

/* Drawing a group */
.canvas-sketch { position: absolute; inset: 0; z-index: 6; cursor: crosshair; }
.canvas-sketch-rect { position: absolute; border: 2px dashed var(--tblr-primary); border-radius: 8px; background: color-mix(in srgb, var(--tblr-primary) 8%, transparent); }
.canvas-sketch-hint { position: absolute; top: 0.75rem; left: 50%; transform: translateX(-50%); padding: 0.375rem 0.75rem; border-radius: 999px;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-border-color); font-size: 0.8125rem; color: var(--tblr-secondary); pointer-events: none; white-space: nowrap; }

/* The (+): round, larger than the zoom buttons */
.canvas-add { position: absolute; right: 1.25rem; bottom: 1.25rem; z-index: 5; width: 3.25rem; height: 3.25rem; border-radius: 50%; border: 0;
  display: grid; place-items: center; font-size: 1.5rem; color: var(--tblr-primary-fg, #fff); background: var(--tblr-primary);
  box-shadow: 0 4px 12px color-mix(in srgb, var(--tblr-primary) 35%, transparent); transition: transform 0.12s ease; }
.canvas-add:hover { transform: scale(1.06); }
.canvas-add:focus-visible { outline: 2px solid var(--tblr-primary); outline-offset: 3px; }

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
