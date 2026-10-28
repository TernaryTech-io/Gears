<script setup lang="ts">
// First-run setup as a two-step wizard: name the instance, then activate it with a Ternary account
// (which becomes the first admin) or an offline license file.
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { StepperItem, TabsItem } from '@nuxt/ui'
import { api, errorText, type Device, type Poll } from '../api'
import AuthCard from '../components/AuthCard.vue'
import DeviceSignIn from '../components/DeviceSignIn.vue'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()

const steps: StepperItem[] = [
  { title: 'Instance', description: 'Setup code and name', icon: 'i-lucide-server' },
  { title: 'Activate', description: 'License and first admin', icon: 'i-lucide-badge-check' }
]
const step = ref(0)
const modes: TabsItem[] = [
  { label: 'Ternary account', value: 'ternary', icon: 'i-lucide-key-round' },
  { label: 'Offline license', value: 'offline', icon: 'i-lucide-file-badge' }
]

const setupCode = ref(typeof route.query.code === 'string' ? route.query.code : '')
const instanceName = ref('Gears')
const mode = ref<string>('ternary')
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
    error.value = errorText(e, 'Activation failed to start.')
  } finally {
    busy.value = false
  }
}

const poll = () => api.completeActivation(setupCode.value, device.value!.deviceCode)

function failed(message: string) {
  error.value = message
  device.value = null
}

async function finished(result: Poll) {
  session.user = result.user
  session.setupComplete = true
  await loadLicense()
  router.push({ name: 'projects' })
}

async function readFile(files: File | File[] | null | undefined) {
  const file = Array.isArray(files) ? files[0] : files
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
    error.value = errorText(e, 'Activation failed.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <AuthCard wide title="Set up Gears" subtitle="Activate this instance and create the first admin.">
    <template #above>
      <UCard class="mb-4">
        <UStepper v-model="step" :items="steps" disabled class="w-full" />
      </UCard>
    </template>

    <div class="flex flex-col gap-5">
      <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />

      <form v-if="step === 0" class="flex flex-col gap-5" @submit.prevent="step = 1">
        <UFormField label="Setup code" help="Printed in the server's log with the setup link." required>
          <UInput v-model="setupCode" autocomplete="off" required class="w-full" :ui="{ base: 'font-mono' }" />
        </UFormField>
        <UFormField label="Instance name" help="Shown in the Studio and on your Ternary account." required>
          <UInput v-model="instanceName" required class="w-full" />
        </UFormField>
        <div class="flex justify-end">
          <UButton type="submit" trailing-icon="i-lucide-arrow-right" :disabled="!setupCode || !instanceName">Next</UButton>
        </div>
      </form>

      <template v-else-if="!device">
        <UTabs v-model="mode" :items="modes" :content="false" class="w-full" />

        <div v-if="mode === 'ternary'" class="flex flex-col gap-4">
          <p class="text-sm text-muted">Sign in with your Ternary account. Its organization's license activates this instance, and you become its first admin.</p>
          <div class="flex justify-between">
            <UButton color="neutral" variant="outline" icon="i-lucide-arrow-left" @click="step = 0">Back</UButton>
            <UButton icon="i-lucide-key-round" :loading="busy" @click="start">Sign in with Ternary</UButton>
          </div>
        </div>

        <form v-else class="flex flex-col gap-4" @submit.prevent="activateOffline">
          <p class="text-sm text-muted">For servers without internet access. Download an offline license from the Ternary portal.</p>
          <UFormField label="License file" required>
            <div class="flex flex-col gap-2">
              <UFileUpload accept=".ternary-license,.txt" label="Drop the license file here" layout="list" class="w-full"
                @update:model-value="readFile" />
              <UTextarea v-model="offline.license" placeholder="…or paste the license here" :rows="3" required class="w-full"
                :ui="{ base: 'font-mono text-xs' }" />
            </div>
          </UFormField>
          <div class="grid gap-4 sm:grid-cols-2">
            <UFormField label="Admin email" required>
              <UInput v-model="offline.email" type="email" autocomplete="email" required class="w-full" />
            </UFormField>
            <UFormField label="Admin name" required>
              <UInput v-model="offline.name" autocomplete="name" required class="w-full" />
            </UFormField>
          </div>
          <UFormField label="Password" help="At least 12 characters." required>
            <UInput v-model="offline.password" type="password" autocomplete="new-password" minlength="12" required class="w-full" />
          </UFormField>
          <div class="flex justify-between">
            <UButton color="neutral" variant="outline" icon="i-lucide-arrow-left" @click="step = 0">Back</UButton>
            <UButton type="submit" :loading="busy">Activate</UButton>
          </div>
        </form>
      </template>

      <DeviceSignIn v-else :device="device" :dev-mode="devMode"
        :poll="poll"
        @done="finished" @failed="failed" />
    </div>
  </AuthCard>
</template>
