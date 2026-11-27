<script lang="ts">
import { api } from '../../api'

export interface Choice { label: string; value: string; description?: string }
// Read for every picker in the inspector at once, and again after a minute (a storage or file type added since).
const cache = new Map<string, { at: number; choices: Promise<Choice[]> }>()
function load(projectId: string, picker: string): Promise<Choice[]> {
  const key = `${projectId}|${picker === 'storage' ? 'storage' : 'fileType'}`
  const kept = cache.get(key)
  let found = kept && kept.at > Date.now() - 60_000 ? kept.choices : undefined
  if (!found) {
    found = picker === 'storage'
      ? api.storages(projectId, 'development').then(list => list.storages.map(s => ({
          label: s.storage.name, value: s.storage.name, description: [s.kind?.name ?? s.storage.kind, s.storage.readOnly ? 'read-only' : null].filter(Boolean).join(' · ')
        })))
      : api.model(projectId).then(m => m.document.models.filter(x => x.fileType).map(x => ({
          label: x.name, value: x.name, description: x.fileCategory ?? undefined
        })))
    found.catch(() => cache.delete(key))
    cache.set(key, { at: Date.now(), choices: found })
  }
  return found
}
</script>

<script setup lang="ts">
// A text property picked from the project's own things (PropertyPickers in ComponentCatalog.cs):
// a storage (empty for App files), a file type, or several file types. The value stays the text it
// was: a name, or names separated by commas, so pages saved before keep working. A name that's no
// longer in the project is kept and marked.
import { computed, ref, watch } from 'vue'
import type { JsonValue, PropertyDefinition } from '../../api'
import { usePageData } from './pageData'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue | undefined] }>()
const data = usePageData()

const choices = ref<Choice[]>([])
const error = ref('')
watch(() => [data?.projectId, props.definition.picker] as const, async ([projectId, picker]) => {
  if (!projectId || !picker) return
  try {
    choices.value = await load(projectId, picker)
    error.value = ''
  } catch {
    error.value = picker === 'storage' ? 'The storages couldn\'t be read.' : 'The file types couldn\'t be read.'
  }
}, { immediate: true })

const text = computed(() => typeof props.value === 'string' ? props.value.trim() : '')
const many = computed(() => props.definition.picker === 'fileTypes')
const chosen = computed(() => many.value ? text.value.split(',').map(s => s.trim()).filter(Boolean) : text.value)
const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()
const items = computed(() => {
  const named = (many.value ? chosen.value as string[] : text.value ? [text.value] : [])
    .filter(n => !choices.value.some(c => same(c.value, n)))
    .map(n => ({ label: `${n} (not in the project)`, value: n }))
  const own = choices.value.map(c => ({ ...c, value: (many.value ? (chosen.value as string[]) : [text.value]).find(n => same(n, c.value)) ?? c.value }))
  return props.definition.picker === 'storage' ? [{ label: 'App files', value: '', description: 'The Project Database\'s own' }, ...own, ...named] : [...own, ...named]
})
const placeholder = computed(() => props.definition.picker === 'storage' ? 'App files' : many.value ? 'Every one the person may add' : 'Choose one')

function change(v: string | string[] | null | undefined) {
  if (many.value) {
    const list = Array.isArray(v) ? v : v ? [v] : []
    emit('change', list.length ? list.join(', ') : undefined)
  } else emit('change', typeof v === 'string' && v ? v : undefined)
}
</script>

<template>
  <div class="vstack gap-1">
    <label class="property-label">{{ definition.label }}</label>
    <TSelectMenu :model-value="chosen" :items="items" :multiple="many" size="sm" :placeholder="placeholder" :disabled="disabled"
      :aria-label="definition.label" @update:model-value="change" />
    <div v-if="error" class="small text-danger">{{ error }}</div>
    <div v-else-if="definition.help" class="small text-secondary">{{ definition.help }}</div>
  </div>
</template>

<style scoped>
.property-label { font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
</style>
