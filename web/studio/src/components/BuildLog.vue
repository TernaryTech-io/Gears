<script setup lang="ts">
// Follows one build run: polls until it finishes, showing its status and log. `fill` lets the log
// take the height it's given (the History section) instead of a short scroll box.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api, buildColor, formatDate, type BuildRun } from '../api'

const props = defineProps<{ projectId: string; runId: string; fill?: boolean }>()
const emit = defineEmits<{ finished: [run: BuildRun] }>()

const run = ref<BuildRun | null>(null)
let timer: ReturnType<typeof setTimeout> | undefined
let stopped = false

const done = computed(() => run.value && !['Queued', 'Running'].includes(run.value.status))
const duration = computed(() => {
  if (!run.value?.started || !run.value.finished) return ''
  const seconds = Math.round((Date.parse(run.value.finished + 'Z') - Date.parse(run.value.started + 'Z')) / 1000)
  return seconds < 60 ? `${seconds}s` : `${Math.floor(seconds / 60)}m ${seconds % 60}s`
})

async function poll() {
  try {
    run.value = await api.build(props.projectId, props.runId)
  } catch {
    // Keep polling through brief errors.
  }
  if (stopped) return
  if (done.value) emit('finished', run.value!)
  else timer = setTimeout(poll, 1500)
}

onMounted(poll)
watch(() => props.runId, () => { clearTimeout(timer); run.value = null; poll() })
onBeforeUnmount(() => { stopped = true; clearTimeout(timer) })
</script>

<template>
  <div :class="['vstack gap-3', { 't-fill': fill }]">
    <div class="d-flex flex-wrap align-items-center gap-2 small">
      <strong>{{ run?.title ?? 'Build' }}</strong>
      <TBadge :color="buildColor[run?.status ?? 'Queued']" :label="run?.status ?? 'Starting'" />
      <TSpinner v-if="!done" size="sm" show-label label="Working; this takes a little while…" />
      <span v-else class="text-secondary">{{ formatDate(run!.finished) }}<template v-if="duration"> · {{ duration }}</template></span>
      <code v-if="run?.commit" class="small text-secondary">{{ run.commit.slice(0, 10) }}</code>
    </div>
    <TLogView :text="run?.log ?? ''" :fill="fill" empty="Waiting for output…" />
  </div>
</template>
