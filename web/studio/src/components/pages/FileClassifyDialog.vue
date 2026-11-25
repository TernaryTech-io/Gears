<script setup lang="ts">
// Classifying at upload (File-Storage-Plan S6b step 5, decision 6): a file component set to Ask
// opens this before it uploads. The person picks a file type (from those the component offers
// and they may add to) and fills in its fields; the files dropped together all get that answer
// (decision 11). Required fields (not nullable, with no default) must be filled first.
import { computed, ref, watch } from 'vue'
import type { AddableFileType, FileAnswer, PropertyModel } from '../../api'
import { fieldDefaults } from '../../files'

const props = defineProps<{ types: AddableFileType[]; files: number }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ answer: [answer: FileAnswer | null] }>()

const type = ref<string | undefined>()
const values = ref<Record<string, unknown>>({})
const tried = ref(false)

watch(open, o => {
  if (!o) return
  tried.value = false
  type.value = props.types.length === 1 ? props.types[0]!.name : undefined
}, { immediate: true })
const chosen = computed(() => props.types.find(t => t.name === type.value) ?? null)
watch(chosen, t => { values.value = t ? fieldDefaults(t.properties) : {} }, { immediate: true })

const items = computed(() => props.types.map(t => ({ label: t.name, value: t.name, description: t.category ?? undefined, icon: 'file-description' })))
const kindOf = (p: PropertyModel) => p.type === 'Bool' ? 'bool'
  : ['Int', 'Long', 'Decimal', 'Double'].includes(p.type) ? 'number'
    : p.type === 'Date' ? 'date' : p.type === 'DateTime' ? 'datetime' : p.type === 'Time' ? 'time' : 'text'
const local = (value: unknown) => typeof value === 'string' && value ? value.slice(0, 16) : ''
const required = (p: PropertyModel) => !p.nullable && p.type !== 'Bool' && !p.default
const missing = computed(() => (chosen.value?.properties ?? []).filter(p => required(p) && (values.value[p.name] === undefined || values.value[p.name] === null || values.value[p.name] === '')))

function finish() {
  tried.value = true
  if (!chosen.value || missing.value.length) return
  emit('answer', { type: chosen.value.name, values: { ...values.value } })
  open.value = false
}
function cancel() {
  emit('answer', null)
  open.value = false
}
</script>

<template>
  <TModal v-model:open="open" :title="files === 1 ? 'What is this file?' : `What are these ${files} files?`" :dismissible="false">
    <div class="vstack gap-3">
      <TAlert v-if="!types.length" color="warning" class="mb-0" title="There's no file type you may add here."
        description="Ask an Owner for a grant to add files in a category, or a Builder to offer other file types." />
      <TFormField v-else label="File type" :error="tried && !chosen ? 'Choose what the files are.' : undefined"
        :description="files > 1 ? 'Each of the files gets this type and these fields.' : undefined">
        <TSelect v-model="type" :items="items" placeholder="Choose a file type" aria-label="File type" />
      </TFormField>
      <template v-if="chosen">
        <p v-if="chosen.description" class="small text-secondary mb-0">{{ chosen.description }}</p>
        <TFormField v-for="f in chosen.properties" :key="f.name" :label="f.label || f.name" :required="required(f)"
          :error="tried && missing.includes(f) ? 'Fill this in.' : undefined" :description="f.form?.help ?? undefined">
          <TSwitch v-if="kindOf(f) === 'bool'" :model-value="!!values[f.name]" @update:model-value="v => values[f.name] = v" />
          <TInputNumber v-else-if="kindOf(f) === 'number'" :model-value="typeof values[f.name] === 'number' ? values[f.name] as number : null"
            @update:model-value="v => values[f.name] = v ?? null" />
          <TInput v-else-if="kindOf(f) === 'date'" type="date" :model-value="typeof values[f.name] === 'string' ? (values[f.name] as string).slice(0, 10) : ''"
            @update:model-value="v => values[f.name] = v || null" />
          <TInput v-else-if="kindOf(f) === 'datetime'" type="datetime-local" :model-value="local(values[f.name])"
            @update:model-value="v => values[f.name] = v ? new Date(String(v)).toISOString() : null" />
          <TInput v-else-if="kindOf(f) === 'time'" type="time" :model-value="typeof values[f.name] === 'string' ? values[f.name] as string : ''"
            @update:model-value="v => values[f.name] = v || null" />
          <TInput v-else :model-value="values[f.name] == null ? '' : String(values[f.name])" @update:model-value="v => values[f.name] = v" />
        </TFormField>
      </template>
    </div>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="cancel" />
      <TButton v-if="types.length" icon="upload" :label="files === 1 ? 'Upload' : `Upload ${files}`" @click="finish" />
    </template>
  </TModal>
</template>
