<script setup lang="ts">
// A Module component in the app: its module's components on their grid, run by a runtime of their
// own (so the names inside are the module's, and two copies on a page don't clash), with its data
// items read by the module's name. Its inputs are the module's input variables, kept to the values
// this component gives them (fixed, or an expression worked out where the component is; its
// default when it gives none). Its data inputs read as the page's items this component maps them to
// (dataInputs): their state, refreshes and a record made through the module are the page item's; one
// given none reads nothing. The page reads into it through it: customerSummary1.ordersTable.
// With Height Fit content (the default), its place is a least height and it grows with what's
// inside (a form taller than its rows), pushing the page's rows below down; Fixed, it scrolls.
import { computed, onBeforeUnmount, provide, watchEffect } from 'vue'
import { designKey, useDesign } from './design'
import type { JsonValue, PageComponent } from '../../../api'
import { evaluateText, hasExpression } from '../../pages/expressions'
import { asInputType, asPage, inputsOf } from '../../pages/modules'
import { dataScopeKey } from '../../pages/pageData'
import { createPageRuntime, pageRuntimeKey, usePageRuntime, type GivenItem } from './pageRuntime'
import PageStack from './PageStack.vue'

const props = defineProps<{ component: PageComponent; height: string }>()
const parent = usePageRuntime()
const expands = computed(() => parent.prop(props.component, 'height') !== 'fixed')
const name = String(parent.prop(props.component, 'module') ?? '')
const module = (parent.data.modules ?? []).find(m => m.name.toLowerCase() === name.toLowerCase()) ?? null
const page = module ? asPage(module) : null
/** Its components, when its module is here. */
const shown = page?.components ?? null
// On the canvas: drawn by the canvas's host, read-only, reading the module's items as they are.
const design = useDesign()
if (design && page) {
  provide(designKey, { ...design, editable: false })
  provide(dataScopeKey, { items: computed(() => page.data ?? []), page: computed(() => null) })
}
// Its data inputs: the page's items this component maps them to.
const mapped = (() => {
  const v = props.component.props?.dataInputs
  return v && typeof v === 'object' && !Array.isArray(v) ? v as Record<string, JsonValue> : {}
})()
const given: Record<string, GivenItem> = {}
for (const input of design ? [] : (page?.data ?? []).filter(i => i.input)) {
  const named = mapped[input.name]
  const item = typeof named === 'string' ? parent.give?.(named, input) : null
  if (item) given[input.name] = item
}
const child = page && !design
  ? createPageRuntime(page, parent.catalog, {
    ...parent.data, query: () => ({}), refreshModel: model => parent.refreshModel(model), module: page.name,
    given, placement: { page: parent.page.name, component: props.component.name }
  })
  : null

if (child && page) {
  provide(pageRuntimeKey, child)
  provide(dataScopeKey, {
    items: computed(() => page.data ?? []), page: computed(() => page.name), module: computed(() => page.name),
    placement: computed(() => ({ page: parent.page.name, component: props.component.name })),
    version: id => { const item = (page.data ?? []).find(i => i.id === id); return item ? child.versionOf(item) : child.versions[id] ?? 0 }, reading: child.reading, transform: (owner, result) => child.transform(owner, result),
    itemValues: child.itemValues
  })
  parent.registerModule(props.component, child)
  onBeforeUnmount(() => {
    parent.registerModule(props.component, null)
    child.dispose()
  })

  // Its inputs follow what this component gives them.
  const given = computed(() => {
    const v = props.component.props?.inputs
    return v && typeof v === 'object' && !Array.isArray(v) ? v as Record<string, JsonValue> : {}
  })
  watchEffect(() => {
    for (const input of inputsOf(module)) {
      const raw = given.value[input.name]
      let value: unknown = input.default ?? null
      if (typeof raw === 'string' && hasExpression(raw)) {
        try {
          value = evaluateText(raw, parent.names(props.component))
        } catch (e) {
          console.warn(`Page ${parent.page.name}: ${props.component.name}'s input ${input.name}: ${e instanceof Error ? e.message : 'its expression failed'}.`)
        }
      } else if (raw !== undefined && raw !== null && (raw as unknown) !== '') value = raw
      child.variables[input.name] = asInputType(input.type, value)
    }
  })
}
</script>

<template>
  <div v-if="shown" :class="['rt-module', { expands }]" :style="expands ? { minHeight: height } : { height }">
    <PageStack :list="shown" :stack-style="{ flexDirection: 'column' }" :row="false" />
  </div>
  <div v-else class="rt-module-missing small text-secondary" :style="{ height }">There's no module named {{ name || '(none)' }} here.</div>
</template>

<style scoped>
.rt-module { min-height: 0; overflow-x: hidden; overflow-y: auto; }
.rt-module.expands { overflow: visible; }
.rt-module-missing { display: grid; place-items: center; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
</style>
