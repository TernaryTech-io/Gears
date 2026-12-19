<script setup lang="ts">
// gears login --device (Authentication plan, AU8): for a machine with no browser, the CLI shows a
// code and this page's address. Someone signed in here (by any method) enters the code and
// allows it, and the CLI, which is asking every few seconds, gets its token.
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, errorText, type CliDeviceRequest } from '../api'
import AuthCard from '../components/AuthCard.vue'
import { session } from '../session'

const route = useRoute()
const code = ref(typeof route.query.code === 'string' ? route.query.code : '')
const request = ref<CliDeviceRequest | null>(null)
const error = ref('')
const busy = ref(false)
const done = ref<'allowed' | 'denied' | null>(null)
/** In another page's frame, a click on Allow could be someone else's: never offer it there. */
const framed = window.top !== window.self

async function find() {
  busy.value = true
  error.value = ''
  try {
    request.value = await api.cliDevice(code.value.trim())
  } catch (e) {
    error.value = errorText(e, 'That code couldn\'t be checked.')
  } finally {
    busy.value = false
  }
}

async function decide(deny: boolean) {
  if (!request.value) return
  busy.value = true
  error.value = ''
  try {
    await api.decideCliDevice(request.value.userCode, deny)
    done.value = deny ? 'denied' : 'allowed'
  } catch (e) {
    error.value = errorText(e, 'The CLI couldn\'t be signed in.')
  } finally {
    busy.value = false
  }
}

onMounted(() => {
  if (code.value.trim()) find()
})
</script>

<template>
  <AuthCard title="Sign in the Gears CLI" :subtitle="session.user ? `As ${session.user.name} (${session.user.email})` : undefined">
    <div class="vstack gap-3">
      <TAlert v-if="framed" color="error" title="Open this page on its own." description="It can't be used inside another page." class="mb-0" />
      <template v-else>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <template v-if="done">
        <TAlert v-if="done === 'allowed'" color="success" icon="check" title="The CLI is signed in."
          description="Go back to the terminal: it carries on in a few seconds. You can close this tab." class="mb-0" />
        <p v-else class="mb-0">Refused: the CLI isn't signed in. You can close this tab.</p>
      </template>
      <template v-else-if="request">
        <p class="mb-0"><strong>{{ request.name }}</strong> asks for a personal access token, to work with your projects as you.</p>
        <TAlert color="warning" title="Allow it only if you ran gears login yourself and it showed this code."
          description="Someone who gives you a code to enter here would get your access." class="mb-0" />
        <div class="btn-list">
          <TButton icon="check" label="Allow" :loading="busy" @click="decide(false)" />
          <TButton color="neutral" label="Refuse" :disabled="busy" @click="decide(true)" />
        </div>
      </template>
      <form v-else class="vstack gap-3" @submit.prevent="find">
        <TFormField label="The code gears login shows" required class="mb-0">
          <TInput v-model="code" class="font-monospace text-uppercase" placeholder="BCDF-GHJK" autocomplete="off" aria-label="Code" required />
        </TFormField>
        <div><TButton type="submit" label="Continue" :loading="busy" /></div>
      </form>
      </template>
    </div>
  </AuthCard>
</template>
