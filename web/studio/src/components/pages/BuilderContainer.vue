<script setup lang="ts">
// A container in the builder: Container, Collapsible container or Stepped container, as a card with
// its border, its header (a title; a collapsible one's with the fold toggle; a stepped one's
// steps), its body laid out on a grid or in a stack, and its footer (buttons; a stepped one's
// Previous and Next). A stepped container shows the step being edited: choose another on its
// steps. Folding a collapsible one here sets whether it starts folded.
import { computed } from 'vue'
import type { FooterButton, PageComponent } from '../../api'
import { useBuilder } from './builder'
import { buttonColor, buttonVariant, containerLook, stackLook } from './look'
import { stepsOf } from './slots'
import GridSurface from './GridSurface.vue'
import StackSurface from './StackSurface.vue'
import StepIndicator from './StepIndicator.vue'
import TabStrip from './TabStrip.vue'

const props = defineProps<{ component: PageComponent }>()
const builder = useBuilder()
const prop = (key: string) => builder.shown(props.component, key)

const type = computed(() => props.component.type)
const look = computed(() => containerLook(prop))
const stack = computed(() => stackLook(prop))
const slot = computed(() => builder.activeSlot(props.component))
const list = computed(() => (slot.value ? props.component.slots?.[slot.value.name] ?? [] : []))

const collapsible = computed(() => type.value === 'collapsibleContainer')
const collapsed = computed(() => collapsible.value && prop('collapsed') === true)
const showHeader = computed(() => collapsible.value || ((type.value === 'container' || type.value === 'form') && prop('showHeader') !== false))
// A form's footer: Submit, and Reset (or whatever its second button says).
const isForm = computed(() => type.value === 'form')
const buttons = computed(() => (prop('showFooter') === true && Array.isArray(prop('footerButtons')) ? prop('footerButtons') as unknown as FooterButton[] : []))

const steps = computed(() => (type.value === 'steppedContainer' ? stepsOf(prop) : []))
const tabs = computed(() => (type.value === 'tabbedContainer' ? stepsOf(prop, 'tabs') : []))
const vertical = computed(() => tabs.value.length > 0 && prop('tabPosition') === 'left')
const stepIndex = computed(() => Math.max(0, (steps.value.length ? steps.value : tabs.value).findIndex(s => s.id === slot.value?.name)))
// Choosing a step or tab on the canvas edits it.
function chooseStep(index: number) {
  const step = (steps.value.length ? steps.value : tabs.value)[index]
  if (step) builder.editingStep[props.component.id] = step.id
}
</script>

<template>
  <div :class="['page-container card mb-0', { collapsed }]" :style="look.style">
    <div v-if="showHeader" class="card-header">
      <TButton v-if="collapsible" size="sm" variant="ghost" color="neutral" square :icon="collapsed ? 'chevron-right' : 'chevron-down'"
        :aria-label="collapsed ? 'Starts folded: open it' : 'Starts open: fold it'" :title="collapsed ? 'Starts folded' : 'Starts open'" class="t-me-1"
        @pointerdown.stop @click.stop="builder.setProp(component.id, 'collapsed', !collapsed)" />
      <h3 class="card-title text-truncate">{{ prop('title') }}</h3>
    </div>
    <StepIndicator v-if="steps.length" :steps="steps" :current="stepIndex" :numbers="prop('showStepNumbers') !== false"
      :completed="prop('indicateCompleted') === true" clickable class="border-bottom" @pointerdown.stop @select="chooseStep" />

    <div v-if="tabs.length && !vertical" class="card-header tab-header" @pointerdown.stop>
      <TabStrip :tabs="tabs" :current="stepIndex" :vertical="false" :display="String(prop('tabDisplay') ?? 'both')" @select="chooseStep" />
    </div>
    <div :class="['page-container-main', { vertical }]">
      <TabStrip v-if="vertical" :tabs="tabs" :current="stepIndex" vertical :display="String(prop('tabDisplay') ?? 'both')" class="border-end" @pointerdown.stop
        @select="chooseStep" />
      <div v-if="!collapsed && slot" :class="['page-container-body', { 'no-padding': prop('padding') === 'none' }]">
        <StackSurface v-if="slot.layout === 'Stack'" :owner="component.id" :slot-name="slot.name" :list="list" :stack-style="stack.style" :row="stack.row" fill />
        <GridSurface v-else :owner="component.id" :slot-name="slot.name" :list="list" fill />
      </div>
    </div>

    <div v-if="steps.length && prop('showFooter') !== false" class="card-footer page-container-footer justify-content-between">
      <TButton color="neutral" variant="outline" icon="arrow-left" :label="String(prop('previousLabel') ?? 'Previous')" tabindex="-1" class="pe-none" />
      <TButton trailing-icon="arrow-right" :label="String(prop('nextLabel') ?? 'Next')" tabindex="-1" class="pe-none" />
    </div>
    <div v-else-if="isForm && prop('showFooter') !== false" class="card-footer page-container-footer justify-content-end">
      <TButton v-if="prop('resetLabel')" color="neutral" variant="outline" :label="String(prop('resetLabel'))" tabindex="-1" class="pe-none" />
      <TButton :label="String(prop('submitLabel') || 'Submit')" tabindex="-1" class="pe-none" />
    </div>
    <div v-else-if="buttons.length" class="card-footer page-container-footer justify-content-end">
      <TButton v-for="b in buttons" :key="b.id" :label="b.label" :variant="buttonVariant(b.variant)" :color="buttonColor(b.color).color"
        :style="buttonColor(b.color).style" tabindex="-1" class="pe-none" />
    </div>
    <div v-else-if="prop('showFooter') === true && !steps.length && !isForm" class="card-footer small text-secondary">No footer buttons yet. Add them in its properties.</div>
  </div>
</template>

<style scoped>
.page-container { height: 100%; display: flex; flex-direction: column; overflow: hidden; }
.page-container.collapsed { height: auto; }
.tab-header { padding: var(--t-space-2) var(--tblr-card-cap-padding-x) 0; }
.page-container-main { flex: 1; min-height: 0; display: flex; flex-direction: column; }
.page-container-main.vertical { flex-direction: row; }
.page-container-main.vertical > .tab-strip { flex: 0 0 auto; max-width: 40%; }
.page-container-body { flex: 1; min-height: 0; min-width: 0; overflow: auto; padding: var(--tblr-card-spacer-y) var(--tblr-card-spacer-x); }
.page-container-footer { display: flex; gap: var(--t-space-2); }
.page-container-body.no-padding { padding: 0; }
</style>
