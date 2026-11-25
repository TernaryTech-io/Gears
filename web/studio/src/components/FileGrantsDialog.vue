<script setup lang="ts">
// A File Category's grants in one environment (File-Storage-Plan S6b step 3): what each User
// Group, or a role below Builder (Viewer, Editor), may do with the category's files there. Kept in
// the environment's Project Database. A category with no grants works by roles alone; with grants,
// anyone below Builder needs one (to their role or a group), and their role still caps it. Owners
// give them, as they manage groups.
import { computed, ref, watch } from 'vue'
import type { SelectItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type CategoryGrants, type EnvironmentSlug, type FileGrant, type FilePermissions } from '../api'

const props = defineProps<{ projectId: string; environment: EnvironmentSlug; environmentName: string; entry: CategoryGrants | null; canEdit: boolean }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [grants: CategoryGrants] }>()

const permissions = [
  { key: 'see', label: 'See' }, { key: 'add', label: 'Add' }, { key: 'change', label: 'Change' },
  { key: 'move', label: 'Move' }, { key: 'delete', label: 'Delete' }, { key: 'manageHolds', label: 'Holds' }
] as const

const rows = ref<FileGrant[]>([])
const groupNames = ref<string[]>([])
const adding = ref<string | undefined>()
const saving = ref(false)
const error = ref('')

const none = (): FilePermissions => ({ see: true, add: false, change: false, move: false, delete: false, manageHolds: false })
const has = (kind: FileGrant['kind'], name: string) => rows.value.some(r => r.kind === kind && r.grantee.toLowerCase() === name.toLowerCase())
const addItems = computed<SelectItem<string>[]>(() => [
  ...(['Viewer', 'Editor'] as const).filter(r => !has('Role', r)).map(r => ({ label: `Every ${r}`, value: `Role:${r}`, group: 'Roles' })),
  ...groupNames.value.filter(n => !has('Group', n)).map(n => ({ label: n, value: `Group:${n}`, group: 'Groups' }))
])
const unknown = (row: FileGrant) => row.kind === 'Group' && !groupNames.value.some(n => n.toLowerCase() === row.grantee.toLowerCase())

watch(open, async o => {
  if (!o || !props.entry) return
  error.value = ''
  rows.value = props.entry.grants.map(g => ({ ...g, permissions: { ...g.permissions } }))
  groupNames.value = (await api.groups(props.projectId, props.environment).catch(() => [])).map(g => g.name).sort((a, b) => a.localeCompare(b))
}, { immediate: true })

function add(value: string | undefined) {
  if (!value) return
  const [kind, grantee] = value.split(':', 2) as [FileGrant['kind'], string]
  rows.value.push({ grantee, kind, permissions: none() })
  adding.value = undefined
}

async function save() {
  if (!props.entry) return
  saving.value = true
  error.value = ''
  try {
    const saved = await api.saveFileGrants(props.projectId, props.environment, props.entry.category, rows.value)
    emit('saved', saved)
    open.value = false
  } catch (e) {
    error.value = errorText(e, "The grants couldn't be saved.")
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="entry ? `Who can use ${entry.category} in ${environmentName}` : 'Grants'" size="lg">
    <div v-if="entry" class="vstack gap-3">
      <p class="small text-secondary mb-0">
        With no grants, roles alone decide. With grants, anyone below Builder needs one, to their role or a group, and their role must still allow it:
        a Viewer never adds or changes. Builders, Owners, service keys and automation aren't limited. Each environment has its own grants.
      </p>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TAlert v-if="!entry.known" color="warning" class="mb-0" :title="`${environmentName} has no category ${entry.category}.`"
        description="It was renamed or removed: these grants do nothing here. Give them to its new name, then clear them." />
      <div v-if="rows.length" class="vstack gap-2">
        <div v-for="(row, i) in rows" :key="`${row.kind}:${row.grantee}`" class="d-flex flex-wrap align-items-center gap-3 border rounded p-2">
          <div class="fw-medium flex-fill">
            <TIcon :name="row.kind === 'Role' ? 'user-shield' : 'users-group'" class="text-secondary me-1" />
            {{ row.kind === 'Role' ? `Every ${row.grantee}` : row.grantee }}
            <div v-if="unknown(row)" class="small text-warning">{{ environmentName }} has no group by this name.</div>
          </div>
          <TCheckbox v-for="p in permissions" :key="p.key" v-model="row.permissions[p.key]" :disabled="!canEdit" :label="p.label" class="mb-0" />
          <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" icon="x" :aria-label="`Remove ${row.grantee}`" @click="rows.splice(i, 1)" />
        </div>
      </div>
      <p v-else class="small mb-0">No grants: roles alone decide.</p>
      <TSelectMenu v-if="canEdit && entry.known" :model-value="adding" :items="addItems" placeholder="Give to a group or role…" search-placeholder="Search…"
        :disabled="!addItems.length" aria-label="Give to a group or role" @update:model-value="v => add(v as string | undefined)" />
      <p class="small text-secondary mb-0">Holds are kept now and enforced once Records Management comes.</p>
    </div>
    <template #footer>
      <TButton color="neutral" variant="ghost" :label="canEdit ? 'Cancel' : 'Close'" @click="open = false" />
      <TButton v-if="canEdit" color="primary" label="Save" :loading="saving" @click="save" />
    </template>
  </TModal>
</template>
