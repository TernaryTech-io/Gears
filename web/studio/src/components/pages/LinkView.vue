<script setup lang="ts">
// A Link, in the builder (`preview`: it goes nowhere) and in the app: text or a button, with its
// icon before or after. `href` is where it goes (none: nowhere, or not a safe address); a click
// is reported, and the app decides whether the browser follows it (a new tab, a modified click) or
// it runs the click handlers first and then goes.
import { computed } from 'vue'
import { linkLook, type PropReader } from './look'

const props = defineProps<{ prop: PropReader; href?: string | null; newTab?: boolean; preview?: boolean }>()
const emit = defineEmits<{ click: [event: MouseEvent] }>()
const look = computed(() => linkLook(props.prop))
const href = computed(() => (props.preview || look.value.disabled ? undefined : props.href ?? undefined))
const attrs = computed(() => (href.value && props.newTab ? { target: '_blank', rel: 'noopener noreferrer' } : {}))
function click(event: MouseEvent) {
  if (props.preview || look.value.disabled) {
    event.preventDefault()
    return
  }
  emit('click', event)
}
</script>

<template>
  <div :class="['page-link-view', `align-${look.align}`]">
    <TButton v-if="look.button" :label="look.text" :icon="look.iconEnd ? undefined : look.icon" :trailing-icon="look.iconEnd ? look.icon : undefined"
      :color="look.buttonColor.color" :style="look.buttonColor.style" :variant="look.variant" :disabled="look.disabled" :href="href ?? '#'"
      v-bind="attrs" :tabindex="preview ? -1 : undefined" @click="click" />
    <a v-else :href="href ?? '#'" v-bind="attrs" :class="['page-link-text', look.colorClass, `underline-${look.underline}`, { disabled: look.disabled }]"
      :style="look.colorStyle" :aria-disabled="look.disabled || undefined" :tabindex="preview ? -1 : undefined" @click="click">
      <TIcon v-if="look.icon && !look.iconEnd" :name="look.icon" />
      <span>{{ look.text }}</span>
      <TIcon v-if="look.icon && look.iconEnd" :name="look.icon" />
    </a>
  </div>
</template>
