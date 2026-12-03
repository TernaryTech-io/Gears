<script setup lang="ts">
// One of the AI's replies (AI-Studio-Plan steps 3 and 6): its steps as they happened (what Gears
// refused, and why), its text, and what it saved.
import { stepText, type AiEntry } from './aiEntries'

withDefaults(defineProps<{ entry: AiEntry; savedNote?: string }>(), { savedNote: 'Saved as one change. Discard or the history undoes it; build when you\'re ready.' })
</script>

<template>
  <div class="vstack gap-2">
    <ul v-if="entry.steps.length" class="ai-steps list-unstyled small mb-0">
      <li v-for="(step, s) in entry.steps" :key="s" :class="{ 'text-danger': step.saved === false }">
        <TIcon :name="step.result === null ? 'loader-2' : step.saved === false ? 'alert-triangle' : 'check'" :class="{ 'ai-spin': step.result === null }" />
        {{ stepText(step) }}
        <span v-if="step.saved === false" class="d-block ms-4 text-secondary">{{ step.result }}</span>
      </li>
    </ul>
    <div v-if="entry.text" class="ai-text">{{ entry.text }}</div>
    <div v-else-if="entry.working && !entry.steps.length" class="text-secondary small"><TSpinner size="sm" /> Thinking…</div>
    <TAlert v-if="entry.saved" color="success" icon="device-floppy" :title="entry.saved.message" :description="savedNote" />
    <TAlert v-if="entry.unsaved" color="warning" title="These changes weren't saved: Gears found problems with them.">
      <ul class="mb-0 ps-3 small"><li v-for="issue in entry.unsaved.issues" :key="issue">{{ issue }}</li></ul>
    </TAlert>
    <TAlert v-if="entry.error" color="error" :title="entry.error" />
  </div>
</template>

<style scoped>
.ai-text { white-space: pre-wrap; }
.ai-steps li { display: block; }
.ai-spin { animation: ai-spin 1s linear infinite; }
@keyframes ai-spin { to { transform: rotate(360deg); } }
</style>
