<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import type { DropdownItem, TabItem, TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type SignInEvent, type SignInOutcome, type User } from '../api'
import ServerGroupsPanel from '../components/ServerGroupsPanel.vue'
import StudioPage from '../components/StudioPage.vue'
import { initials } from '../format'
import { loadLicense, session } from '../session'

const users = ref<User[]>([])
// Users, or the server's groups (Authentication plan AU12).
const tab = ref<'users' | 'groups'>('users')
const tabs: TabItem[] = [
  { label: 'Users', value: 'users', icon: 'users' },
  { label: 'Groups', value: 'groups', icon: 'users-group' }
]
const signIns = ref<SignInEvent[]>([])
const error = ref('')
const notice = ref('')
const creating = ref(false)
const form = ref({ email: '', name: '', password: '', isAdmin: false })
const formError = ref('')

const seatLabel = { None: 'Viewer', Editor: 'Editor seat', Builder: 'Builder seat' } as const
const seatColor = { None: 'neutral', Editor: 'success', Builder: 'info' } as const

const columns: TableColumn<User>[] = [
  { key: 'name', label: 'User' },
  { key: 'seat', label: 'Seat' },
  { key: 'signIn', label: 'Sign-in' },
  { key: 'actions', label: '', align: 'end' }
]
const outcomeLabel: Record<SignInOutcome, string> = {
  Success: 'Signed in', WrongPassword: 'Wrong password', UnknownEmail: 'Unknown email', Disabled: 'Disabled user',
  NoPassword: 'No password', LockedOut: 'Locked out', SignedOut: 'Signed out', PasswordReset: 'Password reset',
  SessionsEnded: 'Sessions ended', SsoFailed: 'Failed a check', NotLinked: 'Not linked', EmailTaken: 'Email taken', NoEmail: 'No email',
  EmailNotVerified: 'Email not verified', DomainNotAllowed: 'Domain not allowed', NoRoom: 'No room in license', MfaRequired: 'Second factor missing',
  PasswordNotAllowed: 'Password not allowed', AlreadyLinked: 'Already linked', Linked: 'Linked', Unlinked: 'Unlinked',
  NoMapping: 'No mapped group', SignedOutByProvider: 'Signed out by provider', CliSignedIn: 'CLI signed in',
  Provisioned: 'Provisioned', Deprovisioned: 'Deprovisioned', WrongCode: 'Wrong code', SecondFactorChanged: 'Second factor changed'
}
const quiet: SignInOutcome[] = ['SignedOut', 'PasswordReset', 'SessionsEnded', 'Linked', 'Unlinked', 'SignedOutByProvider', 'CliSignedIn', 'Provisioned', 'Deprovisioned', 'SecondFactorChanged']
const outcomeColor = (outcome: SignInOutcome) =>
  outcome === 'Success' ? 'success' : quiet.includes(outcome) ? 'neutral' : outcome === 'LockedOut' || outcome === 'SsoFailed' ? 'error' : 'warning'
const signInColumns: TableColumn<SignInEvent>[] = [
  { key: 'at', label: 'When' },
  { key: 'email', label: 'Email' },
  { key: 'outcome', label: 'What' },
  { key: 'method', label: 'How' },
  { key: 'ip', label: 'From' }
]
const counts = computed(() => ({
  admins: users.value.filter(u => u.isAdmin).length,
  disabled: users.value.filter(u => u.disabled).length
}))

async function load() {
  try {
    users.value = await api.users()
    signIns.value = await api.signIns()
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
    await api.createUser(form.value)
    creating.value = false
    notice.value = `Created. ${form.value.email} must change the password at first sign-in.`
    await load()
    await loadLicense()
  } catch (e) {
    formError.value = errorText(e, 'The user could not be created.')
  }
}

function actions(user: User): DropdownItem[][] {
  return [[
    { label: user.isAdmin ? 'Remove admin' : 'Make admin', icon: 'shield', onSelect: () => run(() => api.updateUser(user.id, { isAdmin: !user.isAdmin })) },
    ...(user.isAdmin
      ? [{
          label: user.breakGlass ? 'Take break-glass off' : 'Make break-glass', icon: 'lifebuoy',
          onSelect: () => run(() => api.updateUser(user.id, { breakGlass: !user.breakGlass }))
        }]
      : []),
    {
      label: 'Reset password', icon: 'key',
      onSelect: () => run(async () => {
        const { temporaryPassword } = await api.resetPassword(user.id)
        notice.value = `Temporary password for ${user.email}: ${temporaryPassword}. Share it securely; they must change it at sign-in.`
      })
    },
    ...(user.secondFactor
      ? [{
          label: 'Reset second factor', icon: 'device-mobile-off',
          onSelect: () => run(async () => {
            await api.resetSecondFactor(user.id)
            notice.value = `${user.email} signs in with a password alone until they set up an authenticator again.`
          })
        }]
      : [])
  ], [
    {
      label: 'Sign out everywhere', icon: 'logout',
      onSelect: () => run(async () => {
        const { ended } = await api.endUserSessions(user.id)
        notice.value = ended ? `Signed ${user.email} out of ${ended} session${ended === 1 ? '' : 's'}.` : `${user.email} wasn't signed in.`
      })
    },
    {
      label: user.disabled ? 'Enable' : 'Disable', icon: user.disabled ? 'user-check' : 'user-x',
      color: user.disabled ? undefined : 'error',
      onSelect: () => run(() => api.updateUser(user.id, { disabled: !user.disabled }))
    }
  ]]
}
</script>

