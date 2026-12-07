<script setup lang="ts">
// A hero in the app, and on the Page Builder's canvas: its slides one at a time, each a container
// (a grid or a stack, as its Display says) over its background (none, a color or a picture, with an
// optional fade to transparent), fading from one to the next. Dots (across the bottom or down the
// side) and arrows move between them; Auto play moves on by itself every so many seconds, waiting
// while the pointer or the focus is on it, or the tab is hidden (never on the canvas). A click on a
// slide, but not on a button, link or field in it, reports click with the slide's id.
// On the page itself (not inside another component, nor in a module), Full width takes it out to
// the edges beside the navigation, as the footer: the app's page wrapper's, the canvas sheet's.
// First on a page without its header (the canvas has none), it reaches up to the top edge too,
// over the page's padding: right under the navigation.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { HeroSlide, PageComponent } from '../../../api'
import { containerLook, stackLook } from '../../pages/look'
import { backgroundOf, controlsColor, fadeOf, slidesOf } from '../../pages/hero'
import { slotsOf } from '../../pages/slots'
import { usePageRuntime } from './pageRuntime'
import { useDesign } from './design'
import PageGrid from './PageGrid.vue'
import PageStack from './PageStack.vue'

const props = defineProps<{ component: PageComponent; height: string }>()
const runtime = usePageRuntime()
const design = useDesign()
const prop = (key: string) => runtime.prop(props.component, key)

const slides = computed(() => slidesOf(prop('slides')))
const current = computed(() => Math.min(runtime.step(props.component), Math.max(0, slides.value.length - 1)))
const shown = computed<HeroSlide | undefined>(() => slides.value[current.value])
const slot = computed(() => slotsOf(runtime.types.get(props.component.type), prop).find(s => s.name === shown.value?.id) ?? null)
const list = computed(() => (shown.value ? props.component.slots?.[shown.value.id] ?? [] : []))
const stack = computed(() => stackLook(prop))
const indicators = computed(() => String(prop('indicators') ?? 'horizontal'))
const background = (slide: HeroSlide) => backgroundOf(slide, runtime.data.projectId, runtime.data.environment)
const go = (method: string, params: Record<string, string> = {}) => runtime.call(props.component.name, method, params)

// ---- Full width: out to the bounds' edges, measured from where it would be. ----
const place = ref<HTMLElement | null>(null)
/** Out to the edges: where it starts and how wide it is, and how far in its content stays (where the page's content is, as the footer's). */
const bleed = ref<{ left: number; width: number; inLeft: number; inRight: number; up: number } | null>(null)
const wanted = computed(() => prop('fullWidth') === true && !runtime.data.module && (runtime.page.components ?? []).some(c => c.id === props.component.id))
const first = computed(() => runtime.page.components?.[0]?.id === props.component.id)
// Beside a split panel, its edges are the page's own: it doesn't spread over the panel.
const boundsOf = (element: HTMLElement) => (element.closest('.rt-row')?.querySelector(':scope > .rt-split')
  ? element.closest<HTMLElement>('.rt-main') : element.closest<HTMLElement>('[data-full-bleed], .page-wrapper'))
function measure() {
  const element = place.value
  const bounds = wanted.value && element ? boundsOf(element) : null
  if (!element || !bounds) {
    bleed.value = null
    return
  }
  const at = element.getBoundingClientRect()
  const edges = bounds.getBoundingClientRect()
  // On the canvas, zoomed: back to its own pixels.
  const scale = element.offsetWidth ? at.width / element.offsetWidth : 1
  bleed.value = {
    left: Math.round((edges.left - at.left) / scale), width: Math.round(edges.width / scale),
    inLeft: Math.max(0, Math.round((at.left - edges.left) / scale)), inRight: Math.max(0, Math.round((edges.right - at.right) / scale)),
    // Its place doesn't move, so this doesn't change as it's applied.
    up: first.value && !bounds.querySelector('.page-header') ? Math.max(0, Math.round((at.top - edges.top) / scale)) : 0
  }
}
let observer: ResizeObserver | null = null
onMounted(() => {
  observer = new ResizeObserver(measure)
  observer.observe(place.value!)
  const bounds = boundsOf(place.value!)
  if (bounds) observer.observe(bounds)
  window.addEventListener('resize', measure)
  measure()
})
watch([wanted, first], () => measure())

// ---- Auto play: it waits while the pointer or the focus is on it. ----
const section = ref<HTMLElement | null>(null)
const waiting = () => !!section.value?.matches(':hover, :focus-within') || document.hidden
let timer: ReturnType<typeof setInterval> | null = null
function restart() {
  if (timer) clearInterval(timer)
  timer = null
  if (design || prop('autoPlay') !== true || slides.value.length < 2) return
  const seconds = Math.max(1, Number(prop('interval') ?? 5) || 5)
  timer = setInterval(() => {
    if (!waiting()) void go('next')
  }, seconds * 1000)
}
// A slide shown by hand gets its whole time too.
watch([() => prop('autoPlay'), () => prop('interval'), () => slides.value.length, current], restart, { immediate: true })
onBeforeUnmount(() => {
  if (timer) clearInterval(timer)
  observer?.disconnect()
  window.removeEventListener('resize', measure)
})

