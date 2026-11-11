<script setup lang="ts">
// The page's variables in the inspector (the page selected): values kept while the page is open,
// set by event handlers (Set variable) and read by expressions. Each has a name, a type and a
// starting value; one that handlers set can't be deleted. With `inputs` (the Module Builder), the
// module's inputs instead: variables the page sets on each Module component, each with its
// default and whether it's required.
import { computed, ref } from 'vue'
import type { JsonValue, PageVariable } from '../../api'
import { useBuilder } from './builder'

const props = defineProps<{ disabled?: boolean; inputs?: boolean }>()
const builder = useBuilder()
const variables = computed(() => (builder.page.value.variables ?? []).filter(v => !!v.input === !!props.inputs))
const typeItems = computed(() => builder.catalog.variableTypes.map(t => ({ label: { text: 'Text', number: 'Number', boolean: 'Yes/no', list: 'List', object: 'Object' }[t] ?? t, value: t })))
const refused = ref<{ id: string; count: number } | null>(null)

// Names, applied when they're valid.
const names = ref<Record<string, string>>({})
const nameOf = (v: PageVariable) => names.value[v.id] ?? v.name
const problemOf = (v: PageVariable) => (nameOf(v) === v.name ? null : builder.nameProblem(nameOf(v).trim(), v.id))
function applyName(v: PageVariable) {
  if (!problemOf(v) && nameOf(v).trim() !== v.name) builder.renameVariable(v.id, nameOf(v).trim())
  delete names.value[v.id]
}

// Lists and objects are edited as JSON, applied when it reads.
const drafts = ref<Record<string, string>>({})
const jsonOf = (v: PageVariable) => drafts.value[v.id] ?? JSON.stringify(v.default ?? (v.type === 'list' ? [] : {}))
const jsonProblem = (v: PageVariable) => {
  try {
    const parsed = JSON.parse(jsonOf(v)) as JsonValue
    return v.type === 'list' ? (Array.isArray(parsed) ? null : 'A list, as [ … ].') : parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? null : 'An object, as { … }.'
  } catch {
    return 'This isn\'t JSON.'
  }
}
function applyJson(v: PageVariable) {
  if (jsonProblem(v)) return
  builder.setVariable(v.id, { default: JSON.parse(jsonOf(v)) as JsonValue })
  delete drafts.value[v.id]
}
function remove(v: PageVariable) {
  const count = builder.removeVariable(v.id)
  refused.value = count ? { id: v.id, count } : null
}
</script>

<template>
  <div class="vstack gap-2">
    <p v-if="inputs" class="small text-secondary mb-0">What a page gives the module, on each Module component. Read by name, as variables are; their defaults until the page sets them.</p>
    <p v-else class="small text-secondary mb-0">Values kept while the {{ builder.kind.value === 'module' ? 'module' : 'page' }} is open. Event handlers set them (Set variable); expressions read them.</p>
    <div v-for="v in variables" :key="v.id" class="variable">
      <div class="d-flex gap-1 align-items-start">
        <TInput :model-value="nameOf(v)" size="sm" class="font-monospace flex-fill" :invalid="!!problemOf(v)" :disabled="props.disabled" aria-label="Variable name"
          @update:model-value="x => (names[v.id] = String(x ?? ''))" @keydown.enter="applyName(v)" @blur="applyName(v)" />
        <TSelect :model-value="v.type" :items="typeItems" size="sm" class="variable-type" :disabled="props.disabled" aria-label="Type"
          @update:model-value="t => t && builder.setVariable(v.id, { type: t })" />
        <TButton size="sm" variant="ghost" color="neutral" icon="trash" square :aria-label="`Delete ${v.name}`" :disabled="props.disabled" @click="remove(v)" />
      </div>
      <div v-if="problemOf(v)" class="small text-danger">{{ problemOf(v) }}</div>
      <div v-if="refused?.id === v.id" class="small text-danger">
        {{ refused.count === 1 ? 'A handler sets' : `${refused.count} handlers set` }} it. Remove {{ refused.count === 1 ? 'it' : 'them' }} first.
      </div>
      <TSwitch v-if="inputs" :model-value="v.required === true" label="Required" :disabled="props.disabled" class="mb-0"
        @update:model-value="x => builder.setVariable(v.id, { required: !!x })" />
      <TSwitch v-if="v.type === 'boolean'" :model-value="v.default === true" :label="inputs ? 'On by default' : 'Starts on'" :disabled="props.disabled"
        @update:model-value="x => builder.setVariable(v.id, { default: !!x })" />
      <TInputNumber v-else-if="v.type === 'number'" :model-value="typeof v.default === 'number' ? v.default : null" size="sm" :disabled="props.disabled"
        aria-label="Starting value" placeholder="Starting value" @update:model-value="x => builder.setVariable(v.id, { default: x ?? 0 }, `${v.id}.default`)" />
      <template v-else-if="v.type === 'list' || v.type === 'object'">
        <TTextarea :model-value="jsonOf(v)" :rows="2" class="font-monospace small" :invalid="!!jsonProblem(v)" :disabled="props.disabled" aria-label="Starting value"
          @update:model-value="x => (drafts[v.id] = String(x ?? ''))" @blur="applyJson(v)" />
        <div v-if="jsonProblem(v)" class="small text-danger">{{ jsonProblem(v) }}</div>
      </template>
      <TInput v-else :model-value="typeof v.default === 'string' ? v.default : ''" size="sm" placeholder="Starting value (empty)" :disabled="props.disabled"
        aria-label="Starting value" @update:model-value="x => builder.setVariable(v.id, { default: String(x ?? '') }, `${v.id}.default`)" />
    </div>
    <TButton size="sm" variant="outline" color="neutral" icon="plus" :label="inputs ? 'Add an input' : 'Add a variable'" :disabled="props.disabled" @click="builder.addVariable(inputs)" />
  </div>
</template>

<style scoped>
.variable { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.variable-type { width: 6.5rem; flex: none; }
</style>
