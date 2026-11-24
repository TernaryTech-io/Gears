<script setup lang="ts">
// User Groups (File-Storage-Plan S6a step 1): named sets of the project's members, each
// environment with its own (the one selected in the top bar). Pages, models and file categories
// are given to groups; the app is told a caller's groups. Anyone on the project sees them; Owners
// make, rename and delete them, and say who's in them.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type GroupView, type Member } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; members: Member[]; isOwner: boolean }>()
const toast = useToast()

const groups = ref<GroupView[]>([])
const loading = ref(false)
const error = ref('')
const busy = ref<string | null>(null)

async function load() {
  loading.value = true
  error.value = ''
  try {
    groups.value = await api.groups(props.projectId, session.environment)
  } catch (e) {
    error.value = errorText(e, 'The groups couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [props.projectId, session.environment], load, { immediate: true })

const memberOf = (id: string) => props.members.find(m => m.userId === id)
const candidates = (group: GroupView) => props.members.filter(m => !group.members.includes(m.userId))
  .map(m => ({ label: m.name, description: m.email, value: m.userId }))

async function run(id: string, action: () => Promise<unknown>, done?: string) {
  busy.value = id
  error.value = ''
  try {
    await action()
    if (done) toast.add({ title: done, color: 'success', icon: 'check' })
    await load()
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
  await run('save', () => editing.value
    ? api.saveGroup(props.projectId, session.environment, editing.value.id, name, description)
    : api.addGroup(props.projectId, session.environment, name, description), `${name} is ${editing.value ? 'saved' : 'made'}.`)
  if (!error.value) editorOpen.value = false
}
function remove(group: GroupView) {
  if (!confirm(`Delete the group ${group.name} in ${environmentName(session.environment)}? Its members stay on the project.`)) return
  void run(group.id, () => api.deleteGroup(props.projectId, session.environment, group.id), `${group.name} is deleted.`)
}
const picking = ref<Record<string, string | undefined>>({})
function addMember(group: GroupView) {
  const userId = picking.value[group.id]
  if (!userId) return
  picking.value[group.id] = undefined
  void run(group.id, () => api.addGroupMember(props.projectId, session.environment, group.id, userId))
}
function removeMember(group: GroupView, userId: string) {
  void run(group.id, () => api.removeGroupMember(props.projectId, session.environment, group.id, userId))
}
const title = computed(() => `Groups in ${environmentName(session.environment)}`)
</script>

<template>
  <TCard :title="title" class="mb-0" flush
    subtitle="Members put together, for pages, models and file categories. Each environment has its own groups.">
    <template v-if="isOwner" #actions>
      <TButton size="sm" icon="users-plus" label="New group" @click="open(null)" />
    </template>
    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <p v-if="!groups.length && !loading" class="text-secondary small p-3 mb-0">No groups in {{ environmentName(session.environment) }} yet.</p>
    <div v-for="group in groups" :key="group.id" class="p-3 border-bottom">
      <div class="d-flex align-items-start gap-2">
        <TIcon name="users-group" class="text-secondary mt-1" />
        <div class="flex-grow-1">
          <div class="fw-medium">{{ group.name }}</div>
          <div v-if="group.description" class="small text-secondary">{{ group.description }}</div>
        </div>
        <template v-if="isOwner">
          <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Edit ${group.name}`" title="Rename" @click="open(group)" />
          <TButton size="sm" variant="ghost" color="error" icon="trash" square :loading="busy === group.id" :aria-label="`Delete ${group.name}`" title="Delete" @click="remove(group)" />
        </template>
      </div>
      <div class="d-flex flex-wrap align-items-center gap-1 mt-2 ms-4">
        <span v-if="!group.members.length" class="small text-secondary">No members.</span>
        <TBadge v-for="id in group.members" :key="id" color="neutral" variant="soft">
          {{ memberOf(id)?.name ?? 'A former member' }}
          <button v-if="isOwner" type="button" class="btn-close btn-close-sm ms-1 align-middle" :aria-label="`Take ${memberOf(id)?.name ?? 'them'} out of ${group.name}`"
            @click="removeMember(group, id)" />
        </TBadge>
        <form v-if="isOwner && candidates(group).length" class="d-flex gap-1 ms-2" style="min-width: 16rem" @submit.prevent="addMember(group)">
          <TSelectMenu v-model="picking[group.id]" :items="candidates(group)" size="sm" placeholder="Add a member…" search-placeholder="Search members…"
            :aria-label="`Member to add to ${group.name}`" />
          <TButton type="submit" size="sm" variant="outline" icon="user-plus" square :disabled="!picking[group.id]" :aria-label="`Add to ${group.name}`" />
        </form>
      </div>
    </div>

    <TModal v-model:open="editorOpen" :title="editing ? `Edit ${editing.name}` : `A group in ${environmentName(session.environment)}`" size="sm">
      <div class="vstack gap-3">
        <TFormField label="Name" description="Letters, digits, spaces, dashes and underscores." required>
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
