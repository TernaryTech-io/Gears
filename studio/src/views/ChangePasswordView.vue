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
    <form class="flex flex-col gap-4" @submit.prevent="save">
      <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
      <UFormField v-if="needsCurrent" label="Current password" required>
        <UInput v-model="current" type="password" autocomplete="current-password" required class="w-full" />
      </UFormField>
      <UFormField label="New password" help="At least 12 characters." required>
        <UInput v-model="next" type="password" autocomplete="new-password" minlength="12" required class="w-full" />
      </UFormField>
      <UFormField label="Confirm" required>
        <UInput v-model="confirm" type="password" autocomplete="new-password" required class="w-full" />
      </UFormField>
      <div class="flex gap-2">
        <UButton type="submit" :loading="busy">Save</UButton>
        <UButton color="neutral" variant="outline" @click="cancel">{{ forced ? 'Sign out' : 'Cancel' }}</UButton>
      </div>
    </form>
  </AuthCard>
</template>
