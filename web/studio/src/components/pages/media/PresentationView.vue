<script setup lang="ts">
// The Presentation components that show something, on the builder's canvas and in the app: an
// Image (its fit, position, corners and caption), a Circular image (initials or an icon when
// there's none), an Icon (any Tabler icon, sized and colored) and a Divider (TSeparator: a label
// at the start, center or end; color, style, thickness; across or upright). An image's click
// shows it larger (TLightbox), runs its click handlers, or does nothing. A missing image shows
// a placeholder that says what's missing. On the canvas (`preview`) they take no clicks.
import { computed, ref, watch } from 'vue'
import TLightbox from '@ternarytech-io/gears-ui/components/TLightbox.vue'
import TSeparator from '@ternarytech-io/gears-ui/components/TSeparator.vue'
import type { EnvironmentSlug, JsonValue, PageComponent } from '../../../api'
import { cssColor } from '../look'
import { describe, sourceOf, urlOf } from './media'

const props = defineProps<{
  component: PageComponent
  prop: (key: string) => JsonValue | undefined
  projectId: string
  environment: EnvironmentSlug
  preview?: boolean
}>()
const emit = defineEmits<{ click: []; load: []; error: [] }>()

const type = computed(() => props.component.type)
const text = (key: string) => String(props.prop(key) ?? '')

// ---- Images ----
const source = computed(() => sourceOf(props.prop('src')))
/** A URL from an expression ({{ item.url }}): worked out in the app; on the canvas it's a placeholder. */
const fromExpression = computed(() => source.value.from === 'url' && (source.value.url ?? '').includes('{{'))
const src = computed(() => (fromExpression.value ? null : urlOf(source.value, props.projectId, props.environment)))
const failed = ref(false)
watch(src, () => { failed.value = false })
const decorative = computed(() => props.prop('decorative') === true)
const alt = computed(() => (decorative.value ? '' : text('alt')))
const action = computed(() => (props.preview ? 'none' : text('clickAction') || 'none'))
const lightbox = ref<number | null>(null)
function clicked() {
  if (action.value === 'lightbox' && src.value && !failed.value) lightbox.value = 0
  else if (action.value === 'event') emit('click')
}
function loaded() {
  failed.value = false
  emit('load')
}
function broke() {
  failed.value = true
  emit('error')
}
const missing = computed(() => {
  if (fromExpression.value) return props.preview ? `From ${source.value.url}, in the app.` : ''
  if (!src.value) return props.preview ? `Choose ${type.value === 'circularImage' ? 'an image' : 'its image'} in Content.` : ''
  if (!failed.value) return ''
  return source.value.from === 'storage' ? `There's no image named ${describe(source.value)} in this environment's File Storage.`
    : source.value.from === 'page' ? `${describe(source.value)} isn't kept with the pages here.` : 'The image couldn\'t be loaded.'
})
const imageStyle = computed(() => ({
  objectFit: (text('fit') || 'cover') as 'cover' | 'contain' | 'fill',
  objectPosition: text('position') || 'center'
}))
const radius = computed(() => ({ none: '0', large: 'calc(var(--tblr-border-radius) * 3)' } as Record<string, string>)[text('radius')] ?? 'var(--tblr-border-radius)')

// ---- Circular image ----
const circleSize = computed(() => (text('size') && text('size') !== 'fill' ? `${Number(text('size'))}px` : null))
const initials = computed(() => text('initials').slice(0, 3).toUpperCase())
const tint = computed(() => {
  const c = text('color') || 'primary'
  return c.startsWith('#') ? { background: `${c}22`, color: c } : { background: `var(--tblr-${c === 'default' ? 'primary' : c}-lt)`, color: `var(--tblr-${c === 'default' ? 'primary' : c})` }
})

// ---- Icon ----
const iconLabel = computed(() => text('label'))
const iconStyle = computed(() => ({ fontSize: `${Number(props.prop('size') ?? 24)}px`, color: cssColor(props.prop('color'), 'inherit') }))
const iconAlign = computed(() => ({ start: 'flex-start', end: 'flex-end' } as Record<string, string>)[text('align')] ?? 'center')

// ---- Divider ----
const dividerColor = computed(() => {
  const c = text('color')
  return !c || c === 'default' ? undefined : cssColor(c, '')
})
</script>

