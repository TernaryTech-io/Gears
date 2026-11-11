<script setup lang="ts">
// A Module component's module and inputs, in the inspector: the module (chosen from the project's,
// which sizes it), and a value for each of its inputs, fixed or an expression read where the
// component is ({{ ordersTable.selectedRow.CustomerId }}). Left empty, an input has its default; a
// required one must be given. Values for inputs the module no longer has are marked, to remove.
import { computed } from 'vue'
import type { JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import ExpressionInput from './ExpressionInput.vue'
import { inputsOf } from './modules'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent; disabled?: boolean }>()
const builder = useBuilder()
const module = computed(() => builder.moduleNamed(props.component.props?.module))
const given = computed(() => (props.value && typeof props.value === 'object' && !Array.isArray(props.value) ? props.value as Record<string, JsonValue> : {}))
const moduleItems = computed(() => builder.modules.value.map(m => ({ label: m.name, value: m.name, description: m.description ?? undefined })))
const stale = computed(() => Object.keys(given.value).filter(k => !inputsOf(module.value).some(i => i.name === k)))
const text = (v: JsonValue | undefined) => (v === undefined || v === null ? '' : typeof v === 'string' ? v : JSON.stringify(v))

function choose(name: string | number | null | undefined) {
  const m = builder.moduleNamed(name)
  builder.setProp(props.component.id, 'module', m?.name ?? undefined)
  // Its size follows the module's when it's chosen.
  if (m && props.component.layout) builder.change(() => { props.component.layout = { ...props.component.layout!, w: m.width, h: m.height } })
}
function set(name: string, value: string) {
  const next = { ...given.value }
  if (value === '') delete next[name]
  else next[name] = value
  builder.setProp(props.component.id, 'inputs', next)
}
</script>

<template>
  <div class="vstack gap-2">
    <TFormField label="Module" class="mb-0" :description="module?.description ?? undefined">
      <TSelect :model-value="module?.name ?? null" :items="moduleItems" size="sm" placeholder="Choose a module" :disabled="disabled" aria-label="Module"
        @update:model-value="choose" />
    </TFormField>
    <template v-if="module">
      <label class="property-label">{{ definition.label }}</label>
      <div v-if="!inputsOf(module).length" class="small text-secondary">{{ module.name }} takes no inputs.</div>
      <TFormField v-for="input in inputsOf(module)" :key="input.name" :label="input.name" :required="input.required" class="mb-0"
        :description="`${input.type}${input.default !== undefined && input.default !== '' && input.default !== null ? `; ${JSON.stringify(input.default)} when it's empty` : ''}`">
        <ExpressionInput :model-value="text(given[input.name])" :from="component" :disabled="disabled" :aria-label="input.name" placeholder="Fixed, or {{ … }}"
          @update:model-value="(v: string) => set(input.name, v)" />
      </TFormField>
      <div v-for="name in stale" :key="name" class="small text-danger">
        {{ module.name }} has no input {{ name }}. <TButton size="sm" variant="link" label="Remove it" :disabled="disabled" @click="set(name, '')" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.property-label { font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
</style>
