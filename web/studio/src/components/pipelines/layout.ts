// The canvas's geometry, shared by the canvas and the inspector (which moves nodes with their
// lanes), and the automatic layout.
import type { PipelineDefinition, PipelineNode } from '../../api'

export const LANE = 280
export const GAP = 24
export const NODE = 220
/** From one lane's left edge to the next one's. */
export const STRIDE = LANE + GAP
/** Below a lane's title. */
const TOP = 64
/** Between two nodes in a lane. */
const SPACE = 32
/** The canvas snaps to this grid; the layout keeps to it, so what's saved is what's drawn. */
export const GRID = 8
export const onGrid = (value: number) => Math.round(value / GRID) * GRID

export type Point = { x: number; y: number }

/** A node's lane: its stage's index, or after the stages when it has none (or one that isn't there). Without stages, see arrange. */
export function laneOf(pipeline: PipelineDefinition, node: PipelineNode): number {
  const i = pipeline.stages.findIndex(s => s.id === node.stage)
  return i >= 0 ? i : pipeline.stages.length
}

/** About how tall a node is drawn: its header, then a row per output. */
export const heightOf = (outputs: number) => 66 + outputs * 21

/**
 * Where each node goes. Nodes with a position keep it (unless `all`, which tidies every node);
 * the others go in their lane, in the order items reach them (how many nodes come before), each
 * level with the nodes that feed it where there's room, otherwise below the lane's last node.
 */
export function arrange(pipeline: PipelineDefinition, outputsOf: (node: PipelineNode) => number, all = false): Map<string, Point> {
  const placed = new Map<string, Point>()
  const free = new Map<number, number>() // the next free y in each lane
  const x = (lane: number) => onGrid(lane * STRIDE + (LANE - NODE) / 2)
  // How deep each node is: the longest path to it from a node nothing feeds (cycles stop counting).
  const depth = new Map(pipeline.nodes.map(n => [n.id, 0]))
  for (let pass = 0; pass < pipeline.nodes.length; pass++) {
    let changed = false
    for (const c of pipeline.connections) {
      const d = (depth.get(c.from) ?? 0) + 1
      if (depth.has(c.to) && d > depth.get(c.to)! && d <= pipeline.nodes.length) { depth.set(c.to, d); changed = true }
    }
    if (!changed) break
  }

  // In its stage's lane; without stages, a column per depth (where it was put, for a placed node).
  const staged = pipeline.stages.length > 0
  const lanes = new Map(pipeline.nodes.map(n => [n.id, staged ? laneOf(pipeline, n)
    : !all && n.position ? Math.max(0, Math.round(n.position.x / STRIDE)) : depth.get(n.id)!]))

  if (!all)
    for (const node of pipeline.nodes)
      if (node.position) {
        placed.set(node.id, node.position)
        const lane = lanes.get(node.id)!
        free.set(lane, Math.max(free.get(lane) ?? TOP, node.position.y + heightOf(outputsOf(node)) + SPACE))
      }

  const order = pipeline.nodes
    .map((node, index) => ({ node, index }))
    .filter(({ node }) => !placed.has(node.id))
    .sort((a, b) => lanes.get(a.node.id)! - lanes.get(b.node.id)! || depth.get(a.node.id)! - depth.get(b.node.id)!
      || (all ? (a.node.position?.y ?? 0) - (b.node.position?.y ?? 0) : 0) || a.index - b.index)
  for (const { node } of order) {
    const lane = lanes.get(node.id)!
    const feeders = pipeline.connections.filter(c => c.to === node.id).map(c => placed.get(c.from)).filter((p): p is Point => !!p)
    const level = feeders.length ? Math.round(feeders.reduce((sum, p) => sum + p.y, 0) / feeders.length) : TOP
    const y = Math.ceil(Math.max(level, free.get(lane) ?? TOP) / GRID) * GRID
    placed.set(node.id, { x: x(lane), y })
    free.set(lane, y + heightOf(outputsOf(node)) + SPACE)
  }
  return placed
}