// ---- Click ----
const clickable = computed(() => !design && (props.component.events ?? []).some(h => h.event === 'click' && !h.disabled))
function click(event: Event) {
  if (design || !shown.value) return
  if ((event.target as HTMLElement).closest('a, button, input, select, textarea, label, [role="button"], [contenteditable="true"]')) return
  void runtime.fire(props.component, 'click', shown.value.id, true)
}

const style = computed(() => {
  const look = containerLook(prop).style
  return [
    prop('showBorder') === true ? { ...look, borderStyle: 'solid' } : {},
    bleed.value ? { marginLeft: `${bleed.value.left}px`, width: `${bleed.value.width}px`, borderRadius: '0' } : {},
    bleed.value?.up ? { top: `-${bleed.value.up}px`, height: `calc(100% + ${bleed.value.up}px)` } : {},
    { '--hero-controls': controlsColor(prop('controls'), shown.value) }
  ]
})
</script>

<template>
  <div ref="place" class="rt-hero-place" :style="{ height }">
    <section ref="section" :class="['rt-hero', { clickable }]" :style="style" role="region" aria-roledescription="carousel" :aria-label="component.name">
      <Transition name="rt-hero-fade">
        <div v-if="shown" :key="shown.id" class="rt-hero-slide" :style="background(shown)" role="group" aria-roledescription="slide"
          :aria-label="`${shown.label} (${current + 1} of ${slides.length})`" :tabindex="clickable ? 0 : undefined" @click="click" @keydown.enter.self="click">
          <div v-if="fadeOf(shown)" class="rt-hero-fade" :style="fadeOf(shown)!" />
          <div v-if="slot" :class="['rt-hero-body', { 'p-0': prop('padding') === 'none', design: design?.editable }]"
            :style="bleed ? { '--hero-in-left': `${bleed.inLeft}px`, '--hero-in-right': `${bleed.inRight}px`, '--hero-in-top': `${bleed.up}px` } : undefined">
            <template v-if="design?.editable">
              <component :is="design.Stack" v-if="slot.layout === 'Stack'" :owner="component.id" :slot-name="slot.name" :list="list" :stack-style="stack.style" :row="stack.row" fill />
              <component :is="design.Grid" v-else :owner="component.id" :slot-name="slot.name" :list="list" fill />
            </template>
            <PageStack v-else-if="slot.layout === 'Stack'" :list="list" :stack-style="stack.style" :row="stack.row" />
            <PageGrid v-else :list="list" />
          </div>
        </div>
      </Transition>

      <template v-if="slides.length > 1">
        <template v-if="prop('showArrows') === true">
          <button type="button" class="carousel-control-prev rt-hero-control" data-design-live aria-label="Previous slide" @click.stop="go('previous')">
            <span class="carousel-control-prev-icon" aria-hidden="true" />
          </button>
          <button type="button" class="carousel-control-next rt-hero-control" data-design-live aria-label="Next slide" @click.stop="go('next')">
            <span class="carousel-control-next-icon" aria-hidden="true" />
          </button>
        </template>
        <div v-if="indicators !== 'none'" :class="['carousel-indicators carousel-indicators-dot rt-hero-dots', { 'carousel-indicators-vertical': indicators === 'vertical' }]"
          data-design-live>
          <button v-for="(slide, index) in slides" :key="slide.id" type="button" data-target :class="{ active: index === current }"
            :aria-current="index === current ? 'true' : undefined" :aria-label="slide.label" :title="slide.label" @click.stop="go('setSlide', { slide: slide.id })" />
        </div>
      </template>
    </section>
  </div>
</template>

<style scoped>
.rt-hero-place { position: relative; }
.rt-hero { position: relative; height: 100%; overflow: hidden; border: 0 solid transparent; border-radius: var(--tblr-border-radius); }
.rt-hero.clickable .rt-hero-slide { cursor: pointer; }
.rt-hero-slide { position: absolute; inset: 0; display: flex; flex-direction: column; }
.rt-hero-fade { position: absolute; inset: 0; pointer-events: none; }
.rt-hero-body { position: relative; flex: 1; min-height: 0; min-width: 0; display: flex; flex-direction: column; overflow: auto;
  --hero-pad: var(--t-space-4, 1rem);
  padding: calc(var(--hero-in-top, 0px) + var(--hero-pad)) calc(var(--hero-in-right, 0px) + var(--hero-pad)) var(--hero-pad) calc(var(--hero-in-left, 0px) + var(--hero-pad)); }
.rt-hero-body.p-0 { padding: var(--hero-in-top, 0px) var(--hero-in-right, 0px) 0 var(--hero-in-left, 0px) !important; }
.rt-hero-body > :deep(*) { flex: 1 1 auto; }
/* The slides cross-fade: the one leaving and the one coming are on top of each other. */
.rt-hero-fade-enter-active, .rt-hero-fade-leave-active { transition: opacity 0.6s ease; }
.rt-hero-fade-enter-from, .rt-hero-fade-leave-to { opacity: 0; }
@media (prefers-reduced-motion: reduce) {
  .rt-hero-fade-enter-active, .rt-hero-fade-leave-active { transition: none; }
}
/* Dots and arrows in the hero's controls color. */
.rt-hero-dots { --tblr-carousel-indicator-active-bg: var(--hero-controls); z-index: 3; }
.rt-hero-control { width: 4rem; z-index: 3; color: var(--hero-controls); filter: none; }
.rt-hero-control:hover, .rt-hero-control:focus { color: var(--hero-controls); }
</style>
