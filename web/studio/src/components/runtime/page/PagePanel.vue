<script setup lang="ts">
// A side or modal panel in the app, shown while it isn't hidden: something shows it (an event
// handler calling its show method), and the close button, Esc, or a click outside (when "Close
// when clicking outside" is on) hides it. Drawn here rather than with Gears UI's slideover and
// modal so it stays inside the app's theme and can go without an overlay. Its components stack
// top to bottom; its footer buttons report footerButtonClick with their id.
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import type { FooterButton, PageComponent } from '../../../api'
import { cssSize } from '../../pages/builder'
import { buttonColor, buttonVariant } from '../../pages/look'
import { usePageRuntime } from './pageRuntime'
import PageItem from './PageItem.vue'

const props = defineProps<{ panel: PageComponent }>()
const runtime = usePageRuntime()
const prop = (key: string) => runtime.prop(props.panel, key)
const element = ref<HTMLElement | null>(null)

const open = computed(() => !runtime.hidden(props.panel))
const side = computed(() => props.panel.type === 'sidePanel')
const position = computed(() => (prop('position') === 'left' ? 'left' : 'right'))
const overlay = computed(() => prop('showOverlay') !== false)
const outsideCloses = computed(() => prop('closeOnOutsideClick') !== false)
const buttons = computed(() => (Array.isArray(prop('footerButtons')) ? prop('footerButtons') as unknown as FooterButton[] : []))
const children = computed(() => (props.panel.slots?.body ?? []).filter(c => !runtime.hidden(c)))

// Percentages are of the window (the panel's layer has no width of its own to take them from).
const ofWindow = (size: string | null) => size?.replace(/%$/, 'vw') ?? null
const style = computed(() => {
  if (side.value) return { width: `min(${ofWindow(cssSize(runtime.definition(props.panel, 'width'), prop('width'))) ?? '25vw'}, 100vw)` }
  if (prop('size') === 'full') return { width: 'calc(100vw - 2rem)', height: 'calc(100vh - 2rem)' }
  return { width: `min(${ofWindow(cssSize(runtime.definition(props.panel, 'size'), prop('size'))) ?? '540px'}, calc(100vw - 2rem))` }
})

const close = () => runtime.setHidden(props.panel, true)
function key(event: KeyboardEvent) {
  if (event.key === 'Escape') close()
}
// Without an overlay, a click elsewhere on the page closes it (when that's on).
function pointer(event: PointerEvent) {
  if (!overlay.value && outsideCloses.value && element.value && !element.value.contains(event.target as Node)) close()
}
watch(open, async value => {
  window.removeEventListener('keydown', key)
  document.removeEventListener('pointerdown', pointer, true)
  if (!value) return
  window.addEventListener('keydown', key)
  // After the click that opened it.
  setTimeout(() => document.addEventListener('pointerdown', pointer, true))
  await nextTick()
  element.value?.focus()
}, { immediate: true })
onBeforeUnmount(() => {
  window.removeEventListener('keydown', key)
  document.removeEventListener('pointerdown', pointer, true)
})
</script>

<template>
  <Transition name="rt-fade">
    <div v-if="open && overlay" class="rt-overlay" @click="outsideCloses && close()" />
  </Transition>
  <Transition :name="side ? `rt-slide-${position}` : 'rt-pop'">
    <div v-if="open" :class="['rt-panel-layer', side ? `side at-${position}` : 'modal', { expands: prop('expandToFit') === true, blocking: overlay }]"
      @click.self="overlay && outsideCloses && close()">
      <section ref="element" class="rt-panel card mb-0" :style="style" role="dialog" aria-modal="true" :aria-label="String(prop('title') ?? panel.name)" tabindex="-1">
        <div v-if="prop('showHeader') !== false" class="card-header">
          <h3 class="card-title text-truncate">{{ prop('title') }}</h3>
          <div class="card-actions">
            <TButton size="sm" variant="ghost" color="neutral" icon="x" square aria-label="Close" @click="close" />
          </div>
        </div>
        <div :class="['rt-panel-body', { 'p-0': prop('padding') === 'none' }]">
          <PageItem v-for="component in children" :key="component.id" :component="component" stacked />
        </div>
        <div v-if="prop('showFooter') !== false && buttons.length" class="card-footer d-flex justify-content-end t-gap-2">
          <TButton v-for="b in buttons" :key="b.id" :label="b.label" :variant="buttonVariant(b.variant)" :color="buttonColor(b.color).color"
            :style="buttonColor(b.color).style" @click="runtime.fire(panel, 'footerButtonClick', b.id)" />
        </div>
      </section>
    </div>
  </Transition>
</template>

<style scoped>
.rt-overlay { position: fixed; inset: 0; z-index: 1050; background: rgba(25, 25, 25, 0.35); }
.rt-panel-layer { position: fixed; z-index: 1051; display: flex; pointer-events: none; }
.rt-panel-layer > .rt-panel { pointer-events: auto; outline: none; box-shadow: var(--tblr-shadow-dropdown, 0 16px 24px rgba(0, 0, 0, 0.2)); }
.rt-panel-layer.side { top: 0; bottom: 0; }
.rt-panel-layer.side.at-right { right: 0; }
.rt-panel-layer.side.at-left { left: 0; }
.rt-panel-layer.side > .rt-panel { height: 100%; border-radius: 0; border-top: 0; border-bottom: 0; }
.rt-panel-layer.modal { inset: 0; align-items: center; justify-content: center; padding: var(--t-space-4); overflow-y: auto; }
/* With an overlay, the layer around a modal takes the clicks (to close it); without, the page behind does. */
.rt-panel-layer.modal.blocking { pointer-events: auto; }
.rt-panel-layer.modal > .rt-panel { max-height: calc(100vh - 2 * var(--t-space-4)); }
.rt-panel-layer.modal.expands { align-items: flex-start; }
.rt-panel-layer.modal.expands > .rt-panel { max-height: none; }
.rt-panel { display: flex; flex-direction: column; }
.rt-panel-body { flex: 1 1 auto; min-height: 0; overflow-x: hidden; overflow-y: auto; display: flex; flex-direction: column; gap: var(--t-gap); padding: var(--tblr-card-spacer-y) var(--tblr-card-spacer-x); }
.expands .rt-panel-body { overflow: visible; }
.rt-panel-body > * { flex-shrink: 0; }
@media (max-width: 767.98px) {
  .rt-panel-layer.side > .rt-panel { width: 100vw !important; }
}

.rt-fade-enter-active, .rt-fade-leave-active { transition: opacity 0.2s ease; }
.rt-fade-enter-from, .rt-fade-leave-to { opacity: 0; }
.rt-slide-right-enter-active, .rt-slide-right-leave-active, .rt-slide-left-enter-active, .rt-slide-left-leave-active { transition: transform 0.25s ease; }
.rt-slide-right-enter-from, .rt-slide-right-leave-to { transform: translateX(100%); }
.rt-slide-left-enter-from, .rt-slide-left-leave-to { transform: translateX(-100%); }
.rt-pop-enter-active, .rt-pop-leave-active { transition: opacity 0.2s ease, transform 0.2s ease; }
.rt-pop-enter-from, .rt-pop-leave-to { opacity: 0; transform: scale(0.97); }
@media (prefers-reduced-motion: reduce) {
  .rt-fade-enter-active, .rt-fade-leave-active, .rt-slide-right-enter-active, .rt-slide-right-leave-active,
  .rt-slide-left-enter-active, .rt-slide-left-leave-active, .rt-pop-enter-active, .rt-pop-leave-active { transition: none; }
}
</style>
