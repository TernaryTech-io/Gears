<script setup lang="ts">
// The values the page's address can carry (?ticket=42), in the inspector (the page selected): a
// name, a type and a default for when the address doesn't carry it. They're read as page.params,
// set by Go to (which is checked against them), and the page reports paramsChange.
import { computed } from 'vue'
import type { PageParam } from '../../api'
import { useBuilder } from './builder'

const props = defineProps<{ disabled?: boolean }>()
const builder = useBuilder()
const params = computed(() => builder.page.value.params ?? [])
const typeItems = computed(() => builder.catalog.paramTypes.map(t => ({ label: { text: 'Text', number: 'Number', boolean: 'Yes/no', date: 'Date' }[t] ?? t, value: t })))
const namePattern = /^[A-Za-z_][A-Za-z0-9_-]{0,63}$/

function set(index: number, change: Partial<PageParam>, coalesce?: string) {
  builder.setParams(params.value.map((p, i) => (i === index ? { ...p, ...change } : p)), coalesce)
}
function add() {
  const taken = new Set(params.value.map(p => p.name.toLowerCase()))
  let n = 1
  while (taken.has(`value${n}`)) n++
  builder.setParams([...params.value, { name: `value${n}`, type: 'text', default: null }])
}
function problem(p: PageParam, index: number) {
  if (!namePattern.test(p.name)) return 'A letter or _, then letters, digits, - or _.'
  if (params.value.some((o, i) => i !== index && o.name.toLowerCase() === p.name.toLowerCase())) return `There's already a value named ${p.name}.`
  const d = p.default ?? ''
  if (!d) return null
  if (p.type === 'number' && !Number.isFinite(Number(d))) return 'The default must be a number.'
  if (p.type === 'boolean' && d !== 'true' && d !== 'false') return 'The default must be true or false.'
  if (p.type === 'date' && !/^\d{4}-\d{2}-\d{2}$/.test(d)) return 'The default must be a date, as YYYY-MM-DD.'
  return null
}
const address = computed(() => (params.value.length ? `?${params.value.map(p => `${p.name}=…`).join('&')}` : ''))
</script>

<template>
  <div class="vstack gap-2">
    <p class="small text-secondary mb-0">
      Values the page's address can carry{{ address ? ` (${address})` : '' }}, read as <code>page.params</code> and set by Go to.
    </p>
    <div v-for="(p, i) in params" :key="i" class="param">
      <div class="d-flex gap-1">
        <TInput :model-value="p.name" size="sm" class="font-monospace flex-fill" :invalid="!!problem(p, i) && !namePattern.test(p.name)" :disabled="props.disabled"
          aria-label="Address value name" @update:model-value="x => set(i, { name: String(x ?? '') }, `param${i}.name`)" />
        <TSelect :model-value="p.type" :items="typeItems" size="sm" class="param-type" :disabled="props.disabled" aria-label="Type"
          @update:model-value="t => t && set(i, { type: t, default: null })" />
        <TButton size="sm" variant="ghost" color="neutral" icon="trash" square :aria-label="`Remove ${p.name}`" :disabled="props.disabled"
          @click="builder.setParams(params.filter((_, j) => j !== i))" />
      </div>
      <TInput :model-value="p.default ?? ''" size="sm" :placeholder="p.type === 'date' ? 'Default (YYYY-MM-DD)' : 'Default (none)'" :disabled="props.disabled"
        aria-label="Default" @update:model-value="x => set(i, { default: String(x ?? '') || null }, `param${i}.default`)" />
      <div v-if="problem(p, i)" class="small text-danger">{{ problem(p, i) }}</div>
    </div>
    <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add an address value" :disabled="props.disabled" @click="add" />
  </div>
</template>

<style scoped>
.param { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.param-type { width: 6.5rem; flex: none; }
</style>
