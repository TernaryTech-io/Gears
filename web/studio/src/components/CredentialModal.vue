<script setup lang="ts">
// A credential in the environment's Vault: one secret holding the fields of its shape (an S3
// access key, a user name and password, a connector's own), as JSON. The form is the shape's:
// secret fields are hidden as they're typed and never come back, so one left empty keeps its
// value. Test tries to sign in with what's saved (on the server for Gears' own and the shipped
// connectors, through the environment's running Worker for the project's own). An OAuth 2
// sign-in credential also Connects: someone signs in at the provider in a pop-up, Gears keeps
// the token with the credential, and the server refreshes it.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, shapeKeys, type CredentialShape, type CredentialTestResult, type EnvironmentConnectors, type OAuth2Message, type OAuth2Status } from '../api'
import { environmentName, session } from '../session'

// `suggested`: a new one's name and shape to start with (an import's needs, Project-Export-Plan step 4).
const props = defineProps<{ projectId: string; name: string | null; suggested?: { name: string; shape?: string | null } | null }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [name: string] }>()
const toast = useToast()

const known = ref<EnvironmentConnectors | null>(null)
const loading = ref(false)
const error = ref('')
const form = ref({ name: '', description: '', shape: '' })
const values = ref<Record<string, unknown>>({})
const secretsSet = ref<string[]>([])
const saving = ref(false)
const testing = ref(false)
const result = ref<CredentialTestResult | null>(null)
// The name it's saved under: the one it was opened with, or the new one once it's first saved (it's then edited, not added).
const saved = ref<string | null>(null)
// An OAuth 2 sign-in's state, and the address the provider sends people back to.
const signIn = ref<OAuth2Status | null>(null)
const redirectUri = ref<string | null>(null)
const connecting = ref(false)
const refreshing = ref(false)

/** Every shape the environment knows, each with the connector it's from. */
const shapes = computed(() => {
  const all: { shape: CredentialShape; from: string }[] = (known.value?.shapes ?? []).map(shape => ({ shape, from: 'Gears' }))
  for (const connector of known.value?.connectors ?? [])
    for (const shape of connector.credentials)
      all.push({ shape, from: connector.name })
  return all
})
const shapeItems = computed(() => [
  { label: 'Pick what it signs in to', value: '' },
  ...shapes.value.map(s => ({ label: s.shape.name, value: s.shape.key, description: s.from, icon: s.from === 'Gears' ? 'key' : 'plug-connected' }))
])
const shape = computed(() => shapes.value.find(s => s.shape.key === form.value.shape)?.shape ?? null)

