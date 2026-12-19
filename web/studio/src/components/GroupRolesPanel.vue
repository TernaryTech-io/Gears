<script setup lang="ts">
// Server groups' roles on the project (Authentication plan AU12): everyone in a group with a role
// is on the project with it (their highest, with any given by hand). An identity provider's
// group mapping puts people in groups, so this is how a provider's groups reach projects. Anyone
// on the project sees them; Owners give and take them.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type GroupRef, type GroupRole, type ProjectRole } from '../api'

const props = defineProps<{ projectId: string; isOwner: boolean; roleItems: { label: string; value: ProjectRole }[] }>()
const emit = defineEmits<{ changed: [] }>()
const toast = useToast()

const roles = ref<GroupRole[]>([])
const groups = ref<GroupRef[]>([])
const error = ref('')
const adding = ref({ groupId: undefined as string | undefined, role: 'Viewer' as ProjectRole })

async function load() {
  error.value = ''
  try {
    roles.value = await api.groupRoles(props.projectId)
    if (props.isOwner) groups.value = await api.groupNames()
  } catch (e) {
    error.value = errorText(e, 'The groups\' roles couldn\'t be read.')
  }
}
watch(() => [props.projectId, props.isOwner], load, { immediate: true })

const candidates = computed(() => groups.value.filter(g => !roles.value.some(r => r.groupId === g.id)).map(g => ({ label: g.name, value: g.id })))

async function run(action: () => Promise<unknown>, done?: string) {
  error.value = ''
  try {
    await action()
    if (done) toast.add({ title: done, color: 'success', icon: 'check' })
    await load()
    emit('changed')
  } catch (e) {
    error.value = errorText(e, 'That didn\'t work.')
  }
}
const setRole = (role: GroupRole, value: ProjectRole) => run(() => api.setGroupRole(props.projectId, role.groupId, value))
const remove = (role: GroupRole) => run(() => api.removeGroupRole(props.projectId, role.groupId), `${role.name} has no role here now.`)
const add = () => run(async () => {
  if (!adding.value.groupId) return
  await api.setGroupRole(props.projectId, adding.value.groupId, adding.value.role)
  adding.value = { groupId: undefined, role: 'Viewer' }
})
</script>

<template>
  <TCard title="Groups with a role" class="mb-0" flush
    subtitle="Everyone in a Gears group here is on the project with its role, or a higher one they have. Admins say who's in a group.">
    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <p v-if="!roles.length" class="text-secondary small p-3 mb-0">No group has a role on this project.</p>
    <div v-for="role in roles" :key="role.groupId" class="d-flex align-items-center gap-2 p-3 border-bottom">
      <TIcon name="users-group" class="text-secondary" />
      <div class="flex-grow-1">
        <div class="fw-medium">{{ role.name }}</div>
        <div class="small text-secondary">{{ role.members === 1 ? '1 person' : `${role.members} people` }}</div>
      </div>
      <TSelect v-if="isOwner" :model-value="role.role" :items="roleItems" size="sm" style="width: 14rem" :aria-label="`Role of ${role.name}`"
        @update:model-value="v => v && setRole(role, v as ProjectRole)" />
      <TBadge v-else color="neutral" :label="role.role" />
      <TButton v-if="isOwner" size="sm" color="error" variant="ghost" icon="users-minus" label="Remove" @click="remove(role)" />
    </div>
    <template v-if="isOwner" #footer>
      <form class="d-flex flex-wrap align-items-center gap-2" @submit.prevent="add">
        <div class="flex-fill" style="min-width: 16rem">
          <TSelectMenu v-model="adding.groupId" :items="candidates" placeholder="Give a group a role…" search-placeholder="Search groups…" aria-label="Group" />
        </div>
        <TSelect v-model="adding.role" :items="roleItems" style="width: 14rem" aria-label="Role" />
        <TButton type="submit" icon="users-plus" label="Add" :disabled="!adding.groupId" />
      </form>
    </template>
  </TCard>
</template>
