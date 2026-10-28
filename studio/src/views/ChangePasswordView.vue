<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AuthCard from '../components/AuthCard.vue'
import { loadSession, session, signOut } from '../session'

const router = useRouter()
const current = ref('')
const next = ref('')
const confirm = ref('')
const error = ref('')
const busy = ref(false)
const forced = computed(() => session.user?.mustChangePassword === true)
const needsCurrent = computed(() => session.user?.hasPassword !== false)

async function save() {
  error.value = ''
  if (next.value !== confirm.value) {
    error.value = "The new passwords don't match."
    return
  }
  busy.value = true
  try {
    await api.changePassword(needsCurrent.value ? current.value : null, next.value)
    await loadSession()
    router.push({ name: 'projects' })
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The password could not be changed.'
  } finally {
    busy.value = false
  }
}

async function cancel() {
  if (forced.value) {
    await signOut()
    router.push({ name: 'login' })
  } else {
    router.back()
  }
}
</script>

<template>
  <AuthCard title="Change your password"
    :subtitle="forced ? 'Your password is temporary. Choose your own to continue.' : undefined">
    <form class="stack" @submit.prevent="save">
      <div v-if="error" class="alert error" role="alert">{{ error }}</div>
      <label v-if="needsCurrent" class="field">
        <span>Current password</span>
        <input v-model="current" type="password" autocomplete="current-password" required />
      </label>
      <label class="field">
        <span>New password</span>
        <input v-model="next" type="password" autocomplete="new-password" minlength="12" required />
        <div class="hint">At least 12 characters.</div>
      </label>
      <label class="field"><span>Confirm</span><input v-model="confirm" type="password" autocomplete="new-password" required /></label>
      <div class="row">
        <button class="btn primary" type="submit" :disabled="busy">Save</button>
        <button class="btn" type="button" @click="cancel">{{ forced ? 'Sign out' : 'Cancel' }}</button>
      </div>
    </form>
  </AuthCard>
</template>
