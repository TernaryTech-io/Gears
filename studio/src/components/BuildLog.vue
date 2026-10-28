<script setup lang="ts">
// Follows one build run: polls until it finishes, showing its status and log.
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api, buildColor, formatDate, type BuildRun } from '../api'

const props = defineProps<{ projectId: string; runId: string }>()
const emit = defineEmits<{ finished: [run: BuildRun] }>()

const run = ref<BuildRun | null>(null)
const logBox = ref<HTMLPreElement>()
let timer: ReturnType<typeof setTimeout> | undefined
let stopped = false

const done = computed(() => run.value && !['Queued', 'Running'].includes(run.value.status))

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
  <div class="flex flex-col gap-3">
    <div class="flex flex-wrap items-center gap-2 text-sm">
      <strong class="text-highlighted">{{ run?.title ?? 'Build' }}</strong>
      <UBadge :color="buildColor[run?.status ?? 'Queued']" variant="subtle">{{ run?.status ?? 'Starting' }}</UBadge>
      <span v-if="!done" class="flex items-center gap-1.5 text-muted">
        <UIcon name="i-lucide-loader-circle" class="size-4 animate-spin" />
        Building, migrating and committing; this takes a little while…
      </span>
      <span v-else class="text-muted">{{ formatDate(run!.finished) }}</span>
      <code v-if="run?.commit" class="text-xs text-muted">{{ run.commit.slice(0, 10) }}</code>
    </div>
    <pre ref="logBox" class="max-h-80 overflow-auto rounded-lg border border-default bg-elevated/60 p-3 font-mono text-xs/5 break-words whitespace-pre-wrap">{{ run?.log || 'Waiting for output…' }}</pre>
  </div>
</template>