async function load() {
  loading.value = true
  error.value = ''
  result.value = null
  connecting.value = false
  saved.value = props.name
  try {
    known.value = await api.connectors(props.projectId, session.environment)
    if (props.name) {
      const view = await api.credential(props.projectId, session.environment, props.name)
      form.value = { name: view.name, description: view.description ?? '', shape: view.shape }
      values.value = { ...view.values }
      secretsSet.value = view.secretsSet
      signIn.value = view.signIn ?? null
      redirectUri.value = view.redirectUri ?? null
    } else {
      form.value = { name: props.suggested?.name ?? '', description: '', shape: shapeKeys(props.suggested?.shape)[0] ?? '' }
      values.value = {}
      secretsSet.value = []
      signIn.value = null
      redirectUri.value = null
    }
  } catch (e) {
    error.value = errorText(e, 'The credential couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(open, value => { if (value) load() }, { immediate: true })

// A new shape: its fields start at their defaults.
watch(() => form.value.shape, (_key, before) => {
  if (!before || saved.value) return
  values.value = {}
})
watch(shape, s => {
  if (!s) return
  for (const f of s.fields)
    if (values.value[f.name] === undefined && f.default !== undefined && f.default !== null && !f.secret)
      values.value[f.name] = f.default
})

function fieldItems(options: string[] | null) {
  return (options ?? []).map(o => ({ label: o, value: o }))
}
const missing = computed(() => (shape.value?.fields ?? [])
  .filter(f => f.required && !(f.secret && secretsSet.value.includes(f.name)))
  .filter(f => values.value[f.name] === undefined || values.value[f.name] === null || values.value[f.name] === '')
  .map(f => f.label))
const canSave = computed(() => !!form.value.name.trim() && !!shape.value && !missing.value.length)
const isSignIn = computed(() => shape.value?.kind === 'OAuth2AuthorizationCode')
// Before it's saved the server hasn't said; the callback is on the address the Studio is at.
const callback = computed(() => redirectUri.value ?? `${window.location.origin}/api/oauth/callback`)
const when = (at: string | null) => at ? new Date(at).toLocaleString() : ''

async function save(quiet = false) {
  saving.value = true
  error.value = ''
  try {
    const name = form.value.name.trim()
    const view = await api.saveCredential(props.projectId, session.environment, name, form.value.description.trim() || null, form.value.shape, values.value)
    secretsSet.value = view.secretsSet
    saved.value = name
    // Secrets never come back: the fields hold what's saved without them.
    for (const f of shape.value?.fields ?? []) if (f.secret) delete values.value[f.name]
    emit('saved', name)
    if (!quiet)
      toast.add({ title: `${name} is saved.`, description: `In ${environmentName(session.environment)}'s vault.`, color: 'success', icon: 'check' })
    return true
  } catch (e) {
    error.value = errorText(e, 'The credential couldn\'t be saved.')
    return false
  } finally {
    saving.value = false
  }
}

/** Saves, then opens the provider's sign-in in a pop-up; the callback page posts back when it ends. */
async function connect() {
  result.value = null
  // Opened now, while the click still counts, so it isn't blocked; it's sent to the provider once the server says where.
  const popup = window.open('', 'gears-oauth', 'popup,width=520,height=700')
  if (!popup) {
    error.value = 'The sign-in window was blocked. Allow pop-ups for Gears, then Connect again.'
    return
  }
  connecting.value = true
  if (!await save(true)) {
    popup.close()
    connecting.value = false
    return
  }
  try {
    const start = await api.connectCredential(props.projectId, session.environment, form.value.name.trim())
    redirectUri.value = start.redirectUri
    popup.location.href = start.url
  } catch (e) {
    popup.close()
    connecting.value = false
    error.value = errorText(e, 'The sign-in couldn\'t start.')
  }
}

async function onMessage(event: MessageEvent) {
  if (event.origin !== window.location.origin) return
  await finished(event.data as OAuth2Message | undefined)
}

/** The callback page says how a sign-in ended: through the opener, or the channel when the provider cut the opener off. */
async function finished(data: OAuth2Message | undefined) {
  if (data?.type !== 'gears-oauth' || !saved.value) return
  if (data.name && data.name.toLowerCase() !== saved.value.toLowerCase()) return
  connecting.value = false
  result.value = { succeeded: data.succeeded, message: data.message }
  try {
    signIn.value = (await api.credential(props.projectId, session.environment, saved.value)).signIn ?? null
  } catch { /* the result says what happened */ }
}

/** Back in the Studio while a sign-in was open: it ended, or was given up; what the server has says which. */
async function onFocus() {
  if (!connecting.value || !saved.value) return
  connecting.value = false
  try {
    signIn.value = (await api.credential(props.projectId, session.environment, saved.value)).signIn ?? null
  } catch { /* Connect again says more */ }
}

// Google's sign-in (and others') sends Cross-Origin-Opener-Policy, which leaves the pop-up no opener to post to.
const channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('gears-oauth')
if (channel) channel.onmessage = event => finished(event.data as OAuth2Message | undefined)
window.addEventListener('message', onMessage)
window.addEventListener('focus', onFocus)
onBeforeUnmount(() => {
  window.removeEventListener('message', onMessage)
  window.removeEventListener('focus', onFocus)
  channel?.close()
})

async function disconnect() {
  if (!saved.value) return
  error.value = ''
  try {
    signIn.value = (await api.disconnectCredential(props.projectId, session.environment, saved.value)).signIn ?? null
    result.value = null
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be disconnected.')
  }
}

async function refresh() {
  if (!saved.value) return
  refreshing.value = true
  error.value = ''
  try {
    signIn.value = await api.refreshCredential(props.projectId, session.environment, saved.value)
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be refreshed.')
  } finally {
    refreshing.value = false
  }
}

async function saveAndTest() {
  result.value = null
  if (!await save(true)) return
  testing.value = true
  try {
    result.value = await api.testCredential(props.projectId, session.environment, form.value.name.trim())
    // What it learned goes in the fields left empty; Save keeps it (trusted on first use, as ssh asks once).
    for (const [name, value] of Object.entries(result.value.fill ?? {}))
      if (values.value[name] === undefined || values.value[name] === null || values.value[name] === '')
        values.value[name] = value
  } catch (e) {
    result.value = { succeeded: false, message: errorText(e, 'The test couldn\'t run.') }
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="saved ? `Edit ${saved}` : 'Add a credential'">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TSkeleton v-if="loading" :lines="4" />
      <template v-else>
        <TFormField label="Signs in to" description="The kind of credential: Gears' own, or a connector's.">
          <TSelect v-model="form.shape" :items="shapeItems" :disabled="!!saved" aria-label="Signs in to" />
        </TFormField>
        <p v-if="shape?.description" class="small text-secondary mb-0">{{ shape.description }}</p>
        <TFormField label="Name" description="What nodes and storages name it by. Letters, digits, dots, dashes, underscores and colons.">
          <TInput v-model="form.name" :disabled="!!saved" placeholder="Archive.S3" />
        </TFormField>
        <TFormField label="Description" description="What it's for. Promotion brings it to the next environment with the name.">
          <TInput v-model="form.description" placeholder="The archive bucket's access key" />
        </TFormField>
        <template v-if="shape">
          <template v-for="f in shape.fields" :key="f.name">
            <TSwitch v-if="f.type === 'boolean'" :model-value="!!values[f.name]" :label="f.label" :description="f.help ?? undefined"
              @update:model-value="v => values[f.name] = v" />
            <TFormField v-else :label="f.label" :required="f.required && !(f.secret && secretsSet.includes(f.name))"
              :description="f.secret && secretsSet.includes(f.name) ? 'Saved. Leave it empty to keep it.' : f.help ?? undefined">
              <TSelect v-if="f.type === 'choice'" :model-value="(values[f.name] as string | undefined) ?? ''" :items="fieldItems(f.options)" :aria-label="f.label"
                @update:model-value="v => values[f.name] = v" />
              <TInput v-else-if="f.type === 'number'" type="number" :model-value="(values[f.name] as string | undefined) ?? ''"
                @update:model-value="v => values[f.name] = v === '' ? undefined : Number(v)" />
              <TInput v-else :type="f.secret ? 'password' : 'text'" :model-value="(values[f.name] as string | undefined) ?? ''"
                :placeholder="f.secret && secretsSet.includes(f.name) ? 'Unchanged' : ''" autocomplete="off"
                @update:model-value="v => values[f.name] = v" />
            </TFormField>
          </template>
        </template>
        <div v-if="shape && isSignIn" class="vstack gap-2 border rounded p-3">
          <div class="d-flex align-items-center gap-2">
            <strong>Sign-in</strong>
            <TBadge v-if="signIn?.connected && !signIn.error" color="success" variant="soft" icon="plug-connected" label="Connected" />
            <TBadge v-else-if="signIn?.connected" color="warning" variant="soft" icon="alert-triangle" label="Refresh failed" />
            <TBadge v-else color="neutral" variant="soft" icon="plug-x" label="Not connected" />
          </div>
          <p class="small text-secondary mb-0">
            Register this address with the provider as the app's redirect URI:
            <code class="user-select-all">{{ callback }}</code>
          </p>
          <p v-if="signIn?.connected" class="small mb-0">
            <template v-if="signIn.connectedBy">{{ signIn.connectedBy }} connected it {{ when(signIn.connectedAt) }}.</template>
            <template v-if="signIn.expiresAt"> The token is good until {{ when(signIn.expiresAt) }}</template><template v-if="signIn.expiresAt && signIn.canRefresh">; Gears refreshes it before then.</template><template v-else-if="signIn.expiresAt">; then Connect again.</template>
          </p>
          <p v-if="signIn?.error" class="small text-danger mb-0">{{ signIn.error }}</p>
          <div class="d-flex gap-2">
            <TButton size="sm" icon="login" :label="signIn?.connected ? 'Connect again' : 'Connect'" :loading="connecting" :disabled="!canSave || saving"
              :title="missing.length ? `It needs ${missing.join(', ')}.` : 'Save, then sign in at the provider'" @click="connect" />
            <TButton v-if="signIn?.connected && signIn.canRefresh" size="sm" color="neutral" variant="soft" icon="refresh" label="Refresh now" :loading="refreshing"
              @click="refresh" />
            <TButton v-if="signIn?.connected" size="sm" color="neutral" variant="ghost" icon="plug-x" label="Disconnect" @click="disconnect" />
          </div>
        </div>
        <TAlert v-if="result" :color="result.succeeded ? 'success' : 'warning'" :icon="result.succeeded ? 'circle-check' : 'alert-triangle'"
          :title="result.succeeded ? 'It signed in.' : 'It didn\'t sign in.'" :description="result.message" class="mb-0" />
      </template>
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
      <TButton v-if="shape?.testable" color="neutral" variant="soft" icon="plug-connected" label="Save and test" :loading="testing" :disabled="!canSave || saving"
        @click="saveAndTest" />
      <TButton icon="check" :label="saved ? 'Save' : 'Add'" :loading="saving && !testing" :disabled="!canSave"
        :title="missing.length ? `It needs ${missing.join(', ')}.` : undefined" @click="async () => { if (await save()) close() }" />
    </template>
  </TModal>
</template>
