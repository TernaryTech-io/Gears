<script setup lang="ts">
// An identity provider's group mappings (Authentication plan, AU4): a group in the provider's
// groups claim gives instance admin, a role on a project, or a User Group in one of a project's
// environments. At each sign-in the provider keeps what it gave in step with the person's groups;
// what's given by hand is never touched.
import { computed, onMounted, ref, watch } from 'vue'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentInfo, type GroupMapping, type GroupMappingTarget, type GroupView, type Project, type ProjectRole } from '../api'

const props = defineProps<{ providerId: string; groupsClaim: string }>()
const emit = defineEmits<{ changed: [count: number] }>()

const mappings = ref<GroupMapping[]>([])
const projects = ref<Project[]>([])
const environments = ref<EnvironmentInfo[]>([])
const userGroups = ref<GroupView[]>([])
const error = ref('')
const busy = ref(false)
const form = ref<{ group: string; target: GroupMappingTarget; projectId: string; role: ProjectRole; environment: string; userGroupId: string }>(
  { group: '', target: 'ProjectRole', projectId: '', role: 'Viewer', environment: '', userGroupId: '' })

const columns: TableColumn<GroupMapping>[] = [
  { key: 'group', label: 'Group' },
  { key: 'gives', label: 'Gives' },
  { key: 'actions', label: '', align: 'end' }
]
const targetItems = [
  { value: 'ProjectRole', label: 'A role on a project' },
  { value: 'UserGroup', label: 'A User Group' },
  { value: 'Admin', label: 'Instance admin' }
]
const roleItems = (['Viewer', 'Editor', 'Builder', 'Developer', 'Owner'] as ProjectRole[]).map(r => ({ value: r, label: r }))
const projectItems = computed(() => projects.value.map(p => ({ value: p.id, label: p.name })))
const environmentItems = computed(() => environments.value.map(e => ({ value: e.slug, label: e.name })))
const userGroupItems = computed(() => userGroups.value.map(g => ({ value: g.id, label: g.name })))

onMounted(async () => {
  try {
    const [list, all] = await Promise.all([api.groupMappings(props.providerId), api.projects()])
    mappings.value = list
    projects.value = all
  } catch (e) {
    error.value = errorText(e, 'The mappings couldn\'t be read.')
  }
})

// A User Group's environments come from its project.
watch(() => [form.value.projectId, form.value.target] as const, async ([id, target]) => {
  environments.value = []
  userGroups.value = []
  form.value.environment = ''
  form.value.userGroupId = ''
  if (!id || target !== 'UserGroup') return
  environments.value = await api.environments(id).catch(() => [])
  form.value.environment = environments.value.find(e => e.isDefault)?.slug ?? environments.value[0]?.slug ?? ''
})
watch(() => form.value.environment, async env => {
  userGroups.value = []
  form.value.userGroupId = ''
  if (form.value.projectId && env) userGroups.value = await api.groups(form.value.projectId, env).catch(() => [])
})

const ready = computed(() => form.value.group.trim() !== '' && (
  form.value.target === 'Admin' || (form.value.target === 'ProjectRole' && !!form.value.projectId) || (form.value.target === 'UserGroup' && !!form.value.userGroupId)))

async function add() {
  busy.value = true
  error.value = ''
  try {
    const f = form.value
    mappings.value = await api.addGroupMapping(props.providerId, {
      group: f.group.trim(), target: f.target,
      projectId: f.target === 'ProjectRole' ? f.projectId : null,
      role: f.target === 'ProjectRole' ? f.role : null,
      userGroupId: f.target === 'UserGroup' ? f.userGroupId : null
    })
    form.value.group = ''
    emit('changed', mappings.value.length)
  } catch (e) {
    error.value = errorText(e, 'The mapping couldn\'t be added.')
  } finally {
    busy.value = false
  }
}

async function remove(m: GroupMapping) {
  error.value = ''
  try {
    mappings.value = await api.deleteGroupMapping(props.providerId, m.id)
    emit('changed', mappings.value.length)
  } catch (e) {
    error.value = errorText(e, 'The mapping couldn\'t be removed.')
  }
}

function gives(m: GroupMapping): string {
  if (m.target === 'Admin') return 'Instance admin'
  if (m.target === 'ProjectRole') return `${m.role} on ${m.projectName ?? 'a removed project'}`
  return `${m.userGroupName ?? 'A removed User Group'} in ${m.projectName ?? 'a removed project'} › ${m.environment ?? '?'}`
}
</script>

<template>
  <div class="vstack gap-3">
    <div>
      <h4 class="mb-1">Group mappings</h4>
      <p class="text-secondary small mb-0">
        A group in the <code>{{ groupsClaim }}</code> claim gives what's mapped to it, and the provider takes it away at the next sign-in once
        the person's out of the group. Use group ids where the provider has them; names are matched exactly, case and all. Roles and groups
        given by hand stay as they are.
      </p>
    </div>
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <TTable :rows="mappings" :columns="columns" empty="No mappings: the provider gives no access by itself.">
      <template #group-cell="{ row }"><span class="font-monospace">{{ row.group }}</span></template>
      <template #gives-cell="{ row }">{{ gives(row) }}</template>
      <template #actions-cell="{ row }">
        <TButton size="sm" color="error" variant="ghost" icon="trash" label="Remove" :aria-label="`Remove the mapping of ${row.group}`" @click="remove(row)" />
      </template>
    </TTable>
    <form class="d-flex flex-wrap align-items-end gap-2" @submit.prevent="add">
      <TFormField label="Group" class="mb-0" style="min-width: 12rem">
        <TInput v-model="form.group" class="font-monospace" placeholder="gears-builders" aria-label="Group" />
      </TFormField>
      <TFormField label="Gives" class="mb-0">
        <TSelect v-model="form.target" :items="targetItems" aria-label="What it gives" style="width: 12rem" />
      </TFormField>
      <TFormField v-if="form.target !== 'Admin'" label="Project" class="mb-0">
        <TSelect v-model="form.projectId" :items="projectItems" placeholder="Choose…" aria-label="Project" style="width: 12rem" />
      </TFormField>
      <TFormField v-if="form.target === 'ProjectRole'" label="Role" class="mb-0">
        <TSelect v-model="form.role" :items="roleItems" aria-label="Role" style="width: 9rem" />
      </TFormField>
      <template v-if="form.target === 'UserGroup'">
        <TFormField label="Environment" class="mb-0">
          <TSelect v-model="form.environment" :items="environmentItems" :disabled="!environments.length" aria-label="Environment" style="width: 10rem" />
        </TFormField>
        <TFormField label="User Group" class="mb-0">
          <TSelect v-model="form.userGroupId" :items="userGroupItems" :disabled="!userGroups.length" placeholder="Choose…" aria-label="User Group" style="width: 10rem" />
        </TFormField>
      </template>
      <TButton type="submit" icon="plus" label="Add" :loading="busy" :disabled="!ready" />
    </form>
  </div>
</template>
