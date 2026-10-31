<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, errorText } from '../api'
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
    error.value = errorText(e, 'The password could not be changed.')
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
    <form class="vstack gap-3" @submit.prevent="save">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField v-if="needsCurrent" label="Current password" required>
        <TInput v-model="current" type="password" autocomplete="current-password" required />
      </TFormField>
      <TFormField label="New password" description="At least 12 characters." required>
        <TInput v-model="next" type="password" autocomplete="new-password" minlength="12" required />
      </TFormField>
      <TFormField label="Confirm" required>
        <TInput v-model="confirm" type="password" autocomplete="new-password" required />
      </TFormField>
      <div class="btn-list">
        <TButton type="submit" :loading="busy" label="Save" />
        <TButton color="neutral" :label="forced ? 'Sign out' : 'Cancel'" @click="cancel" />
      </div>
    </form>
  </AuthCard>
</template>
