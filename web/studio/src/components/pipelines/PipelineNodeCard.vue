<script setup lang="ts">
// A node on the pipeline canvas: its name and type, the worker that runs it when it isn't the
// default, whether it gathers (waits for a batch or the whole run), and one handle per output on
// its right. Items come in on the left. Problems the checks found mark it red (errors) or amber.
import { computed } from 'vue'
import { Handle, Position } from '@vue-flow/core'
import type { NodeTypeInfo, PipelineIssue, PipelineNode } from '../../api'

export interface PipelineNodeData {
  node: PipelineNode
  /** Its node type in the Worker's catalog; null when the catalog doesn't have it (or there's none). */
  info: NodeTypeInfo | null
  outputs: string[]
  issues: PipelineIssue[]
  readOnly: boolean
}

const props = defineProps<{ data: PipelineNodeData; selected?: boolean }>()

const title = computed(() => props.data.node.name || props.data.info?.name || props.data.node.type)
const severity = computed(() => props.data.issues.some(i => i.severity === 'Error') ? 'error'
  : props.data.issues.length ? 'warning' : null)
const gather = computed(() => props.data.info?.gather === 'Run' ? 'Waits for the whole run'
  : props.data.info?.gather === 'Batch' ? 'Works on a batch at a time' : null)
const outputClass = (output: string) => output.toLowerCase() === 'failure' ? 'failure' : output.toLowerCase() === 'success' ? 'success' : 'named'
</script>

<template>
  <div :class="['pipeline-node', { selected, [`has-${severity}`]: severity }]">
    <Handle type="target" :position="Position.Left" class="pipeline-handle" :connectable="!data.readOnly" />
    <div class="pipeline-node-header">
      <TIcon :name="data.info ? 'box' : 'box-off'" class="text-secondary" />
      <span class="fw-medium text-truncate" :title="title">{{ title }}</span>
      <TIcon v-if="gather" name="hourglass" class="ms-auto text-secondary" :title="gather" :aria-label="gather" />
      <TIcon v-if="severity" :name="severity === 'error' ? 'alert-circle' : 'alert-triangle'"
        :class="[gather ? '' : 'ms-auto', severity === 'error' ? 'text-danger' : 'text-warning']" :aria-label="data.issues[0]?.message" :title="data.issues[0]?.message" />
    </div>
    <div class="pipeline-node-meta">
      <code class="text-truncate">{{ data.node.id }}</code>
      <span v-if="!data.info" class="text-truncate">{{ data.node.type }}</span>
      <TBadge v-if="data.node.worker && data.node.worker !== 'default'" color="neutral" icon="cpu" :label="data.node.worker" class="ms-auto" />
    </div>
    <div class="pipeline-node-outputs">
      <div v-for="output in data.outputs" :key="output" :class="['pipeline-node-output', outputClass(output)]">
        <span>{{ output }}</span>
        <Handle :id="output" type="source" :position="Position.Right" :class="['pipeline-handle', outputClass(output)]" :connectable="!data.readOnly" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.pipeline-node {
  width: 220px;
  background: var(--tblr-bg-surface);
  border: 1px solid var(--tblr-border-color);
  border-radius: var(--tblr-border-radius-lg, 8px);
  box-shadow: var(--tblr-shadow-card, 0 1px 2px rgba(0, 0, 0, 0.06));
  font-size: 0.8125rem;
  color: var(--tblr-body-color);
}
.pipeline-node.selected { border-color: var(--tblr-primary); box-shadow: 0 0 0 2px color-mix(in srgb, var(--tblr-primary) 30%, transparent); }
.pipeline-node.has-error { border-color: var(--tblr-danger); }
.pipeline-node.has-warning:not(.selected) { border-color: var(--tblr-warning); }
.pipeline-node-header { display: flex; align-items: center; gap: 0.375rem; padding: 0.5rem 0.625rem 0.125rem; min-width: 0; }
.pipeline-node-meta { display: flex; align-items: center; gap: 0.375rem; padding: 0 0.625rem 0.5rem; color: var(--tblr-secondary); min-width: 0; font-size: 0.75rem; }
.pipeline-node-meta code { padding: 0; background: none; color: inherit; }
.pipeline-node-outputs { border-top: 1px solid var(--tblr-border-color); padding: 0.25rem 0; }
.pipeline-node-output { position: relative; text-align: end; padding: 0.125rem 0.75rem; font-size: 0.75rem; color: var(--tblr-secondary); }
.pipeline-handle { width: 10px; height: 10px; background: var(--tblr-bg-surface); border: 2px solid var(--tblr-secondary); }
.pipeline-handle.success { border-color: var(--tblr-primary); }
.pipeline-handle.failure { border-color: var(--tblr-danger); }
.pipeline-handle.named { border-color: var(--tblr-purple, var(--tblr-primary)); }
</style>
