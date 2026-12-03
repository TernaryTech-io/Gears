<script setup lang="ts">
// A model's access per User Group (File-Storage-Plan S6a step 4), from the Model Builder: which
// groups may Create, Read, Update and Delete its records (.gears/model-access.json). A model with
// no groups works by roles alone; with groups, anyone below Builder needs a group granting each
// operation, and their role must still allow it. Groups match by name in each environment, so the
// list offers every environment's. It saves on its own, without a build, like the API Builder.
import { computed, ref, watch } from 'vue'
import type { SelectItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type ModelAccessFile, type ModelGrant } from '../api'

const props = defineProps<{ projectId: string; model: string; canEdit: boolean }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [limited: boolean] }>()

type Row = ModelGrant & { group: string }
const operations = [
  { key: 'create', label: 'Create' }, { key: 'read', label: 'Read' }, { key: 'update', label: 'Update' }, { key: 'delete', label: 'Delete' }
] as const

const file = ref<ModelAccessFile>({ models: {} })
const known = ref<string[]>([])
const groupNames = ref<string[]>([])
const rows = ref<Row[]>([])
const adding = ref<string | undefined>()
const loading = ref(false)
const saving = ref(false)
const error = ref('')

const saved = computed(() => known.value.includes(props.model))
const groupItems = computed<SelectItem<string>[]>(() => groupNames.value
  .filter(n => !rows.value.some(r => r.group.toLowerCase() === n.toLowerCase()))
  .map(n => ({ label: n, value: n })))
const unknown = (group: string) => !groupNames.value.some(n => n.toLowerCase() === group.toLowerCase())

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [state, environments] = await Promise.all([api.modelAccess(props.projectId), api.environments(props.projectId)])
    const lists = await Promise.all(environments.map(e => api.groups(props.projectId, e.slug).catch(() => [])))
    const names = new Map<string, string>()
    for (const group of lists.flat()) if (!names.has(group.name.toLowerCase())) names.set(group.name.toLowerCase(), group.name)
    groupNames.value = [...names.values()].sort((a, b) => a.localeCompare(b))
    file.value = state.access
    known.value = state.models
    rows.value = Object.entries(state.access.models[props.model] ?? {}).map(([group, grant]) => ({ group, ...grant }))
  } catch (e) {
    error.value = errorText(e, "The model's access could not be loaded.")
  } finally {
    loading.value = false
  }
}
watch(open, o => { if (o) load() }, { immediate: true })

function add(group: string | undefined) {
  if (!group) return
  rows.value.push({ group, create: false, read: true, update: false, delete: false })
  adding.value = undefined
}

async function save() {
  saving.value = true
  error.value = ''
  try {
    const grants: Record<string, ModelGrant> = {}
    for (const r of rows.value) if (r.create || r.read || r.update || r.delete) grants[r.group] = { create: r.create, read: r.read, update: r.update, delete: r.delete }
    const models = { ...file.value.models }
    if (Object.keys(grants).length) models[props.model] = grants
    else delete models[props.model]
    const state = await api.saveModelAccess(props.projectId, { models })
    file.value = state.access
    emit('saved', !!state.access.models[props.model])
    open.value = false
  } catch (e) {
    error.value = errorText(e, "The model's access could not be saved.")
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="`Who can use ${model}`" size="lg">
    <div class="vstack gap-3">
      <p class="small text-secondary mb-0">
        With no groups here, roles alone decide. With groups, anyone below Builder needs a group that grants what they do, and their role must
        still allow it: a Viewer never writes. Builders, Owners and service keys aren't limited. Each environment uses its own groups, by name.
      </p>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TAlert v-if="!loading && !saved" color="info" title="Save the model first." description="Access is given to models that are saved." class="mb-0" />
      <TSkeleton v-if="loading" :lines="3" />
      <template v-else-if="saved">
        <div v-if="rows.length" class="vstack gap-2">
          <div v-for="(row, i) in rows" :key="row.group" class="d-flex flex-wrap align-items-center gap-3 border rounded p-2">
            <div class="fw-medium flex-fill">
              {{ row.group }}
              <div v-if="unknown(row.group)" class="small text-warning">No environment has this group.</div>
            </div>
            <TCheckbox v-for="op in operations" :key="op.key" v-model="row[op.key]" :disabled="!canEdit" :label="op.label" class="mb-0" />
            <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" icon="x" :aria-label="`Remove ${row.group}`" @click="rows.splice(i, 1)" />
          </div>
        </div>
        <p v-else class="small mb-0">Open to every role: no group limits it.</p>
        <TSelectMenu v-if="canEdit" :model-value="adding" :items="groupItems" placeholder="Add a group…" search-placeholder="Search groups…"
          :disabled="!groupItems.length" aria-label="Add a group" @update:model-value="v => add(v as string | undefined)" />
        <p v-if="canEdit && !groupNames.length" class="small text-secondary mb-0">There are no groups yet. An Owner makes them on the Members page.</p>
      </template>
    </div>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="open = false" />
      <TButton v-if="canEdit && saved" color="primary" label="Save" :loading="saving" @click="save" />
    </template>
  </TModal>
</template>
