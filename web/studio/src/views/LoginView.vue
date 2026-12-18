<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorText, type Device, type Poll } from '../api'
import AuthCard from '../components/AuthCard.vue'
import DeviceSignIn from '../components/DeviceSignIn.vue'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()

const email = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)
const device = ref<Device | null>(null)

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

async function ternary() {
  error.value = ''
  try {
    device.value = await api.startTernarySignIn()
  } catch (e) {
    error.value = errorText(e, 'Sign-in failed to start.')
  }
}

const poll = () => api.completeTernarySignIn(device.value!.deviceCode)

function ternaryFailed(message: string) {
  error.value = message
  device.value = null
}

async function ternaryDone(result: Poll) {
  session.user = result.user
  await signedIn()
}
</script>

<template>
  <AuthCard title="Sign in" subtitle="Welcome back. Sign in to design and build your apps.">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <form v-if="!device" class="vstack gap-3" @submit.prevent="login">
        <TFormField label="Email" required>
          <TInput v-model="email" type="email" autocomplete="username" required autofocus />
        </TFormField>
        <TFormField label="Password" required>
          <TInput v-model="password" type="password" autocomplete="current-password" required />
        </TFormField>
        <TButton type="submit" block :loading="busy" label="Sign in" />
        <TSeparator label="or" />
        <TButton color="neutral" block icon="key" label="Sign in with Ternary" @click="ternary" />
      </form>
      <DeviceSignIn v-else :device="device" :dev-mode="device.verificationUri.startsWith('about:')"
        :poll="poll"
        @done="ternaryDone" @failed="ternaryFailed" />
    </div>
  </AuthCard>
</template>
