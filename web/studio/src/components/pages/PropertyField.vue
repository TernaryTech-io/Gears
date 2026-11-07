<script setup lang="ts">
// One property in the inspector, edited the way its kind needs (PropertyKind in ComponentCatalog.cs):
// text, Markdown, number, on/off, a choice (a switch of up to three, or a list), a size (a preset or
// a custom size in px or %), a color (the theme's or a custom one), an icon, or footer buttons.
import { computed, ref, watch } from 'vue'
import type { FooterButton, JsonValue, PropertyDefinition } from '../../api'
import { newId } from './builder'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue | undefined] }>()
const d = computed(() => props.definition)
const text = computed(() => (typeof props.value === 'string' ? props.value : props.value == null ? '' : String(props.value)))
const options = computed(() => (d.value.options ?? []).map(o => ({ label: o.hint ? `${o.label} (${o.hint})` : o.label, value: o.value })))
const isOption = (value: JsonValue | undefined) => typeof value === 'string' && (d.value.options ?? []).some(o => o.value === value)

// ---- Size: a preset, or Custom with a number and a unit. ----
const CUSTOM = '__custom'
const custom = ref(false)
const amount = ref<number | null>(null)
const unit = ref('px')
watch(() => props.value, value => {
  custom.value = d.value.kind === 'Size' && !isOption(value)
  const match = typeof value === 'string' ? /^(\d+(?:\.\d+)?)(px|%)$/.exec(value) : null
  if (match) {
    amount.value = Number(match[1])
    unit.value = match[2]!
  }
}, { immediate: true })
const sizeItems = computed(() => [...options.value, ...(d.value.units?.length ? [{ label: 'Custom…', value: CUSTOM }] : [])])
function chooseSize(value: string | null | undefined) {
  if (value === CUSTOM) {
    custom.value = true
    amount.value ??= unit.value === '%' ? 50 : 400
    emitSize()
  } else if (value) emit('change', value)
}
function emitSize() {
  if (amount.value != null && amount.value > 0) emit('change', `${amount.value}${unit.value}`)
}

// ---- Color: one of the theme's, or a custom one. ----
const colorItems = computed(() => [...options.value, { label: 'Custom…', value: CUSTOM }])
const customColor = computed(() => d.value.kind === 'Color' && typeof props.value === 'string' && props.value.startsWith('#'))
function chooseColor(value: string | null | undefined) {
  if (value === CUSTOM) emit('change', customColor.value ? props.value : '#206bc4')
  else if (value) emit('change', value)
}

// ---- Footer buttons ----
const buttons = computed<FooterButton[]>(() => (Array.isArray(props.value) ? props.value as unknown as FooterButton[] : []))
function setButtons(next: FooterButton[]) {
  emit('change', next as unknown as JsonValue)
}
function changeButton(index: number, change: Partial<FooterButton>) {
  setButtons(buttons.value.map((b, i) => (i === index ? { ...b, ...change } : b)))
}
const buttonVariants = [{ label: 'Solid', value: 'solid' }, { label: 'Outline', value: 'outline' }, { label: 'Ghost', value: 'ghost' }]
const buttonColors = [
  { label: 'Accent', value: 'primary' }, { label: 'Secondary', value: 'secondary' }, { label: 'Success', value: 'success' },
  { label: 'Warning', value: 'warning' }, { label: 'Danger', value: 'danger' }, { label: 'Info', value: 'info' }
]
</script>

