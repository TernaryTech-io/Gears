<script setup lang="ts">
// Where a link goes (the Link property kind), in the inspector: nowhere (its click handlers only),
// a page of the app (chosen from the project's, with a field for each value its address takes), or
// a URL (https, or a path on the app); here or in a new tab. The URL and the address values take
// expressions.
import { computed } from 'vue'
import type { JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import ExpressionInput from './ExpressionInput.vue'

interface Target { to: 'none' | 'page' | 'url'; page?: string | null; values?: Record<string, string> | null; url?: string | null; newTab?: boolean }

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent | null; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()

const target = computed<Target>(() => {
  const v = props.value
  return v && typeof v === 'object' && !Array.isArray(v) && ['none', 'page', 'url'].includes(String(v.to)) ? v as unknown as Target : { to: 'none' }
})
function set(next: Target) {
  const out: Record<string, JsonValue> = { to: next.to }
  if (next.to === 'page' && next.page) out.page = next.page
  if (next.to === 'page' && next.values && Object.keys(next.values).length) out.values = next.values
  if (next.to === 'url') out.url = next.url ?? ''
  if (next.to !== 'none' && next.newTab) out.newTab = true
  emit('change', out)
}
const kinds = [{ label: 'Nowhere', value: 'none' }, { label: 'A page', value: 'page' }, { label: 'A URL', value: 'url' }]
function choose(to: string | number | undefined) {
  if (to === target.value.to) return
  set({ to: to as Target['to'], url: to === 'url' ? 'https://' : null, newTab: target.value.newTab })
}

const pageItems = computed(() => {
  const names = new Set([builder.page.value.name, ...builder.otherPages.value.map(p => p.name)].filter(Boolean))
  return [...names].sort((a, b) => a.localeCompare(b)).map(n => ({ label: n, value: n }))
})
const targetPage = computed(() => {
  const name = (target.value.page ?? '').toLowerCase()
  if (!name) return null
  return name === builder.page.value.name.toLowerCase() ? builder.page.value : builder.otherPages.value.find(p => p.name.toLowerCase() === name) ?? null
})
const values = computed(() => target.value.values ?? {})
function setValue(name: string, value: string) {
  const next = { ...values.value }
  if (value) next[name] = value
  else delete next[name]
  set({ ...target.value, values: next })
}
const extra = computed(() => Object.keys(values.value).filter(k => !(targetPage.value?.params ?? []).some(p => p.name.toLowerCase() === k.toLowerCase())))
const typeHint: Record<string, string> = { text: 'Text', number: 'A number', boolean: 'true or false', date: 'A date, YYYY-MM-DD' }
const urlProblem = computed(() => {
  const url = target.value.url ?? ''
  return url && !url.includes('{{') && !(/^https:\/\//i.test(url) || (url.startsWith('/') && !url.startsWith('//'))) ? 'It must start with https://, or be a path on the app (/…).' : null
})
</script>

<template>
  <div class="vstack gap-2">
    <label class="property-label">{{ definition.label }}</label>
    <TTabs :model-value="target.to" :items="kinds" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }" @update:model-value="choose" />
    <template v-if="target.to === 'page'">
      <TSelect :model-value="target.page ?? null" :items="pageItems" size="sm" placeholder="Choose a page" :disabled="disabled" aria-label="Page"
        @update:model-value="v => set({ ...target, page: v == null ? null : String(v), values: null })" />
      <TFormField v-for="p in targetPage?.params ?? []" :key="p.name" :label="`?${p.name}=`" class="mb-0"
        :description="`${typeHint[p.type] ?? p.type}${p.default ? `; ${p.default} when left empty` : ''}`">
        <ExpressionInput :model-value="values[p.name] ?? ''" :from="component" :disabled="disabled" :aria-label="p.name" @update:model-value="v => setValue(p.name, v)" />
      </TFormField>
      <div v-for="name in extra" :key="name" class="small text-danger">
        {{ targetPage?.name ?? 'The page' }}'s address takes no value {{ name }}.
        <TButton size="sm" variant="link" label="Remove it" :disabled="disabled" @click="setValue(name, '')" />
      </div>
    </template>
    <TFormField v-else-if="target.to === 'url'" :error="urlProblem ?? undefined" class="mb-0">
      <ExpressionInput :model-value="target.url ?? ''" :from="component" placeholder="https://… or /apps/…" :disabled="disabled" aria-label="URL"
        @update:model-value="(v: string) => set({ ...target, url: v })" />
    </TFormField>
    <div v-else class="small text-secondary">It runs its click handlers only.</div>
    <TSwitch v-if="target.to !== 'none'" :model-value="!!target.newTab" label="In a new tab" :disabled="disabled" class="mb-0"
      @update:model-value="v => set({ ...target, newTab: !!v })" />
  </div>
</template>

<style scoped>
.property-label { font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
</style>
