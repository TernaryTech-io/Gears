<script setup lang="ts">
// A staged build's steps (AI-Build-Quality-Plan step 6), as a list: each step's state, what the AI
// said it made, and (for the step running, or one opened) what it's doing. A step that failed or
// was stopped offers Retry, Skip, and Change (its instructions, then run it); the build carries on.
import { ref } from 'vue'
import type { AiBuildStep, AiBuildView } from '../../api'
import AiReply from './AiReply.vue'
import type { AiEntry } from './aiEntries'

const props = defineProps<{ build: AiBuildView; entries: Record<string, AiEntry>; running: boolean }>()
const emit = defineEmits<{ act: [action: 'retry' | 'skip' | 'change' | 'continue', step?: string, instructions?: string] }>()

const opened = ref<string | null>(null)
const changing = ref<string | null>(null)
const instructions = ref('')

const icons: Record<AiBuildStep['state'], { icon: string; color: string; label: string }> = {
  Pending: { icon: 'circle-dashed', color: 'text-secondary', label: 'To do' },
  Running: { icon: 'loader-2', color: 'text-primary', label: 'Working' },
  Done: { icon: 'circle-check', color: 'text-success', label: 'Done' },
  Failed: { icon: 'circle-x', color: 'text-danger', label: 'Failed' },
  Stopped: { icon: 'player-pause', color: 'text-warning', label: 'Stopped' },
  Skipped: { icon: 'arrow-forward-up', color: 'text-secondary', label: 'Skipped' }
}
const stuck = (step: AiBuildStep) => step.state === 'Failed' || step.state === 'Stopped'
const firstLine = (text: string) => text.split('\n').map(l => l.trim()).find(Boolean) ?? ''
function change(step: AiBuildStep) {
  changing.value = step.id
  instructions.value = step.instructions
}
function run() {
  if (!changing.value || !instructions.value.trim()) return
  emit('act', 'change', changing.value, instructions.value.trim())
  changing.value = null
}
const done = () => props.build.steps.filter(s => s.state === 'Done' || s.state === 'Skipped').length
</script>

<template>
  <div class="ai-build" data-testid="ai-build-steps">
    <div class="small text-secondary mb-2">{{ done() }} of {{ build.steps.length }} steps through<template v-if="build.state === 'Paused'"> · paused</template></div>
    <ol class="list-unstyled mb-0 vstack gap-1">
      <li v-for="(step, at) in build.steps" :key="step.id" :class="['ai-build-step', { stuck: stuck(step) }]" :data-state="step.state">
        <div class="d-flex align-items-start gap-2">
          <TIcon :name="icons[step.state].icon" :class="[icons[step.state].color, 'mt-1', { 'ai-spin': step.state === 'Running' }]" :aria-label="icons[step.state].label" />
          <div class="flex-fill min-w-0">
            <button type="button" class="btn btn-link p-0 text-reset text-start fw-medium" :aria-expanded="opened === step.id"
              @click="opened = opened === step.id ? null : step.id">{{ at + 1 }}. {{ step.title }}</button>
            <div v-if="step.state === 'Done' && step.summary" class="small text-secondary text-truncate">{{ firstLine(step.summary) }}</div>
            <div v-if="stuck(step) && step.error" class="small text-danger">{{ step.error }}</div>
            <div v-if="stuck(step) && !running" class="d-flex gap-1 mt-1">
              <TButton size="sm" icon="refresh" label="Retry" @click="emit('act', 'retry', step.id)" />
              <TButton size="sm" variant="outline" color="neutral" icon="arrow-forward-up" label="Skip" @click="emit('act', 'skip', step.id)" />
              <TButton size="sm" variant="ghost" color="neutral" icon="pencil" label="Change" @click="change(step)" />
            </div>
            <div v-if="changing === step.id" class="mt-2 vstack gap-1">
              <TTextarea v-model="instructions" :rows="3" autoresize :aria-label="`What ${step.title} should do`" />
              <div class="d-flex gap-1 justify-content-end">
                <TButton size="sm" variant="ghost" color="neutral" label="Cancel" @click="changing = null" />
                <TButton size="sm" icon="player-play" label="Run with these" :disabled="!instructions.trim()" @click="run" />
              </div>
            </div>
            <div v-if="(step.state === 'Running' || opened === step.id) && entries[step.id]" class="mt-1">
              <AiReply :entry="entries[step.id]!" saved-note="Saved as its own change." />
            </div>
            <div v-else-if="opened === step.id" class="small text-secondary mt-1">
              <div class="fw-medium">What it was asked</div>
              <div class="ai-build-instructions">{{ step.instructions }}</div>
              <div v-if="step.summary" class="fw-medium mt-1">What it said</div>
              <div v-if="step.summary" class="ai-build-instructions">{{ step.summary }}</div>
            </div>
          </div>
        </div>
      </li>
    </ol>
    <div v-if="build.state !== 'Done' && !running && !build.steps.some(stuck)" class="d-flex justify-content-end mt-2">
      <TButton size="sm" icon="player-play" label="Carry on" @click="emit('act', 'continue')" />
    </div>
  </div>
</template>

<style scoped>
.ai-build-step { padding: 0.375rem 0.5rem; border-radius: var(--tblr-border-radius); }
.ai-build-step.stuck { background: var(--tblr-danger-lt); }
.ai-build-instructions { white-space: pre-wrap; }
.ai-spin { animation: ai-spin 1s linear infinite; }
@keyframes ai-spin { to { transform: rotate(360deg); } }
</style>