<template>
  <!-- Image -->
  <figure v-if="type === 'image'" class="page-image" :class="{ clickable: action !== 'none' }">
    <div class="page-image-frame" :style="{ borderRadius: radius }">
      <img v-if="src && !failed" :src="src" :alt="alt" :style="imageStyle" :role="action !== 'none' ? 'button' : undefined"
        :tabindex="action !== 'none' ? 0 : undefined" @load="loaded" @error="broke" @click="clicked" @keydown.enter="clicked">
      <div v-else class="page-media-missing" role="img" :aria-label="missing || alt || 'Image'">
        <TIcon name="photo-off" />
        <span v-if="missing">{{ missing }}</span>
      </div>
    </div>
    <figcaption v-if="text('caption')">{{ text('caption') }}</figcaption>
  </figure>

  <!-- Circular image -->
  <div v-else-if="type === 'circularImage'" class="page-circle-place">
    <div :class="['page-circle', { bordered: prop('border') === true, clickable: action !== 'none' }]"
      :style="[circleSize ? { width: circleSize, height: circleSize } : {}, !src || failed ? tint : {}]"
      :role="action !== 'none' ? 'button' : undefined" :tabindex="action !== 'none' ? 0 : undefined" @click="clicked" @keydown.enter="clicked">
      <img v-if="src && !failed" :src="src" :alt="alt" @load="loaded" @error="broke">
      <span v-else-if="initials" class="page-circle-initials" :aria-label="alt || initials" role="img">{{ initials }}</span>
      <TIcon v-else name="user" class="page-circle-icon" :aria-label="alt || 'No image'" />
    </div>
  </div>

  <!-- Icon -->
  <div v-else-if="type === 'icon'" class="page-icon" :style="{ justifyContent: iconAlign }">
    <TIcon :name="text('icon') || 'star'" :style="iconStyle" :role="iconLabel ? 'img' : undefined" :aria-label="iconLabel || undefined"
      :aria-hidden="iconLabel ? undefined : 'true'" :title="iconLabel || undefined" @click="!preview && emit('click')" />
  </div>

  <!-- Divider -->
  <div v-else-if="type === 'divider'" :class="['page-divider', { upright: text('orientation') === 'vertical' }]">
    <TSeparator :label="text('label') || undefined" :position="(text('labelPosition') || 'center') as 'start' | 'center' | 'end'"
      :orientation="text('orientation') === 'vertical' ? 'vertical' : 'horizontal'" :color="dividerColor"
      :variant="(text('lineStyle') || 'solid') as 'solid' | 'dashed' | 'dotted'" :thickness="Number(prop('thickness') ?? 1)" spacing="none" />
  </div>

  <TLightbox v-if="src && (type === 'image' || type === 'circularImage')" v-model="lightbox"
    :images="[{ src, alt: alt || undefined, caption: text('caption') || undefined }]" />
</template>

<style scoped>
.page-image { height: 100%; margin: 0; display: flex; flex-direction: column; gap: var(--t-space-2); }
.page-image-frame { flex: 1; min-height: 0; overflow: hidden; }
.page-image-frame img { width: 100%; height: 100%; display: block; }
.page-image.clickable img, .page-circle.clickable { cursor: pointer; }
.page-image figcaption { font-size: 0.8125rem; color: var(--tblr-secondary); text-align: center; }
.page-media-missing {
  width: 100%; height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: var(--t-space-2); padding: var(--t-space-2);
  text-align: center; font-size: 0.8125rem; color: var(--tblr-secondary); background: var(--tblr-bg-surface-secondary);
  border: 1px dashed var(--tblr-border-color); border-radius: inherit;
}
.page-media-missing :deep(.ti) { font-size: 1.5rem; }
.page-circle-place { height: 100%; display: flex; align-items: center; justify-content: center; }
.page-circle { height: 100%; max-width: 100%; aspect-ratio: 1; border-radius: 50%; overflow: hidden; display: grid; place-items: center; flex-shrink: 0; container-type: size; }
.page-circle.bordered { box-shadow: 0 0 0 2px var(--tblr-bg-surface), 0 0 0 4px var(--tblr-border-color); }
.page-circle img { width: 100%; height: 100%; object-fit: cover; display: block; }
.page-circle-initials { font-weight: 600; font-size: 38cqmin; line-height: 1; }
.page-circle-icon { font-size: 50cqmin; width: 1em; height: 1em; line-height: 1; display: block; }
.page-icon { height: 100%; display: flex; align-items: center; }
.page-divider { height: 100%; display: flex; flex-direction: column; justify-content: center; }
.page-divider.upright { flex-direction: row; justify-content: center; }
.page-divider :deep(hr) { margin: 0; }
</style>
