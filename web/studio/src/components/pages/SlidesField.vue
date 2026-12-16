<script setup lang="ts">
// A hero's slides, in the inspector (the Slides property kind): each one's label, in order, to add,
// move and remove; and the one shown on the canvas opened, with its background (none, a color, or
// a picture: with the page, from File Storage or a URL, covering the slide or shown whole) and its
// fade (a color at one edge fading to transparent across the slide). Choosing a slide here shows
// it on the canvas, where its components are edited.
import { computed } from 'vue'
import type { HeroSlide, JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { newId, useBuilder } from './builder'
import { maxSlides, savedSlide, slidesOf } from './hero'
import MediaSourceField from './media/MediaSourceField.vue'
import PropertyField from './PropertyField.vue'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()

const slides = computed(() => slidesOf(props.value))
const open = computed(() => slides.value.find(s => s.id === builder.editingStep[props.component.id])?.id ?? slides.value[0]?.id ?? null)
const write = (next: HeroSlide[]) => emit('change', next.map(savedSlide) as unknown as JsonValue)
const change = (index: number, patch: Partial<HeroSlide>) => write(slides.value.map((s, i) => (i === index ? { ...s, ...patch } : s)))
function move(index: number, by: number) {
  const next = [...slides.value]
  const [slide] = next.splice(index, 1)
  next.splice(index + by, 0, slide!)
  write(next)
}
function add() {
  const id = newId()
  write([...slides.value, { id, label: `Slide ${slides.value.length + 1}`, background: 'none' }])
  builder.editingStep[props.component.id] = id
}
const show = (slide: HeroSlide) => (builder.editingStep[props.component.id] = slide.id)

// The theme's colors (as a border color's), for a background; for a fade, Default is black.
const themeColors = computed(() => builder.types.get(props.component.type)?.properties.find(p => p.key === 'borderColor')?.options ?? [])
const colorDefinition = computed<PropertyDefinition>(() => ({
  ...props.definition, key: 'color', label: 'Color', kind: 'Color', help: null, showWhen: null, default: 'primary',
  options: themeColors.value.filter(o => o.value !== 'default')
}))
const fadeColorDefinition = computed<PropertyDefinition>(() => ({
  ...props.definition, key: 'fadeColor', label: 'Fade color', kind: 'Color', help: null, showWhen: null, default: 'default',
  options: themeColors.value.map(o => (o.value === 'default' ? { ...o, label: 'Black' } : o))
}))
const pictureDefinition = computed<PropertyDefinition>(() => ({ ...props.definition, key: 'image', label: 'Picture', kind: 'Image', help: null, showWhen: null, default: null }))
const backgrounds = [{ label: 'None', value: 'none' }, { label: 'Color', value: 'color' }, { label: 'Picture', value: 'image' }]
const fits = [{ label: 'Cover the slide', value: 'cover' }, { label: 'Show it whole', value: 'contain' }]
const fades = [
  { label: 'None', value: 'none' }, { label: 'From the bottom', value: 'bottom' }, { label: 'From the top', value: 'top' },
  { label: 'From the left', value: 'left' }, { label: 'From the right', value: 'right' }
]
</script>

<template>
  <div class="vstack gap-1">
    <div v-for="(slide, index) in slides" :key="slide.id" :class="['slide', { open: slide.id === open }]">
      <div class="d-flex align-items-center gap-1">
        <button type="button" class="slide-number" :aria-label="`Show ${slide.label} on the canvas`" :aria-pressed="slide.id === open" @click="show(slide)">{{ index + 1 }}</button>
        <TInput :model-value="slide.label" size="sm" :disabled="disabled" :aria-label="`Slide ${index + 1} label`" class="flex-fill"
          @focus="show(slide)" @update:model-value="v => change(index, { label: String(v ?? '') })" />
        <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square aria-label="Move up" :disabled="disabled || index === 0" @click="move(index, -1)" />
        <TButton size="sm" variant="ghost" color="neutral" icon="arrow-down" square aria-label="Move down" :disabled="disabled || index === slides.length - 1" @click="move(index, 1)" />
        <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the slide" :disabled="disabled || slides.length <= 1"
          @click="write(slides.filter((_, i) => i !== index))" />
      </div>
      <div v-if="slide.id === open" class="slide-settings vstack gap-2">
        <TFormField label="Background" class="mb-0">
          <TSelect :model-value="slide.background" :items="backgrounds" size="sm" :disabled="disabled" :aria-label="`${slide.label} background`"
            @update:model-value="v => change(index, { background: (v as HeroSlide['background']) ?? 'none', ...(v === 'color' && !slide.color ? { color: 'primary' } : {}) })" />
        </TFormField>
        <PropertyField v-if="slide.background === 'color'" :definition="colorDefinition" :value="slide.color ?? 'primary'" :disabled="disabled"
          @change="v => change(index, { color: String(v) })" />
        <template v-if="slide.background === 'image'">
          <MediaSourceField :definition="pictureDefinition" :value="(slide.image ?? undefined) as unknown as JsonValue" :disabled="disabled"
            @change="v => change(index, { image: v as unknown as HeroSlide['image'] })" />
          <TFormField label="Fit" class="mb-0">
            <TSelect :model-value="slide.fit ?? 'cover'" :items="fits" size="sm" :disabled="disabled" :aria-label="`${slide.label} picture fit`"
              @update:model-value="v => change(index, { fit: v === 'contain' ? 'contain' : 'cover' })" />
          </TFormField>
        </template>
        <TFormField label="Fade" class="mb-0" description="A color at one edge, fading to transparent across the slide: to set text off a picture.">
          <TSelect :model-value="slide.fade ?? 'none'" :items="fades" size="sm" :disabled="disabled" :aria-label="`${slide.label} fade`"
            @update:model-value="v => change(index, { fade: (v as HeroSlide['fade']) ?? 'none' })" />
        </TFormField>
        <PropertyField v-if="slide.fade && slide.fade !== 'none'" :definition="fadeColorDefinition" :value="slide.fadeColor ?? 'default'" :disabled="disabled"
          @change="v => change(index, { fadeColor: v === 'default' ? null : String(v) })" />
      </div>
    </div>
    <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a slide" :disabled="disabled || slides.length >= maxSlides" @click="add" />
  </div>
</template>

<style scoped>
.slide { border-radius: var(--tblr-border-radius); }
.slide.open { background: var(--tblr-bg-surface-secondary); padding: var(--t-space-1); }
.slide-settings { padding: var(--t-space-2) var(--t-space-1) var(--t-space-1); }
.slide-number {
  flex: 0 0 auto; width: 1.5rem; height: 1.5rem; padding: 0; border: 1px solid var(--tblr-border-color); border-radius: 50%;
  background: none; color: var(--tblr-secondary); font-size: 0.75rem; line-height: 1;
}
.slide.open .slide-number { border-color: var(--tblr-primary); background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff); }
</style>