<template>
  <StudioPage title="Users" description="Seats are counted from project roles, given by hand or through groups. Admins always take a builder seat.">
    <template #actions>
      <TButton v-if="tab === 'users'" icon="user-plus" label="New user" @click="open" />
    </template>

    <TTabs v-model="tab" :items="tabs" />

    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <TAlert v-if="notice" color="success" :title="notice" dismissible class="mb-0" @close="notice = ''" />

    <ServerGroupsPanel v-if="tab === 'groups'" :users="users" @changed="load" />

    <template v-else>
    <TCard flush>
      <template #header>
        <div class="d-flex flex-wrap align-items-center gap-2">
          <h3 class="card-title">All users</h3>
          <TBadge color="neutral" :label="users.length" />
          <span class="small text-secondary">· {{ counts.admins }} admin{{ counts.admins === 1 ? '' : 's' }}<template v-if="counts.disabled"> · {{ counts.disabled }} disabled</template></span>
        </div>
      </template>
      <TTable card :rows="users" :columns="columns">
        <template #name-cell="{ row }">
          <div :class="['d-flex align-items-center gap-3', { 'opacity-50': row.disabled }]">
            <TAvatar :text="initials(row.name)" size="sm" />
            <div class="min-w-0">
              <div class="d-flex align-items-center gap-1">
                <span class="fw-medium">{{ row.name }}</span>
                <TBadge v-if="row.isAdmin" :label="row.adminSource ? `Admin from ${row.adminSource}` : 'Admin'"
                  :title="row.adminSource ? `${row.adminSource}'s group mapping keeps this in step at each sign-in. Changing it here makes it yours.` : undefined" />
                <TBadge v-if="row.breakGlass" color="warning" label="Break-glass"
                  title="Always signs in with a password, whatever else is set up. Gears keeps one enabled." />
                <TBadge v-if="row.secondFactor" color="neutral" variant="outline" label="2FA"
                  title="Signs in with a password and a code from an authenticator app." />
                <TBadge v-if="row.disabled" color="error" :label="row.disabledBy ? `Turned off by ${row.disabledBy}` : 'Disabled'"
                  :title="row.disabledBy ? `${row.disabledBy} turned them off over SCIM, and can turn them on. Enabling them here makes it yours.` : undefined" />
              </div>
              <div class="small text-secondary">{{ row.email }}</div>
            </div>
          </div>
        </template>
        <template #seat-cell="{ row }">
          <TBadge :color="seatColor[row.seat]" :label="seatLabel[row.seat]" />
        </template>
        <template #signIn-cell="{ row }">
          <div class="text-secondary">{{ [row.hasPassword ? 'password' : null, ...row.externalLogins].filter(Boolean).join(', ') || 'none' }}</div>
          <div class="small text-secondary">{{ row.lastSignIn ? `Last: ${formatDate(row.lastSignIn)}` : 'Never signed in' }}</div>
        </template>
        <template #actions-cell="{ row }">
          <span v-if="row.id === session.user?.id" class="small text-secondary">You</span>
          <TDropdown v-else :items="actions(row)" align="end">
            <TButton icon="dots-vertical" color="neutral" variant="ghost" :aria-label="`Actions for ${row.name}`" />
          </TDropdown>
        </template>
      </TTable>
    </TCard>

    <TCard flush>
      <template #header>
        <div class="d-flex flex-wrap align-items-center gap-2">
          <h3 class="card-title">Sign-ins</h3>
          <span class="small text-secondary">· the latest {{ signIns.length }}, kept 90 days</span>
        </div>
      </template>
      <TTable card :rows="signIns" :columns="signInColumns" empty="No sign-ins yet.">
        <template #at-cell="{ row }"><span class="text-nowrap">{{ formatDate(row.at) }}</span></template>
        <template #outcome-cell="{ row }">
          <TBadge :color="outcomeColor(row.outcome)" :label="outcomeLabel[row.outcome] ?? row.outcome" />
          <div v-if="row.detail" class="text-secondary small text-truncate" style="max-width: 24rem" :title="row.detail">{{ row.detail }}</div>
        </template>
        <template #method-cell="{ row }">{{ row.provider ? `${row.method} · ${row.provider}` : row.method }}</template>
        <template #ip-cell="{ row }"><span class="text-secondary" :title="row.userAgent ?? undefined">{{ row.ip ?? '—' }}</span></template>
      </TTable>
    </TCard>
    </template>

    <TModal v-model:open="creating" title="New user" description="They sign in with their email and a password.">
      <form id="new-user" class="vstack gap-3" @submit.prevent="create">
        <TAlert v-if="formError" color="error" :title="formError" class="mb-0" />
        <TFormField label="Email" required><TInput v-model="form.email" type="email" required autofocus /></TFormField>
        <TFormField label="Name" required><TInput v-model="form.name" required /></TFormField>
        <TFormField label="Temporary password" required
          description="At least 12 characters; they change it at first sign-in.">
          <TInput v-model="form.password" minlength="12" autocomplete="off" required />
        </TFormField>
        <TCheckbox v-model="form.isAdmin" label="Instance admin" description="Manages users and the license. Takes a builder seat." />
      </form>
      <template #footer>
        <TButton color="neutral" variant="ghost" label="Cancel" @click="creating = false" />
        <TButton type="submit" form="new-user" label="Create" />
      </template>
    </TModal>
  </StudioPage>
</template>
