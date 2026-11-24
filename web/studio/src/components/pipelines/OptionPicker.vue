<script setup lang="ts">
// A picker for a setting whose values come from an integration (its options source: an S3
// credential's buckets, a SharePoint site's libraries). The values are read from the outside
// system with the node's settings so far (its credential), in Development: on the server for an
// integration that ships with Gears, through Development's running Worker for the project's own.
// The value it has stays listed when the source doesn't give it (or can't be read).
import { computed, ref, watch } from 'vue'
import { api, errorText, type EnvironmentSlug } from '../../api'

const props = defineProps<{
  projectId?: string
  /** The environment whose credentials it reads with; Development when unset (a node's settings). */
  environment?: EnvironmentSlug
  /** The options source's key (`s3.buckets`). */
  source: string
  /** The node's settings so far, which the source reads its credential from. */
  settings: Record<string, unknown>
  modelValue: string
  disabled?: boolean
  label: string
}>()
const emit = defineEmits<{ 'update:modelValue': [value: string] }>()

const items = ref<{ value: string; label: string; description: string | null }[]>([])
const loading = ref(false)
const error = ref('')

async function load() {
  if (!props.projectId) return
  loading.value = true
  error.value = ''
  try {
    items.value = (await api.integrationOptions(props.projectId, props.environment ?? 'development', props.source, props.settings)).items
  } catch (e) {
    items.value = []
    error.value = errorText(e, 'The choices couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
// Read again when the credential (or anything else the source reads) changes.
watch(() => [props.settings?.credential, props.environment], load, { immediate: true })

const choices = computed(() => {
  const listed = items.value.map(i => ({ label: i.label, value: i.value, description: i.description ?? undefined }))
  if (props.modelValue && !listed.some(i => i.value === props.modelValue))
    listed.unshift({ label: props.modelValue, value: props.modelValue, description: error.value ? 'Not checked' : 'Not offered now' })
  return [{ label: loading.value ? 'Reading the choices…' : 'Pick one', value: '' }, ...listed]
})
</script>

<template>
  <div class="vstack gap-1">
    <div class="d-flex gap-1">
      <TSelect class="flex-grow-1" :model-value="modelValue" :items="choices" :disabled="disabled" :aria-label="label"
        @update:model-value="v => emit('update:modelValue', (v as string) ?? '')" />
      <TButton size="sm" variant="ghost" color="neutral" icon="refresh" square :loading="loading" :disabled="disabled"
        :aria-label="`Read ${label}'s choices again`" title="Read the choices again" @click="load" />
    </div>
    <div v-if="error" class="small text-danger">{{ error }}</div>
  </div>
</template>
