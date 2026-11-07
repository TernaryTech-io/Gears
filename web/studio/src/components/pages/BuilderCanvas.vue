<script setup lang="ts">
// The Page Builder's canvas: the page's 12-column grid at its max width, its split panels beside
// it, and the side or modal panel that's selected (or holds the selection) open over it, as the
// app will show them. Clicking an empty spot selects the page; the zoom scales it all but the
// open panel.
import { computed } from 'vue'
import type { PageComponent } from '../../api'
import { PAGE, cssSize, useBuilder } from './builder'
import GridSurface from './GridSurface.vue'
import StackSurface from './StackSurface.vue'

const builder = useBuilder()
const page = builder.page

const sizeOf = (component: PageComponent | null, key: string) =>
  cssSize(builder.typeOf(component).properties.find(p => p.key === key), builder.prop(component, key))

const maxWidth = computed(() => sizeOf(null, 'maxWidth') ?? '100%')
const pagePadding = computed(() => builder.prop(null, 'padding') !== 'none')
const title = computed(() => String(builder.prop(null, 'title') ?? ''))

// Split panels: hidden ones show only while they're selected or hold the selection.
const splits = computed(() => (page.value.frames ?? []).filter(f => f.type === 'splitPanel'
  && (builder.prop(f, 'hidden') !== true || builder.selectionIn(f))))
const split = (side: string) => splits.value.find(f => String(builder.prop(f, 'position')) === side) ?? null

const panel = builder.openPanel
const panelStyle = computed(() => {
  const open = panel.value
  if (!open) return {}
  if (open.type === 'sidePanel') return { width: `min(${sizeOf(open, 'width') ?? '400px'}, 100%)` }
  return builder.prop(open, 'size') === 'full' ? { width: '100%', height: '100%' } : { width: `min(${sizeOf(open, 'size') ?? '540px'}, calc(100% - 2rem))` }
})
const footerButtons = computed(() => {
  const value = panel.value ? builder.prop(panel.value, 'footerButtons') : null
  return Array.isArray(value) ? value as { id: string; label: string; variant: string; color: string }[] : []
})
const buttonColor = (color: string) => ({ primary: 'primary', secondary: 'neutral', success: 'success', warning: 'warning', danger: 'error', info: 'info' } as const)[color as 'primary'] ?? 'primary'
</script>

<template>
  <div class="canvas-viewport" data-canvas @click="builder.select(null)">
    <div class="canvas-scroll">
      <div class="canvas-zoom" :style="{ transform: `scale(${builder.zoom.value})`, width: `${100 / builder.zoom.value}%` }">
        <div class="canvas-row">
          <template v-for="side in ['left', 'right']" :key="side">
            <section v-if="split(side)" :class="['split-panel', side, { selected: builder.selected.value === split(side)!.id, hidden: builder.prop(split(side), 'hidden') === true }]"
              :style="{ width: sizeOf(split(side), 'width') ?? '50%', order: side === 'left' ? 0 : 2 }" :data-component-id="split(side)!.id"
              @click.stop="builder.select(split(side)!.id)">
              <span class="frame-name"><TIcon name="layout-columns" />{{ split(side)!.name }}</span>
              <div :class="['split-body', { 'no-padding': builder.prop(split(side), 'padding') === 'none' }]">
                <GridSurface :owner="split(side)!.id" :list="split(side)!.slots?.body ?? []" :min-rows="60" />
              </div>
            </section>
          </template>
          <section class="page-sheet" :style="{ maxWidth, padding: pagePadding ? '1rem' : '0' }" @click.stop="builder.select(null)">
            <h2 v-if="title" class="page-title mb-3">{{ title }}</h2>
            <GridSurface :owner="PAGE" :list="page.components ?? []" :min-rows="80" />
          </section>
        </div>
      </div>
    </div>

    <!-- The open side or modal panel, over the canvas. -->
    <div v-if="panel" :class="['panel-layer', panel.type, `at-${builder.prop(panel, 'position')}`]" @click.stop="builder.select(null)">
      <div v-if="builder.prop(panel, 'showOverlay') !== false" class="panel-overlay" />
      <section :class="['panel-frame card mb-0', { selected: builder.selected.value === panel.id }]" :style="panelStyle" :data-component-id="panel.id"
        @click.stop="builder.select(panel.id)">
        <div v-if="builder.prop(panel, 'showHeader') !== false" class="card-header">
          <h3 class="card-title text-truncate">{{ builder.prop(panel, 'title') }}</h3>
          <div class="card-actions d-flex align-items-center gap-2">
            <span class="frame-tag"><TIcon :name="panel.type === 'sidePanel' ? 'layout-sidebar-right' : 'app-window'" />{{ panel.name }}</span>
            <TButton size="sm" variant="ghost" color="neutral" icon="x" square aria-label="Close the panel" @click.stop="builder.select(null)" />
          </div>
        </div>
        <div :class="['panel-body', { 'no-padding': builder.prop(panel, 'padding') === 'none' }]">
          <StackSurface :owner="panel.id" :list="panel.slots?.body ?? []" />
        </div>
        <div v-if="builder.prop(panel, 'showFooter') !== false" class="card-footer d-flex justify-content-end gap-2">
          <TButton v-for="button in footerButtons" :key="button.id" :label="button.label" :variant="button.variant as 'solid'" :color="buttonColor(button.color)" tabindex="-1" />
          <span v-if="!footerButtons.length" class="small text-secondary me-auto">No footer buttons. Add them in the panel's properties.</span>
        </div>
        <span v-if="builder.prop(panel, 'showHeader') === false" class="frame-tag floating"><TIcon :name="panel.type === 'sidePanel' ? 'layout-sidebar-right' : 'app-window'" />{{ panel.name }}</span>
      </section>
    </div>
  </div>
