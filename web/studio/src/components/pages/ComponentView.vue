<script setup lang="ts">
// How a component looks in the builder: Text, Button and Container as the app will show them
// (their final look comes with the app's renderer, step 3), and a container's grid to drop into.
import { computed } from 'vue'
import type { Color } from '@ternarytech-io/gears-ui'
import type { PageComponent } from '../../api'
import { renderMarkdown } from '../../markdown'
import { useBuilder } from './builder'
import GridSurface from './GridSurface.vue'

const props = defineProps<{ component: PageComponent }>()
const builder = useBuilder()
const prop = (key: string) => builder.prop(props.component, key)

const textColor = computed(() => {
  const color = String(prop('color') ?? 'default')
  return color.startsWith('#') ? { style: { color }, class: '' } : { style: {}, class: color === 'default' ? '' : `text-${color}` }
})
const textHtml = computed(() => prop('format') === 'plain' ? null : renderMarkdown(String(prop('value') ?? '')))

const buttonColors: Record<string, Color> = { primary: 'primary', secondary: 'neutral', success: 'success', warning: 'warning', danger: 'error', info: 'info' }
const buttonColor = computed(() => buttonColors[String(prop('color'))] ?? 'primary')
const buttonVariant = computed(() => (['solid', 'outline', 'ghost'].includes(String(prop('variant'))) ? prop('variant') : 'solid') as 'solid' | 'outline' | 'ghost')
const customButton = computed(() => {
  const color = String(prop('color'))
  return color.startsWith('#') ? { '--tblr-btn-bg': color, '--tblr-btn-border-color': color, '--tblr-btn-color': color } : {}
})

</script>

<template>
  <div v-if="component.type === 'text'" :class="['page-text', `size-${prop('size')}`, `text-${prop('align') === 'center' ? 'center' : prop('align') === 'right' ? 'end' : 'start'}`, textColor.class]"
    :style="textColor.style">
    <div v-if="textHtml !== null" class="page-markdown" v-html="textHtml" />
    <div v-else class="page-plain">{{ prop('value') }}</div>
  </div>

  <div v-else-if="component.type === 'button'" :class="['page-button', { block: prop('fullWidth') !== false }]">
    <TButton :label="String(prop('label') ?? '')" :icon="String(prop('icon') || '') || undefined" :color="buttonColor" :variant="buttonVariant"
      :disabled="prop('disabled') === true" :block="prop('fullWidth') !== false" :style="customButton" tabindex="-1" />
  </div>

  <div v-else-if="component.type === 'container'" :class="['page-container card mb-0', { 'no-padding': prop('padding') === 'none' }]">
    <div v-if="prop('title')" class="card-header py-2"><h3 class="card-title">{{ prop('title') }}</h3></div>
    <div class="page-container-body">
      <GridSurface :owner="component.id" :list="component.slots?.body ?? []" fill />
    </div>
  </div>

  <div v-else class="page-unknown">
    <TIcon name="help-hexagon" /> {{ component.type }}
  </div>
</template>

<style scoped>
.page-text { height: 100%; overflow: hidden; }
.page-text.size-small { font-size: 0.8125rem; }
.page-text.size-large { font-size: 1.125rem; }
.page-text.size-heading { font-size: 1.5rem; font-weight: 600; line-height: 1.25; }
.page-plain { white-space: pre-wrap; }
.page-markdown :deep(> :last-child) { margin-bottom: 0; }
.page-markdown :deep(h1), .page-markdown :deep(h2), .page-markdown :deep(h3) { margin-bottom: 0.25rem; }
/* A button takes its place's height (and its width, unless Full width is off). */
.page-button { height: 100%; display: flex; align-items: stretch; }
.page-button :deep(.btn) { pointer-events: none; height: 100%; }
.page-container { height: 100%; display: flex; flex-direction: column; overflow: hidden; }
.page-container-body { flex: 1; min-height: 0; overflow: auto; padding: 0.5rem; }
.page-container.no-padding .page-container-body { padding: 0; }
.page-unknown { height: 100%; display: grid; place-items: center; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); color: var(--tblr-secondary); }
</style>
