<script setup lang="ts">
// First-run setup as a three-step wizard: name the instance, create the first admin (always with a
// password: the break-glass account), then activate the license with a Ternary account or an
// offline license file. The Ternary account only activates; it doesn't sign anyone in.
import { onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { StepItem, TabItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type Device, type Poll } from '../api'
import AuthCard from '../components/AuthCard.vue'
import DeviceSignIn from '../components/DeviceSignIn.vue'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()

const steps: StepItem[] = [
  { title: 'Instance', description: 'Setup code and name' },
  { title: 'Admin', description: 'The first admin' },
  { title: 'Activate', description: 'The license' }
]
const step = ref(0)
const modes: TabItem[] = [
  { label: 'Ternary account', value: 'ternary', icon: 'key' },
  { label: 'Offline license', value: 'offline', icon: 'file-certificate' }
]

const setupCode = ref(typeof route.query.code === 'string' ? route.query.code : '')
const instanceName = ref('Gears')
const mode = ref('ternary')
const devMode = ref(false)
const device = ref<Device | null>(null)
const error = ref('')
const busy = ref(false)

const admin = ref({ email: '', name: '', password: '' })
const confirm = ref('')
const offline = ref({ license: '' })
const licenseFile = ref<File | null>(null)

onMounted(async () => {
  const state = await api.setupState()
  devMode.value = state.mode === 'Dev'
})

function adminDone() {
  error.value = confirm.value === admin.value.password ? '' : "The passwords don't match."
  if (!error.value) step.value = 2
}

async function start() {
  error.value = ''
  busy.value = true
  try {
    device.value = await api.startActivation({ setupCode: setupCode.value, instanceName: instanceName.value, ...admin.value })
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

// A chosen license file fills in the text box.
watch(licenseFile, async file => {
  if (file) offline.value.license = (await file.text()).trim()
})

async function activateOffline() {
  error.value = ''
  busy.value = true
  try {
    session.user = await api.offlineSetup({ setupCode: setupCode.value, instanceName: instanceName.value, license: offline.value.license, ...admin.value })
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
      <TCard class="mb-3">
        <TSteps :model-value="step" :items="steps" @update:model-value="value => { if (!device && value < step) step = value }" />
      </TCard>
    </template>

    <div class="vstack gap-4">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <form v-if="step === 0" class="vstack gap-3" @submit.prevent="step = 1">
        <TFormField label="Setup code" description="Printed in the server's log with the setup link." required>
          <TInput v-model="setupCode" autocomplete="off" required class="font-monospace" />
        </TFormField>
        <TFormField label="Instance name" description="Shown in the Studio and on your Ternary account." required>
          <TInput v-model="instanceName" required />
        </TFormField>
        <div class="d-flex justify-content-end">
          <TButton type="submit" trailing-icon="arrow-right" :disabled="!setupCode || !instanceName" label="Next" />
        </div>
      </form>

      <form v-else-if="step === 1" class="vstack gap-3" @submit.prevent="adminDone">
        <p class="text-secondary mb-0">The first admin signs in with this email and password, whatever other sign-in is set up later. Keep the password somewhere safe.</p>
        <div class="row g-3">
          <div class="col-sm-6">
            <TFormField label="Admin email" required>
              <TInput v-model="admin.email" type="email" autocomplete="email" required />
            </TFormField>
          </div>
          <div class="col-sm-6">
            <TFormField label="Admin name" required>
              <TInput v-model="admin.name" autocomplete="name" required />
            </TFormField>
          </div>
        </div>
        <div class="row g-3">
          <div class="col-sm-6">
            <TFormField label="Password" description="At least 12 characters." required>
              <TInput v-model="admin.password" type="password" autocomplete="new-password" minlength="12" required />
            </TFormField>
          </div>
          <div class="col-sm-6">
            <TFormField label="Confirm" required>
              <TInput v-model="confirm" type="password" autocomplete="new-password" required />
            </TFormField>
          </div>
        </div>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton type="submit" trailing-icon="arrow-right" label="Next" />
        </div>
      </form>

      <template v-else-if="!device">
        <TTabs v-model="mode" :items="modes" variant="segmented" />

        <div v-if="mode === 'ternary'" class="vstack gap-3">
          <p class="text-secondary mb-0">Sign in with your Ternary account. Its organization's license activates this instance. The account is used only for the license, not to sign in to Gears.</p>
          <div class="d-flex justify-content-between">
            <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
            <TButton icon="key" :loading="busy" label="Sign in with Ternary" @click="start" />
          </div>
        </div>

        <form v-else class="vstack gap-3" @submit.prevent="activateOffline">
          <p class="text-secondary mb-0">For servers without internet access. Download an offline license from the Ternary portal.</p>
          <TFormField label="License file" required>
            <div class="vstack gap-2">
              <TFileUpload v-model="licenseFile" accept=".ternary-license,.txt" label="Drop the license file here" />
              <TTextarea v-model="offline.license" placeholder="…or paste the license here" :rows="3" required class="font-monospace small"
                aria-label="License text" />
            </div>
          </TFormField>
          <div class="d-flex justify-content-between">
            <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
            <TButton type="submit" :loading="busy" label="Activate" />
          </div>
        </form>
      </template>

      <DeviceSignIn v-else :device="device" :dev-mode="devMode"
        :poll="poll"
        @done="finished" @failed="failed" />
    </div>
  </AuthCard>
</template>
