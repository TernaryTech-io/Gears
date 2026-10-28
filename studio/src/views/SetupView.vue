<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, ApiError, type Device, type Poll } from '../api'
import AuthCard from '../components/AuthCard.vue'
import DeviceSignIn from '../components/DeviceSignIn.vue'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()

const setupCode = ref(typeof route.query.code === 'string' ? route.query.code : '')
const instanceName = ref('Gears')
const mode = ref<'ternary' | 'offline'>('ternary')
const devMode = ref(false)
const device = ref<Device | null>(null)
const error = ref('')
const busy = ref(false)

const offline = ref({ license: '', email: '', name: '', password: '' })

onMounted(async () => {
  const state = await api.setupState()
  devMode.value = state.mode === 'Dev'
})

async function start() {
  error.value = ''
  busy.value = true
  try {
    device.value = await api.startActivation(setupCode.value, instanceName.value)
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Activation failed to start.'
  } finally {
    busy.value = false
  }
}

async function finished(result: Poll) {
  session.user = result.user
  session.setupComplete = true
  await loadLicense()
  router.push({ name: 'projects' })
}

async function readFile(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  if (file) offline.value.license = (await file.text()).trim()
}

async function activateOffline() {
  error.value = ''
  busy.value = true
  try {
    session.user = await api.offlineSetup({ setupCode: setupCode.value, instanceName: instanceName.value, ...offline.value })
    session.setupComplete = true
    await loadLicense()
    router.push({ name: 'projects' })
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Activation failed.'
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <AuthCard title="Set up Gears" subtitle="Activate this instance and create the first admin.">
    <div class="stack">
      <div v-if="error" class="alert error" role="alert">{{ error }}</div>

      <template v-if="!device">
        <label class="field">
          <span>Setup code</span>
          <input v-model="setupCode" class="mono" autocomplete="off" required />
          <div class="hint">Printed in the server's log with the setup link.</div>
        </label>
        <label class="field">
          <span>Instance name</span>
          <input v-model="instanceName" required />
        </label>

        <div class="row tabs" role="tablist">
          <button type="button" class="btn small" :class="{ primary: mode === 'ternary' }" role="tab"
            :aria-selected="mode === 'ternary'" @click="mode = 'ternary'">Ternary account</button>
          <button type="button" class="btn small" :class="{ primary: mode === 'offline' }" role="tab"
            :aria-selected="mode === 'offline'" @click="mode = 'offline'">Offline license</button>
        </div>

        <template v-if="mode === 'ternary'">
          <p class="muted">Sign in with your Ternary account. Its organization's license activates this instance, and you become its first admin.</p>
          <button class="btn primary" type="button" :disabled="busy || !setupCode" @click="start">Sign in with Ternary</button>
        </template>

        <form v-else class="stack" @submit.prevent="activateOffline">
          <p class="muted">For servers without internet access. Download an offline license from the Ternary portal.</p>
          <label class="field">
            <span>License file</span>
            <input type="file" accept=".ternary-license,.txt" @change="readFile" />
            <textarea v-model="offline.license" placeholder="…or paste the license here" required />
          </label>
          <label class="field"><span>Admin email</span><input v-model="offline.email" type="email" autocomplete="email" required /></label>
          <label class="field"><span>Admin name</span><input v-model="offline.name" autocomplete="name" required /></label>
          <label class="field">
            <span>Password</span>
            <input v-model="offline.password" type="password" autocomplete="new-password" minlength="12" required />
            <div class="hint">At least 12 characters.</div>
          </label>
          <button class="btn primary" type="submit" :disabled="busy || !setupCode">Activate</button>
        </form>
      </template>

      <DeviceSignIn v-else :device="device" :dev-mode="devMode"
        :poll="() => api.completeActivation(setupCode, device!.deviceCode)"
        @done="finished" @failed="message => { error = message; device = null }" />
    </div>
  </AuthCard>
</template>
