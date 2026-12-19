<script setup lang="ts">
// Apps given to people who aren't on the project (Authentication plan AU11): one environment's
// app, to a user or a Gears group's members. They open it as Viewers, take no seat, and see
// nothing of the project in the Studio. Anyone on the project sees the grants; Owners give them.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type AppGrant, type DirectoryUser, type EnvironmentSlug, type GroupRef } from '../api'
import { session } from '../session'

const props = defineProps<{ projectId: string; isOwner: boolean }>()
const toast = useToast()

const grants = ref<AppGrant[]>([])
const users = ref<DirectoryUser[]>([])
const groups = ref<GroupRef[]>([])
const error = ref('')
const adding = ref({ who: undefined as string | undefined, environment: undefined as EnvironmentSlug | undefined })

async function load() {
  error.value = ''
  try {
    grants.value = await api.appGrants(props.projectId)
    if (props.isOwner) [users.value, groups.value] = await Promise.all([api.directory(), api.groupNames()])
  } catch (e) {
    error.value = errorText(e, 'The app grants couldn\'t be read.')
  }
}
watch(() => [props.projectId, props.isOwner], load, { immediate: true })

const environmentItems = computed(() => session.environments.map(e => ({ label: e.name, value: e.slug })))
const environmentName = (slug: string) => session.environments.find(e => e.slug === slug)?.name ?? slug
// Groups first (the way a provider's people come in), then people; each value says which it is.
const whoItems = computed(() => [
  ...groups.value.map(g => ({ label: g.name, description: 'Group', value: `group:${g.id}`, icon: 'users-group' })),
  ...users.value.map(u => ({ label: u.name, description: u.email, value: `user:${u.id}`, icon: 'user' }))
])

async function add() {
  const [kind, id] = (adding.value.who ?? '').split(':')
  if (!id || !adding.value.environment) return
  error.value = ''
  try {
    const grant = await api.addAppGrant(props.projectId, { environment: adding.value.environment, ...(kind === 'group' ? { groupId: id } : { userId: id }) })
    toast.add({ title: `${grant.name} can open ${environmentName(grant.environment)}'s app.`, color: 'success', icon: 'check' })
    adding.value = { who: undefined, environment: adding.value.environment }
    await load()
  } catch (e) {
    error.value = errorText(e, 'The app couldn\'t be given.')
  }
}

async function remove(grant: AppGrant) {
  error.value = ''
  try {
    await api.removeAppGrant(props.projectId, grant.id)
    toast.add({ title: `${grant.name} can't open ${environmentName(grant.environment)}'s app now.`, color: 'success', icon: 'check' })
    await load()
  } catch (e) {
    error.value = errorText(e, 'The grant couldn\'t be removed.')
  }
}
</script>

<template>
  <TCard title="App access" class="mb-0" flush data-testid="app-grants"
    subtitle="People who use an environment's app without being on the project. They open it as Viewers, take no seat, and don't see the project in the Studio. They find it on their Apps page.">
    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <p v-if="!grants.length" class="text-secondary small p-3 mb-0">No one outside the project has its apps.</p>
    <div v-for="grant in grants" :key="grant.id" class="d-flex align-items-center gap-2 p-3 border-bottom">
      <TIcon :name="grant.groupId ? 'users-group' : 'user'" class="text-secondary" />
      <div class="flex-grow-1">
        <div class="fw-medium">{{ grant.name }}</div>
        <div class="small text-secondary">{{ grant.groupId ? (grant.members === 1 ? '1 person' : `${grant.members} people`) : grant.email }}</div>
      </div>
      <TBadge color="neutral" :label="environmentName(grant.environment)" />
      <TButton v-if="isOwner" size="sm" color="error" variant="ghost" icon="x" label="Remove" @click="remove(grant)" />
    </div>
    <template v-if="isOwner" #footer>
      <form class="d-flex flex-wrap align-items-center gap-2" @submit.prevent="add">
        <div class="flex-fill" style="min-width: 16rem">
          <TSelectMenu v-model="adding.who" :items="whoItems" placeholder="Give a group or a user an app…" search-placeholder="Search groups and users…"
            aria-label="Group or user" />
        </div>
        <TSelect v-model="adding.environment" :items="environmentItems" placeholder="Environment" style="width: 14rem" aria-label="Environment" />
        <TButton type="submit" icon="apps" label="Give" :disabled="!adding.who || !adding.environment" />
      </form>
    </template>
  </TCard>
</template>
