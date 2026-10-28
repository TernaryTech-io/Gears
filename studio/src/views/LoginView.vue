<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, ApiError, type Device, type Poll } from '../api'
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
    error.value = e instanceof ApiError ? e.message : 'Sign-in failed.'
  } finally {
    busy.value = false
  }
}

async function ternary() {
  error.value = ''
  try {
    device.value = await api.startTernarySignIn()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Sign-in failed to start.'
  }
}

async function ternaryDone(result: Poll) {
  session.user = result.user
  await signedIn()
}
</script>

<template>
  <AuthCard title="Sign in">
    <div class="stack">
      <div v-if="error" class="alert error" role="alert">{{ error }}</div>
      <form v-if="!device" class="stack" @submit.prevent="login">
        <label class="field"><span>Email</span><input v-model="email" type="email" autocomplete="username" required autofocus /></label>
        <label class="field"><span>Password</span><input v-model="password" type="password" autocomplete="current-password" required /></label>
        <button class="btn primary" type="submit" :disabled="busy">Sign in</button>
        <button class="btn" type="button" @click="ternary">Sign in with Ternary</button>
      </form>
      <DeviceSignIn v-else :device="device" :dev-mode="device.verificationUri.startsWith('about:')"
        :poll="() => api.completeTernarySignIn(device!.deviceCode)"
        @done="ternaryDone" @failed="message => { error = message; device = null }" />
    </div>
  </AuthCard>
</template>
