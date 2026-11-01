<script setup lang="ts">
// The Code section: the C# the model generates (Models/Generated), read-only. Developers edit it
// through a clone (`gears clone`); the Studio shows what the last save wrote.
import { computed, onMounted, ref } from 'vue'
import type { PanelListItem } from '@ternarytech-io/gears-ui'
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'
import { api, errorText } from '../api'

const props = defineProps<{ projectId: string }>()

const files = ref<{ path: string; content: string }[] | null>(null)
const selected = ref('')
const error = ref('')
const file = computed(() => files.value?.find(f => f.path === selected.value))
const fileItems = computed<PanelListItem[]>(() => (files.value ?? []).map(f => ({ value: f.path, label: f.path, icon: 'file-code' })))

onMounted(async () => {
  try {
    files.value = await api.code(props.projectId)
    selected.value = files.value[0]?.path ?? ''
  } catch (e) {
    error.value = errorText(e, 'The code could not be loaded.')
  }
})
</script>

<template>
  <TSectionLayout title="Code">
    <template #panel>
      <TPanelList v-model="selected" heading="Models/Generated" :items="fileItems" />
    </template>

    <TAlert v-if="error" color="error" :title="error" class="mb-0 flex-shrink-0" />
    <TCard v-else-if="files && !files.length" class="mb-0">
      <TEmpty icon="file-code" title="No code yet" description="Saving the model generates the code." />
    </TCard>
    <TCard v-else-if="files" flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
      <template #header>
        <h3 class="card-title font-monospace text-truncate">{{ file?.path }}</h3>
      </template>
      <template #actions>
        <span class="small text-secondary">Read-only · edit through <code>gears clone</code></span>
      </template>
      <TCodeEditor :model-value="file?.content ?? ''" language="csharp" read-only label="Generated code" flush class="flex-fill" />
    </TCard>
  </TSectionLayout>
</template>
