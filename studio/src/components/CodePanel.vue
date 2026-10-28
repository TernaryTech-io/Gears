<script setup lang="ts">
// The Code tab: the C# the model generates (Models/Generated), read-only. Developers edit it
// through a clone (`gears clone`); the Studio shows what the last save wrote.
import { computed, onMounted, ref } from 'vue'
import { api, errorText } from '../api'
import CodeEditor from './CodeEditor.vue'

const props = defineProps<{ projectId: string }>()

const files = ref<{ path: string; content: string }[] | null>(null)
const selected = ref('')
const error = ref('')
const file = computed(() => files.value?.find(f => f.path === selected.value))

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
  <div class="flex min-h-0 flex-col gap-3">
    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" class="shrink-0" />
    <UCard v-else-if="files && !files.length">
      <UEmpty icon="i-lucide-file-code" title="No code yet" description="Saving the model generates the code." />
    </UCard>
    <div v-else-if="files" class="grid min-h-0 flex-1 gap-4 max-md:grid-cols-1 md:grid-cols-[15rem_minmax(0,1fr)] xl:grid-cols-[16rem_minmax(0,1fr)]">
      <UCard :ui="{ root: 'min-h-0 overflow-auto', body: 'p-2 sm:p-2' }">
        <p class="px-2 pt-1 pb-2 text-xs font-semibold tracking-wider text-dimmed uppercase">Models/Generated</p>
        <button v-for="f in files" :key="f.path" type="button"
          :class="['flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-sm', f.path === selected ? 'bg-primary/10 text-primary' : 'hover:bg-elevated']"
          @click="selected = f.path">
          <UIcon name="i-lucide-file-code" class="size-4 shrink-0" />
          <span class="truncate">{{ f.path }}</span>
        </button>
      </UCard>
      <UCard :ui="{ root: 'flex min-h-0 flex-col', header: 'py-3', body: 'flex min-h-0 flex-1 p-0 sm:p-0' }">
        <template #header>
          <div class="flex items-center justify-between gap-2">
            <h2 class="truncate font-mono text-sm text-highlighted">{{ file?.path }}</h2>
            <span class="text-xs text-muted">Read-only · edit through <code>gears clone</code></span>
          </div>
        </template>
        <CodeEditor :model-value="file?.content ?? ''" language="csharp" read-only label="Generated code"
          class="min-h-96 flex-1 rounded-none border-0" />
      </UCard>
    </div>
  </div>
</template>
