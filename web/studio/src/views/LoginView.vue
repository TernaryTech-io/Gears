<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorText } from '../api'
import AuthCard from '../components/AuthCard.vue'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()
const email = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)
// No admin has a password (an instance set up when Ternary accounts signed in): say where the way in is.
const recovery = ref(false)

onMounted(async () => {
  recovery.value = (await api.setupState().catch(() => ({ recovery: false }))).recovery === true
})

async function signedIn() {
  // With a temporary password only the password change answers; the license loads after it.
  if (session.user?.mustChangePassword) {
    await router.push({ name: 'change-password' })
    return
  }
  await loadLicense()
  const next = typeof route.query.next === 'string' && route.query.next.startsWith('/') ? route.query.next : '/projects'
  await router.push(next)
}

async function login() {
  error.value = ''
  busy.value = true
  try {
    session.user = await api.login(email.value, password.value)
    await signedIn()
  } catch (e) {
    error.value = errorText(e, 'Sign-in failed.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <AuthCard title="Sign in" subtitle="Welcome back. Sign in to design and build your apps.">
    <form class="vstack gap-3" @submit.prevent="login">
      <TAlert v-if="recovery" color="warning" title="No admin has a password yet."
        description="Open the recovery link from the server's log to set one." class="mb-0" />
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField label="Email" required>
        <TInput v-model="email" type="email" autocomplete="username" required autofocus />
      </TFormField>
      <TFormField label="Password" required>
        <TInput v-model="password" type="password" autocomplete="current-password" required />
      </TFormField>
      <TButton type="submit" block :loading="busy" label="Sign in" />
    </form>
  </AuthCard>
</template>
