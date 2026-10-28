<script setup lang="ts">
// Follows one build run: polls until it finishes, showing its status and log.
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api, formatDate, type BuildRun } from '../api'

const props = defineProps<{ projectId: string; runId: string }>()
const emit = defineEmits<{ finished: [run: BuildRun] }>()

const run = ref<BuildRun | null>(null)
const logBox = ref<HTMLPreElement>()
let timer: ReturnType<typeof setTimeout> | undefined
let stopped = false

const done = computed(() => run.value && !['Queued', 'Running'].includes(run.value.status))
const badge = computed(() => ({
  Queued: '', Running: 'primary', Succeeded: 'success', Warning: 'warning', Failed: 'danger'
})[run.value?.status ?? 'Queued'])

async function poll() {
  try {
    run.value = await api.build(props.projectId, props.runId)
  } catch {
    // Keep polling through brief errors.
  }
  await nextTick()
  if (logBox.value) logBox.value.scrollTop = logBox.value.scrollHeight
  if (stopped) return
  if (done.value) emit('finished', run.value!)
  else timer = setTimeout(poll, 1500)
}

onMounted(poll)
watch(() => props.runId, () => { clearTimeout(timer); run.value = null; poll() })
onBeforeUnmount(() => { stopped = true; clearTimeout(timer) })
</script>

<template>
  <div class="stack">
    <div class="row">
      <strong>{{ run?.title ?? 'Build' }}</strong>
      <span class="badge" :class="badge">{{ run?.status ?? 'Starting' }}</span>
      <span v-if="!done" class="muted">Building, migrating and committing; this takes a little while…</span>
      <span v-else class="muted">{{ formatDate(run!.finished) }}</span>
      <code v-if="run?.commit" class="muted">{{ run.commit.slice(0, 10) }}</code>
    </div>
    <pre ref="logBox" class="log">{{ run?.log || 'Waiting for output…' }}</pre>
  </div>
</template>

<style scoped>
.log {
  margin: 0; max-height: 320px; overflow: auto; padding: 12px; border-radius: 6px;
  background: var(--surface-2); border: 1px solid var(--border);
  font: 12px/1.45 ui-monospace, Consolas, monospace; white-space: pre-wrap; word-break: break-word;
}
</style>
