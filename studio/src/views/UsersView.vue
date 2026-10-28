<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import type { DropdownMenuItem, TableColumn } from '@nuxt/ui'
import { api, errorText, type User } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { initials } from '../format'
import { loadLicense, session } from '../session'

const users = ref<User[]>([])
const error = ref('')
const notice = ref('')
const creating = ref(false)
const form = ref({ email: '', name: '', password: '', isAdmin: false })
const formError = ref('')

const seatLabel = { None: 'Viewer', Editor: 'Editor seat', Builder: 'Builder seat' } as const
const seatColor = { None: 'neutral', Editor: 'success', Builder: 'info' } as const

const columns: TableColumn<User>[] = [
  { accessorKey: 'name', header: 'User' },
  { accessorKey: 'seat', header: 'Seat' },
  { id: 'signIn', header: 'Sign-in' },
  { id: 'actions', header: '' }
]
const counts = computed(() => ({
  admins: users.value.filter(u => u.isAdmin).length,
  disabled: users.value.filter(u => u.disabled).length
}))

async function load() {
  try {
    users.value = await api.users()
  } catch (e) {
    error.value = errorText(e, 'Users could not be loaded.')
  }
}
onMounted(load)

async function run(action: () => Promise<unknown>) {
  error.value = ''
  notice.value = ''
  try {
    await action()
    await load()
    await loadLicense()
  } catch (e) {
    error.value = errorText(e, 'That didn’t work.')
  }
}

function open() {
  form.value = { email: '', name: '', password: '', isAdmin: false }
  formError.value = ''
  creating.value = true
}

async function create() {
  formError.value = ''
  try {
    await api.createUser({ ...form.value, password: form.value.password || null })
    creating.value = false
    notice.value = form.value.password ? `Created. ${form.value.email} must change the password at first sign-in.` : `Created ${form.value.email}.`
    await load()
    await loadLicense()
  } catch (e) {
    formError.value = errorText(e, 'The user could not be created.')
  }
}

function actions(user: User): DropdownMenuItem[][] {
  return [[
    { label: user.isAdmin ? 'Remove admin' : 'Make admin', icon: 'i-lucide-shield', onSelect: () => run(() => api.updateUser(user.id, { isAdmin: !user.isAdmin })) },
    {
      label: 'Reset password', icon: 'i-lucide-key-round',
      onSelect: () => run(async () => {
        const { temporaryPassword } = await api.resetPassword(user.id)
        notice.value = `Temporary password for ${user.email}: ${temporaryPassword}. Share it securely; they must change it at sign-in.`
      })
    }
  ], [
    {
      label: user.disabled ? 'Enable' : 'Disable', icon: user.disabled ? 'i-lucide-user-check' : 'i-lucide-user-x',
      color: user.disabled ? undefined : 'error',
      onSelect: () => run(() => api.updateUser(user.id, { disabled: !user.disabled }))
    }
  ]]
}
</script>

<template>
  <StudioPage title="Users" description="Seats are counted from project roles. Admins always take a builder seat.">
    <template #actions>
      <UButton icon="i-lucide-user-plus" @click="open">New user</UButton>
    </template>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
    <UAlert v-if="notice" color="success" variant="subtle" icon="i-lucide-circle-check" :title="notice"
      :close="true" @update:open="notice = ''" />

    <UCard :ui="{ body: 'p-0 sm:p-0' }">
      <template #header>
        <div class="flex flex-wrap items-center gap-2">
          <h2 class="font-semibold text-highlighted">All users</h2>
          <UBadge color="neutral" variant="subtle">{{ users.length }}</UBadge>
          <span class="text-sm text-muted">· {{ counts.admins }} admin{{ counts.admins === 1 ? '' : 's' }}<template v-if="counts.disabled"> · {{ counts.disabled }} disabled</template></span>
        </div>
      </template>
      <UTable :data="users" :columns="columns">
        <template #name-cell="{ row }">
          <div class="flex items-center gap-3" :class="{ 'opacity-60': row.original.disabled }">
            <UAvatar :text="initials(row.original.name)" size="sm" class="bg-primary/15 text-primary" />
            <div class="min-w-0">
              <div class="flex items-center gap-1.5">
                <span class="font-medium text-highlighted">{{ row.original.name }}</span>
                <UBadge v-if="row.original.isAdmin" size="sm" variant="subtle">Admin</UBadge>
                <UBadge v-if="row.original.disabled" size="sm" color="error" variant="subtle">Disabled</UBadge>
              </div>
              <div class="text-xs text-muted">{{ row.original.email }}</div>
            </div>
          </div>
        </template>
        <template #seat-cell="{ row }">
          <UBadge :color="seatColor[(row.original as User).seat]" variant="subtle">{{ seatLabel[(row.original as User).seat] }}</UBadge>
        </template>
        <template #signIn-cell="{ row }">
          <span class="text-muted">{{ [row.original.hasPassword ? 'password' : null, ...row.original.externalLogins].filter(Boolean).join(', ') }}</span>
        </template>
        <template #actions-cell="{ row }">
          <div class="text-right">
            <span v-if="row.original.id === session.user?.id" class="text-sm text-muted">You</span>
            <UDropdownMenu v-else :items="actions(row.original)" :content="{ align: 'end' }">
              <UButton icon="i-lucide-ellipsis-vertical" color="neutral" variant="ghost" :aria-label="`Actions for ${row.original.name}`" />
            </UDropdownMenu>
          </div>
        </template>
      </UTable>
    </UCard>

    <UModal v-model:open="creating" title="New user" description="They sign in with a password or a Ternary account.">
      <template #body>
        <form id="new-user" class="flex flex-col gap-4" @submit.prevent="create">
          <UAlert v-if="formError" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="formError" />
          <UFormField label="Email" required><UInput v-model="form.email" type="email" required autofocus class="w-full" /></UFormField>
          <UFormField label="Name" required><UInput v-model="form.name" required class="w-full" /></UFormField>
          <UFormField label="Temporary password"
            help="At least 12 characters; they change it at first sign-in. Leave empty for a user who signs in with a Ternary account.">
            <UInput v-model="form.password" minlength="12" autocomplete="off" class="w-full" />
          </UFormField>
          <UCheckbox v-model="form.isAdmin" label="Instance admin" description="Manages users and the license. Takes a builder seat." />
        </form>
      </template>
      <template #footer>
        <div class="flex w-full justify-end gap-2">
          <UButton color="neutral" variant="outline" @click="creating = false">Cancel</UButton>
          <UButton type="submit" form="new-user">Create</UButton>
        </div>
      </template>
    </UModal>
  </StudioPage>
</template>
