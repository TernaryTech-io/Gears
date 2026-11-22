<script setup lang="ts">
// A stepped container's steps across its top: numbered circles (or dots) joined by lines, the
// current one highlighted and, with `completed`, the ones before it checked. Clicking a step
// selects it (the builder edits that step; the app shows it).
import type { ContainerStep } from '../../api'

defineProps<{ steps: ContainerStep[]; current: number; numbers: boolean; completed: boolean; clickable?: boolean }>()
const emit = defineEmits<{ select: [index: number] }>()
</script>

<template>
  <ol class="step-indicator" role="list">
    <li v-for="(step, index) in steps" :key="step.id" :class="['step', { current: index === current, done: completed && index < current }]">
      <button type="button" class="step-button" :disabled="!clickable" :aria-current="index === current ? 'step' : undefined" @click.stop="emit('select', index)">
        <span class="step-mark">
          <TIcon v-if="completed && index < current" name="check" />
          <template v-else-if="numbers">{{ index + 1 }}</template>
        </span>
        <span class="step-label">{{ step.label }}</span>
      </button>
    </li>
  </ol>
</template>

<style scoped>
.step-indicator { display: flex; justify-content: center; margin: 0; padding: var(--t-space-3) var(--t-space-4) var(--t-space-2); list-style: none; }
.step { position: relative; flex: 0 1 8rem; min-width: 0; display: flex; justify-content: center; }
/* The line joining each step to the one before. */
.step + .step::before {
  content: ''; position: absolute; top: 0.75rem; right: calc(50% + 1rem); left: calc(-50% + 1rem); height: 2px;
  background: var(--tblr-border-color);
}
.step.current::before, .step.done::before { background: var(--tblr-primary); }
.step-button { display: flex; flex-direction: column; align-items: center; gap: var(--t-space-1); min-width: 0; padding: 0; border: 0; background: none; color: inherit; }
.step-button:disabled { cursor: default; }
.step-mark {
  display: grid; place-items: center; width: 1.5rem; height: 1.5rem; border-radius: 50%; font-size: 0.75rem; font-weight: 600;
  border: 2px solid var(--tblr-border-color); background: var(--tblr-bg-surface); color: var(--tblr-secondary);
}
.current .step-mark, .done .step-mark { border-color: var(--tblr-primary); background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff); }
.current .step-mark { box-shadow: 0 0 0 3px color-mix(in srgb, var(--tblr-primary) 25%, transparent); }
.step-label { max-width: 100%; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 0.8125rem; color: var(--tblr-secondary); }
.current .step-label { color: var(--tblr-body-color); font-weight: 600; }
</style>
