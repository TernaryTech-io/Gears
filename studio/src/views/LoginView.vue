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
  await loadLicense()
  const next = typeof route.query.next === 'string' && route.query.next.startsWith('/') ? route.query.next : '/projects'
  router.push(session.user?.mustChangePassword ? { name: 'change-password' } : next)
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
    <div class="flex flex-col gap-4">
      <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
      <form v-if="!device" class="flex flex-col gap-4" @submit.prevent="login">
        <UFormField label="Email" required>
          <UInput v-model="email" type="email" autocomplete="username" required autofocus class="w-full" />
        </UFormField>
        <UFormField label="Password" required>
          <UInput v-model="password" type="password" autocomplete="current-password" required class="w-full" />
        </UFormField>
        <UButton type="submit" block :loading="busy">Sign in</UButton>
        <USeparator label="or" />
        <UButton color="neutral" variant="outline" block icon="i-lucide-key-round" @click="ternary">Sign in with Ternary</UButton>
      </form>
      <DeviceSignIn v-else :device="device" :dev-mode="device.verificationUri.startsWith('about:')"
        :poll="poll"
        @done="ternaryDone" @failed="ternaryFailed" />
    </div>
  </AuthCard>
</template>
