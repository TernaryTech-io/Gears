<script setup lang="ts">
// An environment app's (or Worker's) output, live: polls for the lines after the last one it has. It follows the
// end unless the reader scrolls up (or turns following off); errors (stderr) are red.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { LogLine } from '@ternarytech-io/gears-ui'
import { api, type AppLogLine, type EnvironmentSlug } from '../api'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; part?: 'app' | 'worker'; workerId?: string }>()

const lines = ref<AppLogLine[]>([])
const follow = ref(true)
let timer: ReturnType<typeof setTimeout> | undefined
let stopped = false
// Lines before this were cleared from the view (they stay on the server).
let clearedAt = 0

async function poll() {
  try {
    const after = lines.value.at(-1)?.id ?? clearedAt
    const { lines: fresh } = props.part === 'worker' && props.workerId
      ? await api.workerInstanceLogs(props.projectId, props.kind, props.workerId, after)
      : await (props.part === 'worker' ? api.workerLogs : api.appLogs)(props.projectId, props.kind, after)
    if (fresh.length) lines.value = [...lines.value, ...fresh].slice(-2000)
  } catch {
    // Keep polling through brief errors.
  }
  if (!stopped) timer = setTimeout(poll, 2000)
}

function clear() {
  clearedAt = lines.value.at(-1)?.id ?? clearedAt
  lines.value = []
}

const time = (value: string) => new Date(value.endsWith('Z') ? value : value + 'Z').toLocaleTimeString()
// Errors in red; the runtime's "--- …" markers stand out.
const shown = computed<LogLine[]>(() => lines.value.map(line => ({
  id: line.id, time: time(line.time), text: line.text,
  level: line.error ? 'error' : line.text.startsWith('---') ? 'highlight' : undefined
})))

onMounted(poll)
watch(() => props.kind, () => { clearTimeout(timer); lines.value = []; clearedAt = 0; follow.value = true; poll() })
onBeforeUnmount(() => { stopped = true; clearTimeout(timer) })
</script>

<template>
  <div class="d-flex flex-column flex-fill gap-2" style="min-height: 0">
    <div class="d-flex align-items-center justify-content-end gap-3">
      <TSwitch v-model="follow" label="Follow" class="mb-0" />
      <TButton size="sm" color="neutral" variant="ghost" icon="eraser" label="Clear view" @click="clear" />
    </div>
    <TLogView v-model:follow="follow" :lines="shown" fill :empty="`No output yet. It appears here while the ${part === 'worker' ? 'Worker' : 'app'} runs.`" />
  </div>
</template>