</template>

<style scoped>
.canvas-viewport { position: relative; height: 100%; min-height: 0; overflow: hidden; background: var(--tblr-bg-surface-secondary); }
.canvas-scroll { height: 100%; overflow: auto; padding: 1.25rem; }
.canvas-zoom { transform-origin: top left; }
.canvas-row { display: flex; align-items: stretch; gap: 0.75rem; min-height: calc(100vh - 12rem); }
.page-sheet {
  order: 1; flex: 1 1 24rem; min-width: 18rem; margin: 0 auto; width: 100%;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius-lg);
  box-shadow: var(--tblr-shadow-card);
}
.split-panel {
  position: relative; flex: 0 1 auto; min-width: 10rem;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius-lg); cursor: default;
}
.split-panel.selected { outline: 2px solid var(--tblr-primary); }
.split-panel.hidden { opacity: 0.6; }
.split-body { padding: 1rem; }
.split-body.no-padding { padding: 0; }
.frame-name {
  position: absolute; top: -0.6rem; left: 0.5rem; z-index: 5; display: inline-flex; align-items: center; gap: 0.25rem;
  padding: 0 0.4rem; border-radius: 3px; font-size: 0.6875rem; line-height: 1.15rem; white-space: nowrap;
  background: var(--tblr-bg-surface); color: var(--tblr-secondary); border: 1px solid var(--tblr-border-color);
}
.selected > .frame-name { background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff); border-color: var(--tblr-primary); }

.panel-layer { position: absolute; inset: 0; z-index: 20; display: flex; padding: 0; }
.panel-overlay { position: absolute; inset: 0; background: rgba(24, 36, 51, 0.45); }
.panel-layer.sidePanel { justify-content: flex-end; }
.panel-layer.sidePanel.at-left { justify-content: flex-start; }
.panel-layer.modalPanel { align-items: center; justify-content: center; padding: 1rem; }
.panel-frame { position: relative; display: flex; flex-direction: column; max-height: 100%; border-radius: 0; box-shadow: var(--tblr-shadow-dropdown); }
.panel-layer.modalPanel .panel-frame { border-radius: var(--tblr-border-radius-lg); max-height: calc(100% - 2rem); }
.panel-layer.sidePanel .panel-frame { height: 100%; }
.panel-frame.selected { outline: 2px solid var(--tblr-primary); outline-offset: -2px; }
.panel-body { flex: 1 1 auto; min-height: 8rem; overflow: auto; padding: 1rem; }
.panel-body.no-padding { padding: 0; }
.frame-tag {
  display: inline-flex; align-items: center; gap: 0.25rem; padding: 0 0.4rem; border-radius: 3px; font-size: 0.6875rem; line-height: 1.15rem;
  white-space: nowrap; background: var(--tblr-bg-surface-secondary); color: var(--tblr-secondary);
}
.selected .frame-tag { background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff); }
.frame-tag.floating { position: absolute; top: 0.4rem; right: 0.5rem; z-index: 5; }
</style>
