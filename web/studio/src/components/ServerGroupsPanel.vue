<script setup lang="ts">
// The server's groups (Authentication plan AU12), for admins: who's in each, by hand or by an
// identity provider's group mapping, and the roles projects give it. Projects' pages, models and
// file categories name groups; each environment can map a name to other groups.
import { computed, onMounted, ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type GroupView, type IdentityProvider, type User } from '../api'
import { loadLicense } from '../session'

const props = defineProps<{ users: User[] }>()
const emit = defineEmits<{ changed: [] }>()
const toast = useToast()

const groups = ref<GroupView[]>([])
const providers = ref<IdentityProvider[]>([])
const loading = ref(false)
const error = ref('')
const busy = ref<string | null>(null)

async function load() {
  loading.value = true
  error.value = ''
  try {
    groups.value = await api.serverGroups()
    providers.value = await api.identityProviders().catch(() => [])
  } catch (e) {
    error.value = errorText(e, 'The groups couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
onMounted(load)

const userOf = (id: string) => props.users.find(u => u.id === id)
const providerName = (id: string) => providers.value.find(p => p.id === id)?.name ?? 'an identity provider'
const candidates = (group: GroupView) => props.users.filter(u => !group.members.some(m => m.userId === u.id))
  .map(u => ({ label: u.name, description: u.email, value: u.id }))
const count = computed(() => groups.value.length)

async function run(key: string, action: () => Promise<unknown>, done?: string) {
  busy.value = key
  error.value = ''
  try {
    await action()
    if (done) toast.add({ title: done, color: 'success', icon: 'check' })
    await load()
    await loadLicense()
    emit('changed')
  } catch (e) {
    error.value = errorText(e, 'That didn\'t work.')
  } finally {
    busy.value = null
  }
}

// ---- Make or edit a group ----
const editorOpen = ref(false)
const editing = ref<GroupView | null>(null)
const form = ref({ name: '', description: '' })
function open(group: GroupView | null) {
  editing.value = group
  form.value = { name: group?.name ?? '', description: group?.description ?? '' }
  editorOpen.value = true
}
async function save() {
  const name = form.value.name.trim()
  const description = form.value.description.trim() || null
  await run('save', () => editing.value ? api.saveServerGroup(editing.value.id, name, description) : api.addServerGroup(name, description),
    `${name} is ${editing.value ? 'saved' : 'made'}.`)
  if (!error.value) editorOpen.value = false
}
function remove(group: GroupView) {
  const roles = group.projects.length ? ` Its roles on ${group.projects.length} project${group.projects.length === 1 ? '' : 's'} go, and so do the mappings to it.` : ''
  if (!confirm(`Delete the group ${group.name}?${roles} Its members stay users.`)) return
  void run(group.id, () => api.deleteServerGroup(group.id), `${group.name} is deleted.`)
}
const picking = ref<Record<string, string | undefined>>({})
function addMember(group: GroupView) {
  const userId = picking.value[group.id]
  if (!userId) return
  picking.value[group.id] = undefined
  void run(group.id, () => api.addServerGroupMember(group.id, userId))
}
function removeMember(group: GroupView, userId: string) {
  void run(group.id, () => api.removeServerGroupMember(group.id, userId))
}
</script>

<template>
  <TCard flush>
    <template #header>
      <div class="d-flex flex-wrap align-items-center gap-2 w-100">
        <h3 class="card-title">Groups</h3>
        <TBadge color="neutral" :label="count" />
        <span class="small text-secondary">· projects give them roles, and their pages, models and file categories name them</span>
        <TButton class="ms-auto" size="sm" icon="users-plus" label="New group" @click="open(null)" />
      </div>
    </template>
    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <p v-if="!groups.length && !loading" class="text-secondary small p-3 mb-0">
      No groups yet. Make one here, or have an identity provider's group mapping make one.
    </p>
    <div v-for="group in groups" :key="group.id" class="p-3 border-bottom">
      <div class="d-flex align-items-start gap-2">
        <TIcon name="users-group" class="text-secondary mt-1" />
        <div class="flex-grow-1">
          <div class="fw-medium">{{ group.name }}</div>
          <div v-if="group.description" class="small text-secondary">{{ group.description }}</div>
          <div class="d-flex flex-wrap gap-1 mt-1">
            <span v-if="!group.projects.length" class="small text-secondary">No role on any project.</span>
            <TBadge v-for="p in group.projects" :key="p.projectId" color="info" variant="soft" :label="`${p.role} on ${p.name}`" />
          </div>
        </div>
        <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Edit ${group.name}`" title="Rename" @click="open(group)" />
        <TButton size="sm" variant="ghost" color="error" icon="trash" square :loading="busy === group.id" :aria-label="`Delete ${group.name}`" title="Delete" @click="remove(group)" />
      </div>
      <div class="d-flex flex-wrap align-items-center gap-1 mt-2 ms-4">
        <span v-if="!group.members.length" class="small text-secondary">No members.</span>
        <TBadge v-for="m in group.members" :key="m.userId" color="neutral" variant="soft"
          :icon="m.source ? 'link' : undefined"
          :title="m.source ? `Put here by ${providerName(m.source)}'s group mapping, which keeps it in step at each sign-in. Adding them here makes it yours.` : undefined">
          {{ userOf(m.userId)?.name ?? 'A removed user' }}
          <button type="button" class="btn-close btn-close-sm ms-1 align-middle" :aria-label="`Take ${userOf(m.userId)?.name ?? 'them'} out of ${group.name}`"
            @click="removeMember(group, m.userId)" />
        </TBadge>
        <form v-if="candidates(group).length" class="d-flex gap-1 ms-2" style="min-width: 16rem" @submit.prevent="addMember(group)">
          <TSelectMenu v-model="picking[group.id]" :items="candidates(group)" size="sm" placeholder="Add a user…" search-placeholder="Search users…"
            :aria-label="`User to add to ${group.name}`" />
          <TButton type="submit" size="sm" variant="outline" icon="user-plus" square :disabled="!picking[group.id]" :aria-label="`Add to ${group.name}`" />
        </form>
      </div>
    </div>

    <TModal v-model:open="editorOpen" :title="editing ? `Edit ${editing.name}` : 'New group'" size="sm">
      <div class="vstack gap-3">
        <TFormField label="Name" description="Letters, digits, spaces, dashes and underscores. Pages, models and file categories name groups by it." required>
          <TInput v-model="form.name" placeholder="Finance" />
        </TFormField>
        <TFormField label="Description">
          <TInput v-model="form.description" placeholder="Who's in it, and what for" />
        </TFormField>
      </div>
      <template #footer="{ close }">
        <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
        <TButton icon="check" :label="editing ? 'Save' : 'Make'" :loading="busy === 'save'" :disabled="!form.name.trim()" @click="save" />
      </template>
    </TModal>
  </TCard>
</template>
