<script setup lang="ts">
// A Module component in the app: its module's components on their grid, run by a runtime of their
// own (so the names inside are the module's, and two copies on a page don't clash), with its data
// items read by the module's name. Its inputs are the module's input variables, kept to the values
// this component gives them (fixed, or an expression worked out where the component is; its
// default when it gives none). The page reads into it through it: customerSummary1.ordersTable.
// With Height Fit content (the default), its place is a least height and it grows with what's
// inside (a form taller than its rows), pushing the page's rows below down; Fixed, it scrolls.
import { computed, onBeforeUnmount, provide, watchEffect } from 'vue'
import { designKey, useDesign } from './design'
import type { JsonValue, PageComponent } from '../../../api'
import { evaluateText, hasExpression } from '../../pages/expressions'
import { asInputType, asPage, inputsOf } from '../../pages/modules'
import { dataScopeKey, visibleItems } from '../../pages/pageData'
import { createPageRuntime, pageRuntimeKey, usePageRuntime } from './pageRuntime'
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
  provide(dataScopeKey, { visible: computed(() => visibleItems(page)), pageItems: computed(() => page.data ?? []), page: computed(() => null) })
}
const child = page && !design ? createPageRuntime(page, parent.catalog, { ...parent.data, query: () => ({}), refreshModel: model => parent.refreshModel(model), module: page.name,
  // The page's record reaches its modules ({{ page.record }}).
  pageRecord: () => parent.pageRecord() }) : null

if (child && page) {
  provide(pageRuntimeKey, child)
  provide(dataScopeKey, {
    visible: computed(() => visibleItems(page)), pageItems: computed(() => page.data ?? []), page: computed(() => page.name), module: computed(() => page.name),
    version: id => child.versions[id] ?? 0, reading: child.reading, transform: (item, result) => child.transform(item, result)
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
          value = evaluateText(raw, n => parent.readName(n, props.component))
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
