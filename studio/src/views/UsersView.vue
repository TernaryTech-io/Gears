<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { api, ApiError, type User } from '../api'
import Icon from '../components/Icon.vue'
import { loadLicense, session } from '../session'

const users = ref<User[]>([])
const error = ref('')
const notice = ref('')
const dialog = ref<HTMLDialogElement>()
const form = ref({ email: '', name: '', password: '', isAdmin: false })
const formError = ref('')

const seatLabel = { None: 'Viewer', Editor: 'Editor seat', Builder: 'Builder seat' } as const

async function load() {
  try {
    users.value = await api.users()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Users could not be loaded.'
  }
}
onMounted(load)

async function run(action: () => Promise<unknown>, success?: string) {
  error.value = ''
  notice.value = ''
  try {
    await action()
    if (success) notice.value = success
    await load()
    await loadLicense()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'That didn’t work.'
  }
}

function open() {
  form.value = { email: '', name: '', password: '', isAdmin: false }
  formError.value = ''
  dialog.value?.showModal()
}

async function create() {
  formError.value = ''
  try {
    await api.createUser({ ...form.value, password: form.value.password || null })
    dialog.value?.close()
    notice.value = form.value.password ? `Created. ${form.value.email} must change the password at first sign-in.` : `Created ${form.value.email}.`
    await load()
    await loadLicense()
  } catch (e) {
    formError.value = e instanceof ApiError ? e.message : 'The user could not be created.'
  }
}

const toggleAdmin = (user: User) => run(() => api.updateUser(user.id, { isAdmin: !user.isAdmin }))
const toggleDisabled = (user: User) => run(() => api.updateUser(user.id, { disabled: !user.disabled }))
const reset = (user: User) => run(async () => {
  const { temporaryPassword } = await api.resetPassword(user.id)
  notice.value = `Temporary password for ${user.email}: ${temporaryPassword}. Share it securely; they must change it at sign-in.`
})
</script>

<template>
  <div class="page-header">
    <div>
      <h1>Users</h1>
      <p class="muted">Seats are counted from project roles. Admins always take a builder seat.</p>
    </div>
    <button class="btn primary" type="button" @click="open"><Icon name="plus" /> New user</button>
  </div>
  <div v-if="error" class="alert error" role="alert">{{ error }}</div>
  <div v-if="notice" class="alert success" role="status">{{ notice }}</div>

  <div class="card table-wrap">
    <table>
      <thead><tr><th>Name</th><th>Email</th><th>Seat</th><th>Sign-in</th><th></th></tr></thead>
      <tbody>
        <tr v-for="user in users" :key="user.id" :class="{ disabled: user.disabled }">
          <td>
            {{ user.name }}
            <span v-if="user.isAdmin" class="badge primary">Admin</span>
            <span v-if="user.disabled" class="badge danger">Disabled</span>
          </td>
          <td class="muted">{{ user.email }}</td>
          <td>{{ seatLabel[user.seat] }}</td>
          <td class="muted">{{ [user.hasPassword ? 'password' : null, ...user.externalLogins].filter(Boolean).join(', ') }}</td>
          <td class="actions">
            <template v-if="user.id !== session.user?.id">
              <button class="btn small" type="button" @click="toggleAdmin(user)">{{ user.isAdmin ? 'Remove admin' : 'Make admin' }}</button>
              <button class="btn small" type="button" @click="reset(user)">Reset password</button>
              <button class="btn small" :class="{ danger: !user.disabled }" type="button" @click="toggleDisabled(user)">
                {{ user.disabled ? 'Enable' : 'Disable' }}
              </button>
            </template>
            <span v-else class="muted">You</span>
          </td>
        </tr>
      </tbody>
    </table>
  </div>

  <dialog ref="dialog" aria-labelledby="new-user-title">
    <form class="stack" @submit.prevent="create">
      <h2 id="new-user-title">New user</h2>
      <div v-if="formError" class="alert error" role="alert">{{ formError }}</div>
      <label class="field"><span>Email</span><input v-model="form.email" type="email" required autofocus /></label>
      <label class="field"><span>Name</span><input v-model="form.name" required /></label>
      <label class="field">
        <span>Temporary password</span>
        <input v-model="form.password" type="text" minlength="12" autocomplete="off" />
        <div class="hint">At least 12 characters; they change it at first sign-in. Leave empty for a user who signs in with a Ternary account.</div>
      </label>
      <label class="row"><input v-model="form.isAdmin" type="checkbox" class="check" /> Instance admin (takes a builder seat)</label>
      <div class="row">
        <button class="btn primary" type="submit">Create</button>
        <button class="btn" type="button" @click="dialog?.close()">Cancel</button>
      </div>
    </form>
  </dialog>
</template>

<style scoped>
.actions { display: flex; gap: 6px; justify-content: flex-end; flex-wrap: wrap; }
tr.disabled td { opacity: 0.6; }
.check { width: auto; }
</style>
