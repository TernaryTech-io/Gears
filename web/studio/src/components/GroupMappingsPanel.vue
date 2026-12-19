<script setup lang="ts">
// An identity provider's group mappings (Authentication plan AU4, reworked by AU12): a group in the
// provider's groups claim gives instance admin, or a place in a Gears group (whose roles on
// projects, set on each project's Members page, then apply). At each sign-in the provider keeps
// what it gave in step with the person's groups; what's given by hand is never touched.
import { computed, onMounted, ref } from 'vue'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, type GroupMapping, type GroupRef } from '../api'

const props = defineProps<{ providerId: string; groupsClaim: string }>()
const emit = defineEmits<{ changed: [count: number] }>()

// A new Gears group, made for the provider's group.
const NEW = '__new__'
const mappings = ref<GroupMapping[]>([])
const groups = ref<GroupRef[]>([])
const error = ref('')
const busy = ref(false)
const form = ref<{ group: string; target: 'Admin' | 'Group'; groupId: string; newName: string }>({ group: '', target: 'Group', groupId: '', newName: '' })

const columns: TableColumn<GroupMapping>[] = [
  { key: 'group', label: 'Group' },
  { key: 'gives', label: 'Gives' },
  { key: 'actions', label: '', align: 'end' }
]
const targetItems = [
  { value: 'Group', label: 'A Gears group' },
  { value: 'Admin', label: 'Instance admin' }
]
const groupItems = computed(() => [{ value: NEW, label: 'A new group…' }, ...groups.value.map(g => ({ value: g.id, label: g.name }))])

onMounted(async () => {
  try {
    const [list, names] = await Promise.all([api.groupMappings(props.providerId), api.groupNames()])
    mappings.value = list
    groups.value = names
  } catch (e) {
    error.value = errorText(e, 'The mappings couldn\'t be read.')
  }
})

// A new group is named after the provider's group, as far as a name allows.
const suggested = computed(() => form.value.group.trim().replace(/[^\p{L}\p{N} _-]+/gu, ' ').replace(/\s+/g, ' ').trim().slice(0, 50))
const ready = computed(() => form.value.group.trim() !== '' && (form.value.target === 'Admin' || (form.value.groupId === NEW
  ? (form.value.newName.trim() || suggested.value) !== '' : !!form.value.groupId)))

async function add() {
  busy.value = true
  error.value = ''
  try {
    const f = form.value
    let groupId: string | null = null
    if (f.target === 'Group') {
      groupId = f.groupId
      if (groupId === NEW) {
        const made = await api.addServerGroup(f.newName.trim() || suggested.value, `Kept in step with the identity provider's group ${f.group.trim()}.`)
        groups.value = await api.groupNames()
        groupId = made.id
      }
    }
    mappings.value = await api.addGroupMapping(props.providerId, { group: f.group.trim(), target: f.target, groupId })
    form.value = { ...form.value, group: '', groupId: '', newName: '' }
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
  return m.groupName ? `The group ${m.groupName}` : 'A removed group'
}
</script>

<template>
  <div class="vstack gap-3">
    <div>
      <h4 class="mb-1">Group mappings</h4>
      <p class="text-secondary small mb-0">
        A group in the <code>{{ groupsClaim }}</code> claim gives what's mapped to it, and the provider takes it away at the next sign-in once
        the person's out of the group. A Gears group's roles on projects are set on each project's Members page. Use group ids where the
        provider has them; names are matched exactly, case and all. Admin and group places given by hand stay as they are.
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
      <TFormField label="Provider's group" class="mb-0" style="min-width: 12rem">
        <TInput v-model="form.group" class="font-monospace" placeholder="gears-builders" aria-label="Provider's group" />
      </TFormField>
      <TFormField label="Gives" class="mb-0">
        <TSelect v-model="form.target" :items="targetItems" aria-label="What it gives" style="width: 12rem" />
      </TFormField>
      <TFormField v-if="form.target === 'Group'" label="Gears group" class="mb-0">
        <TSelectMenu v-model="form.groupId" :items="groupItems" placeholder="Choose…" search-placeholder="Search groups…" aria-label="Gears group" style="width: 14rem" />
      </TFormField>
      <TFormField v-if="form.target === 'Group' && form.groupId === NEW" label="New group's name" class="mb-0">
        <TInput v-model="form.newName" :placeholder="suggested || 'Builders'" aria-label="New group's name" style="width: 12rem" />
      </TFormField>
      <TButton type="submit" icon="plus" label="Add" :loading="busy" :disabled="!ready" />
    </form>
  </div>
</template>
