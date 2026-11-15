<script setup lang="ts">
// A Form in the app (and on the Page Builder's canvas, its body the builder's surface): a card with
// its title, its inputs (on its grid or in its stack), and Submit and Reset in its footer (with
// what went wrong, if it didn't save). It opens in its mode: creating, at
// its inputs' defaults; editing or viewing, the record its Record names, loaded again when that
// changes. The runtime keeps its state and does the work (pageRuntime's forms).
import { computed, onMounted, watch } from 'vue'
import type { PageComponent } from '../../../api'
import { containerLook, stackLook } from '../../pages/look'
import { slotsOf } from '../../pages/slots'
import { usePageRuntime } from './pageRuntime'
import { useDesign } from './design'
import PageGrid from './PageGrid.vue'
import PageStack from './PageStack.vue'

const props = defineProps<{ component: PageComponent; height: string }>()
const runtime = usePageRuntime()
const design = useDesign()
const prop = (key: string) => runtime.prop(props.component, key)
const look = computed(() => containerLook(prop))
const stack = computed(() => stackLook(prop))
const expands = computed(() => prop('height') !== 'fixed')
const slot = computed(() => slotsOf(runtime.types.get(props.component.type), prop)[0])
const list = computed(() => props.component.slots?.[slot.value?.name ?? 'body'] ?? [])
const state = computed(() => runtime.forms[props.component.id])

onMounted(() => void runtime.openForm(props.component))
// Editing or viewing: its record again when Record changes.
watch(() => String(prop('recordId') ?? '').trim(), (now, before) => {
  if (now !== before && state.value && state.value.mode !== 'create') void runtime.call(props.component.name, 'setMode', { mode: state.value.mode })
})

const submitLabel = computed(() => String(prop('submitLabel') ?? '') || 'Submit')
const resetLabel = computed(() => String(prop('resetLabel') ?? ''))
const style = computed(() => [look.value.style, expands.value ? { minHeight: props.height } : { height: props.height }])
</script>

<template>
  <form :class="['card mb-0 rt-form', { expands }]" :style="style" novalidate :aria-busy="state?.loading || state?.saving" @submit.prevent="runtime.call(component.name, 'submit')">
    <div v-if="prop('showHeader') !== false" class="card-header">
      <h3 class="card-title">{{ prop('title') }}</h3>
      <TBadge v-if="state?.mode === 'view'" color="neutral" label="View" class="ms-auto" />
    </div>
    <div :class="['rt-form-body', { 'p-0': prop('padding') === 'none', design: design?.editable }]">
      <template v-if="design?.editable && slot">
        <component :is="design.Stack" v-if="slot.layout === 'Stack'" :owner="component.id" :slot-name="slot.name" :list="list" :stack-style="stack.style" :row="stack.row" fill />
        <component :is="design.Grid" v-else :owner="component.id" :slot-name="slot.name" :list="list" fill />
      </template>
      <PageStack v-else-if="slot?.layout === 'Stack'" :list="list" :stack-style="stack.style" :row="stack.row" />
      <PageGrid v-else :list="list" />
    </div>
    <div v-if="state?.error && prop('showFooter') === false" class="rt-form-error small text-danger" role="alert">{{ state.error }}</div>
    <div v-if="prop('showFooter') !== false && state?.mode !== 'view'" class="card-footer rt-form-footer">
      <span v-if="state?.error" class="small text-danger me-auto" role="alert">{{ state.error }}</span>
      <span v-else class="me-auto" />
      <TButton v-if="resetLabel" type="button" color="neutral" variant="outline" :label="resetLabel" :disabled="state?.saving"
        @click="runtime.call(component.name, 'reset')" />
      <TButton type="submit" :label="submitLabel" :loading="state?.saving" :disabled="state?.loading" />
    </div>
  </form>
</template>

<style scoped>
.rt-form { display: flex; flex-direction: column; }
.rt-form-body { flex: 1; min-height: 0; overflow: auto; padding: var(--tblr-card-spacer-y) var(--tblr-card-spacer-x); }
.rt-form-error { padding: 0 var(--tblr-card-spacer-x) var(--t-space-2); }
.rt-form-footer { display: flex; align-items: center; gap: var(--t-space-2); }
.rt-form.expands .rt-form-body { overflow: visible; }
/* On the canvas, the builder's surface fills the body. */
.rt-form-body.design { display: flex; flex-direction: column; }
</style>
