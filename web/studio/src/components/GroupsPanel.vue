<script setup lang="ts">
// Group names in an environment (Authentication plan AU12). Groups are the server's (Administration
// › Users › Groups); the project's pages, models and file categories name them. Here an
// environment says which server groups a name stands for: by default a name is the server group
// of the same name, so Development can map Finance to a testers' group while Production keeps the
// real one. Anyone on the project sees the names; Owners map them.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentGroup, type GroupRef, type Member } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; members: Member[]; isOwner: boolean }>()
const toast = useToast()

const names = ref<EnvironmentGroup[]>([])
const serverGroups = ref<GroupRef[]>([])
const people = ref<Record<string, string>>({})
const loading = ref(false)
const error = ref('')
const busy = ref<string | null>(null)

async function load() {
  loading.value = true
  error.value = ''
  try {
    names.value = await api.groups(props.projectId, session.environment)
    if (props.isOwner) serverGroups.value = await api.groupNames()
  } catch (e) {
    error.value = errorText(e, 'The groups couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [props.projectId, session.environment, props.isOwner], load, { immediate: true })
// Names for the people in groups: the project's members, and the directory where the caller may read it.
watch(() => props.members, async members => {
  const known: Record<string, string> = Object.fromEntries(members.map(m => [m.userId, m.name]))
  try {
    for (const user of await api.directory()) known[user.id] ??= user.name
  } catch { /* the members are enough */ }
  people.value = known
}, { immediate: true })
const nameOf = (id: string) => people.value[id] ?? 'Someone'

// A name nothing stands for, which the project uses: nobody is in it.
const unmatched = (group: EnvironmentGroup) => group.used && !group.groups.length
const what = (group: EnvironmentGroup) => {
  if (group.mapped) return group.groups.length ? `Mapped here to ${group.groups.map(g => g.name).join(', ')}.` : 'Mapped here to no group: nobody is in it.'
  return group.groups.length ? 'The Gears group of the same name.' : 'No Gears group has this name, so nobody is in it.'
}
const sorted = computed(() => [...names.value].sort((a, b) => Number(unmatched(b)) - Number(unmatched(a)) || a.name.localeCompare(b.name)))

async function run(key: string, action: () => Promise<unknown>, done?: string) {
  busy.value = key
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

// ---- Map a name ----
const mapOpen = ref(false)
const form = ref({ name: '', groupIds: [] as string[], fixedName: false })
const groupItems = computed(() => serverGroups.value.map(g => ({ label: g.name, value: g.id })))
function openMap(group: EnvironmentGroup | null) {
  form.value = { name: group?.name ?? '', groupIds: group ? group.groups.map(g => g.id) : [], fixedName: !!group }
  mapOpen.value = true
}
async function saveMap() {
  const name = form.value.name.trim()
  await run('map', () => api.mapGroup(props.projectId, session.environment, name, form.value.groupIds),
    `${name} in ${environmentName(session.environment)} is ${form.value.groupIds.length ? 'mapped' : 'mapped to nobody'}.`)
  if (!error.value) mapOpen.value = false
}
function unmap(group: EnvironmentGroup) {
  void run(group.name, () => api.unmapGroup(props.projectId, session.environment, group.name),
    `${group.name} is the Gears group of the same name again.`)
}
const title = computed(() => `Groups in ${environmentName(session.environment)}`)
</script>

<template>
  <TCard :title="title" class="mb-0" flush
    subtitle="The group names this project's pages, models and file categories use. A name is the Gears group of the same name unless this environment maps it to others.">
    <template v-if="isOwner" #actions>
      <TButton size="sm" icon="arrows-split" label="Map a name" @click="openMap(null)" />
    </template>
    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <p v-if="!names.length && !loading" class="text-secondary small p-3 mb-0">
      No groups yet. An admin makes them in Administration › Users › Groups.
    </p>
    <div v-for="group in sorted" :key="group.name" class="p-3 border-bottom">
      <div class="d-flex align-items-start gap-2">
        <TIcon :name="unmatched(group) ? 'alert-triangle' : 'users-group'" :class="unmatched(group) ? 'text-warning mt-1' : 'text-secondary mt-1'" />
        <div class="flex-grow-1">
          <div class="d-flex align-items-center gap-2">
            <span class="fw-medium">{{ group.name }}</span>
            <TBadge v-if="group.used" color="info" variant="soft" label="Used" title="A page, model or file category here names this group." />
            <TBadge v-if="group.mapped" color="neutral" variant="soft" icon="arrows-split" label="Mapped" />
          </div>
          <div class="small text-secondary">{{ what(group) }}</div>
        </div>
        <template v-if="isOwner">
          <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Map ${group.name}`" title="Map" @click="openMap(group)" />
          <TButton v-if="group.mapped" size="sm" variant="ghost" color="neutral" icon="arrow-back-up" square :loading="busy === group.name"
            :aria-label="`Forget ${group.name}'s map`" title="Back to the group of the same name" @click="unmap(group)" />
        </template>
      </div>
      <div class="d-flex flex-wrap align-items-center gap-1 mt-2 ms-4">
        <span v-if="!group.members.length" class="small text-secondary">Nobody.</span>
        <TBadge v-for="id in group.members" :key="id" color="neutral" variant="soft" :label="nameOf(id)" />
      </div>
    </div>

    <TModal v-model:open="mapOpen" :title="form.fixedName ? `${form.name} in ${environmentName(session.environment)}` : `Map a name in ${environmentName(session.environment)}`" size="sm">
      <div class="vstack gap-3">
        <TFormField v-if="!form.fixedName" label="Name" description="The name the project's pages, models or file categories use." required>
          <TInput v-model="form.name" placeholder="Finance" />
        </TFormField>
        <TFormField label="Gears groups" description="Who's in any of these is in the name here. None: nobody is.">
          <TSelectMenu v-model="form.groupIds" :items="groupItems" multiple placeholder="Choose groups…" search-placeholder="Search groups…" aria-label="Gears groups" />
        </TFormField>
      </div>
      <template #footer="{ close }">
        <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
        <TButton icon="check" label="Save" :loading="busy === 'map'" :disabled="!form.name.trim()" @click="saveMap" />
      </template>
    </TModal>
  </TCard>
</template>