<template>
  <div :class="['property-field', { stacked: ['Markdown', 'Buttons'].includes(d.kind) || (d.kind === 'Choice' && (d.options?.length ?? 0) > 3) }]">
    <label class="property-label" :title="d.help ?? undefined">
      {{ d.label }}
      <TTooltip v-if="d.help" :text="d.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
    </label>

    <div class="property-control">
      <TInput v-if="d.kind === 'Text'" :model-value="text" size="sm" :disabled="disabled" :aria-label="d.label"
        @update:model-value="v => emit('change', String(v ?? ''))" />

      <TTextarea v-else-if="d.kind === 'Markdown'" :model-value="text" :rows="3" autoresize :disabled="disabled" :aria-label="d.label" class="font-monospace small"
        @update:model-value="v => emit('change', v ?? '')" />

      <TInputNumber v-else-if="d.kind === 'Number'" :model-value="typeof value === 'number' ? value : null" size="sm" :min="d.min ?? undefined" :max="d.max ?? undefined"
        :disabled="disabled" :aria-label="d.label" @update:model-value="v => emit('change', v ?? undefined)" />

      <TSwitch v-else-if="d.kind === 'Boolean'" :model-value="value === true" :disabled="disabled" :aria-label="d.label" class="mb-0"
        @update:model-value="v => emit('change', v)" />

      <TTabs v-else-if="d.kind === 'Choice' && (d.options?.length ?? 0) <= 3" :model-value="text" :items="options" variant="segmented" size="sm"
        :class="{ 'pe-none opacity-50': disabled }" @update:model-value="v => emit('change', v)" />
      <TSelect v-else-if="d.kind === 'Choice'" :model-value="text" :items="options" size="sm" :disabled="disabled" :aria-label="d.label"
        @update:model-value="v => v && emit('change', v)" />

      <div v-else-if="d.kind === 'Size'" class="vstack gap-1">
        <TSelect :model-value="custom ? CUSTOM : text" :items="sizeItems" size="sm" :disabled="disabled" :aria-label="d.label" @update:model-value="chooseSize" />
        <div v-if="custom" class="d-flex gap-1">
          <TInputNumber v-model="amount" size="sm" :min="unit === '%' ? 1 : d.min ?? 0" :max="unit === '%' ? 100 : d.max ?? undefined" :disabled="disabled"
            :aria-label="`${d.label}, custom`" @update:model-value="emitSize" />
          <TSelect v-model="unit" :items="d.units ?? ['px']" size="sm" style="width: 5rem" :disabled="disabled" aria-label="Unit" @update:model-value="emitSize" />
        </div>
      </div>

      <div v-else-if="d.kind === 'Color'" class="d-flex gap-1 align-items-center">
        <TSelect :model-value="customColor ? CUSTOM : text" :items="colorItems" size="sm" :disabled="disabled" :aria-label="d.label" class="flex-fill"
          @update:model-value="chooseColor" />
        <input v-if="customColor" type="color" class="form-control form-control-color form-control-sm" :value="text" :disabled="disabled"
          :aria-label="`${d.label}, custom`" @input="e => emit('change', (e.target as HTMLInputElement).value)">
      </div>

      <TInput v-else-if="d.kind === 'Icon'" :model-value="text" size="sm" :icon="text || 'icons'" placeholder="such as check" :disabled="disabled"
        :aria-label="d.label" @update:model-value="v => emit('change', String(v ?? '').trim().toLowerCase())" />

      <div v-else-if="d.kind === 'Buttons'" class="vstack gap-2">
        <div v-for="(button, index) in buttons" :key="button.id" class="footer-button">
          <div class="d-flex gap-1">
            <TInput :model-value="button.label" size="sm" placeholder="Label" :disabled="disabled" aria-label="Button label" class="flex-fill"
              @update:model-value="v => changeButton(index, { label: String(v ?? '') })" />
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the button" :disabled="disabled"
              @click="setButtons(buttons.filter((_, i) => i !== index))" />
          </div>
          <div class="d-flex gap-1">
            <TSelect :model-value="button.variant" :items="buttonVariants" size="sm" :disabled="disabled" aria-label="Button style"
              @update:model-value="v => v && changeButton(index, { variant: v as FooterButton['variant'] })" />
            <TSelect :model-value="button.color" :items="buttonColors" size="sm" :disabled="disabled" aria-label="Button color"
              @update:model-value="v => v && changeButton(index, { color: v })" />
          </div>
          <div class="small text-secondary">Its click: <code>footerButtonClick</code>, button <code>{{ button.id }}</code></div>
        </div>
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a button" :disabled="disabled || buttons.length >= 6"
          @click="setButtons([...buttons, { id: newId(), label: buttons.length ? 'Cancel' : 'Save', variant: buttons.length ? 'outline' : 'solid', color: buttons.length ? 'secondary' : 'primary' }])" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.property-field { display: grid; grid-template-columns: 8.75rem minmax(0, 1fr); align-items: center; gap: 0.5rem; }
.property-field.stacked { grid-template-columns: minmax(0, 1fr); gap: 0.25rem; }
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.footer-button { display: flex; flex-direction: column; gap: 0.25rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.footer-button .d-flex > * { min-width: 0; }
.property-control :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.property-control :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; }
</style>
