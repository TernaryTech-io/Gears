<script setup lang="ts">
// A theme color in the Theme Designer: a color of your choosing (#rrggbb), or empty for the
// theme's own. A swatch opens the browser's color picker (as the accent's custom color does); the
// text takes a color typed or pasted; the button goes back to the theme's own.
import { ref, watch } from 'vue'

const props = defineProps<{ label: string; disabled?: boolean }>()
const model = defineModel<string>({ required: true })

const isColor = (value: string) => /^#[0-9a-f]{6}$/i.test(value)
// The text as typed: it sets the color once it's one (or empty), and follows the color otherwise.
const text = ref(model.value)
watch(model, value => { if (value.toLowerCase() !== text.value.toLowerCase()) text.value = value })
function typed(value: string) {
  text.value = value
  const trimmed = value.trim()
  if (!trimmed) model.value = ''
  else if (isColor(trimmed)) model.value = trimmed.toLowerCase()
}
</script>

<template>
  <TFormField :label="label">
    <div class="input-group">
      <label :class="['input-group-text p-1 swatch-label', { 'pe-none': props.disabled }]" :title="model || 'The theme\'s own'">
        <input type="color" class="visually-hidden" :value="model || '#000000'" :disabled="disabled" :aria-label="`${label}: choose a color`"
          @input="model = ($event.target as HTMLInputElement).value">
        <span :class="['swatch', { 'swatch-none': !model }]" :style="model ? { background: model } : undefined" />
      </label>
      <input type="text" :value="text" placeholder="The theme's own" :disabled="disabled" spellcheck="false" autocomplete="off" maxlength="7"
        :class="['form-control font-monospace', { 'is-invalid': text.trim() && !isColor(text.trim()) }]" :aria-label="label"
        @input="typed(($event.target as HTMLInputElement).value)">
      <TTooltip text="Use the theme's own">
        <TButton color="neutral" icon="restore" :aria-label="`${label}: use the theme's own`" :disabled="disabled || !model" @click="model = ''" />
      </TTooltip>
    </div>
  </TFormField>
</template>

<style scoped>
.swatch-label { cursor: pointer; }
.swatch { display: block; width: 1.5rem; height: 1.5rem; border-radius: var(--tblr-border-radius-sm); border: 1px solid var(--tblr-border-color); }
/* The theme's own: a struck-through swatch. */
.swatch-none { background: linear-gradient(to top right, transparent calc(50% - 1px), var(--tblr-danger) 50%, transparent calc(50% + 1px)); }
</style>
