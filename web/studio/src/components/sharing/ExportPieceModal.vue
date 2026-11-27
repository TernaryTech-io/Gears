<script setup lang="ts">
// Export a piece of a project (Project-Export-Plan step 5): the items chosen where they're built
// (a model, a page, a workflow), and what they use, found all the way down and each ticked, to
// untick. Download saves the piece as one file (its needs named in it), to import elsewhere.
import { computed, ref, watch } from 'vue'
import { api, errorText, type ExportDependency, type ItemRef } from '../../api'
import { kindName } from './sharing'

const props = defineProps<{ projectId: string; items: ItemRef[]; name?: string | null }>()
const open = defineModel<boolean>('open', { default: false })

const dependencies = ref<ExportDependency[]>([])
const ticked = ref(new Set<string>())
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const fileName = ref('')
const key = (i: { kind: string; name: string }) => `${i.kind}:${i.name}`

watch(open, async value => {
  if (!value) return
  error.value = ''
  dependencies.value = []
  fileName.value = props.name ?? props.items[0]?.name ?? ''
  loading.value = true
  try {
    dependencies.value = await api.exportDependencies(props.projectId, props.items)
    ticked.value = new Set(dependencies.value.map(key))
  } catch (e) {
    error.value = errorText(e, 'What it uses couldn\'t be worked out.')
  } finally {
    loading.value = false
  }
}, { immediate: true })

function toggle(d: ExportDependency, on: boolean) {
  const next = new Set(ticked.value)
  if (on) next.add(key(d))
  else next.delete(key(d))
  ticked.value = next
}
const allTicked = computed(() => dependencies.value.every(d => ticked.value.has(key(d))))
function tickAll(on: boolean) {
  ticked.value = on ? new Set(dependencies.value.map(key)) : new Set()
}

async function download() {
  busy.value = true
  error.value = ''
  try {
    const chosen = [...props.items, ...dependencies.value.filter(d => ticked.value.has(key(d))).map(d => ({ kind: d.kind, name: d.name }))]
    const piece = await api.exportPiece(props.projectId, chosen, fileName.value.trim() || null)
    const blob = new Blob([JSON.stringify(piece, null, 2)], { type: 'application/json' })
    const link = document.createElement('a')
    link.href = URL.createObjectURL(blob)
    link.download = `${(fileName.value.trim() || 'export').replace(/[^\w\- ]+/g, '-')}.gears.json`
    link.click()
    URL.revokeObjectURL(link.href)
    open.value = false
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be exported.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="`Export ${items.map(i => i.name).join(', ')}`"
    description="As one file, to import into another project. Secrets and locations don't go: the file names what it needs.">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <TFormField label="Name" description="The file's name, and the piece's.">
      <TInput v-model="fileName" :maxlength="100" aria-label="The export's name" />
    </TFormField>
    <div class="d-flex align-items-center mb-1">
      <span class="fw-medium small flex-fill">What it uses</span>
      <TCheckbox v-if="dependencies.length > 1" :model-value="allTicked" label="All" @update:model-value="v => tickAll(!!v)" />
    </div>
    <TSkeleton v-if="loading" :lines="3" />
    <p v-else-if="!dependencies.length" class="small text-secondary mb-0">Nothing else: it stands on its own.</p>
    <div v-else class="vstack gap-1 piece-dependencies">
      <TCheckbox v-for="d in dependencies" :key="key(d)" :model-value="ticked.has(key(d))" :label="`${kindName(d.kind, 1)} ${d.name}`"
        :description="`Used by ${d.usedBy}`" @update:model-value="v => toggle(d, !!v)" />
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" label="Cancel" @click="close" />
      <TButton icon="download" label="Download" :loading="busy" :disabled="loading" @click="download" />
    </template>
  </TModal>
</template>

<style scoped>
.piece-dependencies { max-height: 22rem; overflow: auto; }
</style>
