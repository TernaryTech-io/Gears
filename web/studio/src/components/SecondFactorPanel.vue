<script setup lang="ts">
// Your second factor on Account (AU10): an authenticator's code after your password. Turning it
// off needs your password; new recovery codes need a code. Signing in through an identity
// provider uses that provider's own multi-factor sign-in instead.
import { onMounted, ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type SecondFactorStatus } from '../api'
import { loadSession } from '../session'
import RecoveryCodes from './RecoveryCodes.vue'
import SecondFactorSetup from './SecondFactorSetup.vue'

const toast = useToast()
const status = ref<SecondFactorStatus | null>(null)
const error = ref('')
const settingUp = ref(false)
// Asking for a code (new recovery codes) or the password (turning it off).
const asking = ref<'codes' | 'off' | null>(null)
const answer = ref('')
const busy = ref(false)
const codes = ref<string[] | null>(null)

async function load() {
  try {
    status.value = await api.secondFactor()
  } catch (e) {
    error.value = errorText(e, 'Your second factor couldn\'t be read.')
  }
}
onMounted(load)

async function setUp() {
  settingUp.value = false
  toast.add({ title: 'Second factor on.', color: 'success', icon: 'shield-check' })
  await Promise.all([load(), loadSession()])
}

function ask(what: 'codes' | 'off') {
  asking.value = what
  answer.value = ''
  error.value = ''
  codes.value = null
}

async function submit() {
  error.value = ''
  busy.value = true
  try {
    if (asking.value === 'codes') {
      codes.value = (await api.renewRecoveryCodes(answer.value.trim())).recoveryCodes
    } else {
      status.value = await api.disableSecondFactor(answer.value)
      toast.add({ title: 'Second factor off.', color: 'success', icon: 'check' })
      await loadSession()
    }
    asking.value = null
  } catch (e) {
    error.value = errorText(e, asking.value === 'codes' ? 'That code isn\'t right.' : 'That password isn\'t right.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TCard v-if="status" title="Second factor" data-testid="second-factor-panel">
    <template #actions>
      <TBadge v-if="status.enabled" color="success" label="On" />
      <TBadge v-else-if="status.required" color="warning" label="Required" />
    </template>
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <p v-if="!status.canUse" class="text-secondary mb-0">
        You sign in through an identity provider: its multi-factor sign-in protects you. Set a password to use an authenticator here too.
      </p>

      <SecondFactorSetup v-else-if="settingUp" @done="setUp" @cancel="settingUp = false" />

      <template v-else-if="!status.enabled">
        <p class="text-secondary mb-0">After your password, ask for a code from an authenticator app on your phone.</p>
        <div><TButton icon="shield-lock" label="Set up an authenticator" data-testid="second-factor-start" @click="settingUp = true" /></div>
      </template>

      <template v-else>
        <div class="datagrid">
          <div class="datagrid-item">
            <div class="datagrid-title">Since</div>
            <div class="datagrid-content">{{ formatDate(status.enabledAt) }}</div>
          </div>
          <div class="datagrid-item">
            <div class="datagrid-title">Recovery codes left</div>
            <div class="datagrid-content" :class="{ 'text-warning': status.recoveryCodesLeft < 3 }">{{ status.recoveryCodesLeft }}</div>
          </div>
        </div>

        <RecoveryCodes v-if="codes" :codes="codes" />

        <form v-if="asking" class="d-flex align-items-end gap-2" @submit.prevent="submit">
          <TFormField :label="asking === 'codes' ? 'A code from your authenticator' : 'Your password'" required class="flex-fill">
            <TInput v-if="asking === 'codes'" v-model="answer" inputmode="numeric" autocomplete="one-time-code" maxlength="7" required autofocus />
            <TInput v-else v-model="answer" type="password" autocomplete="current-password" required autofocus />
          </TFormField>
          <TButton type="submit" :loading="busy" :color="asking === 'off' ? 'error' : undefined" :label="asking === 'codes' ? 'New codes' : 'Turn off'" />
          <TButton color="neutral" label="Cancel" @click="asking = null" />
        </form>
        <div v-else class="btn-list">
          <TButton variant="outline" color="neutral" icon="refresh" label="New recovery codes" @click="ask('codes')" />
          <TButton variant="outline" color="error" icon="shield-off" label="Turn off" :disabled="status.required"
            :title="status.required ? 'Break-glass admins need one here. An admin can stop requiring it in Settings › Sign-in.' : undefined"
            data-testid="second-factor-off" @click="ask('off')" />
        </div>
      </template>
    </div>
  </TCard>
</template>
