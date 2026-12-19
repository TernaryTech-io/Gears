<script setup lang="ts">
// Provisioning over SCIM (Authentication plan AU9): the provider creates, updates, turns off and
// removes users before and between their sign-ins, and sends its groups, which count through the
// group mappings above. It authenticates with a token of its own, made here and shown once.
import { ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type IdentityProvider, type ScimProvider } from '../api'

const props = defineProps<{ provider: IdentityProvider }>()
const emit = defineEmits<{ changed: [] }>()
const toast = useToast()

const scim = ref<ScimProvider>({ ...props.provider.scim })
const token = ref('')
const busy = ref(false)
const error = ref('')

async function makeToken() {
  if (scim.value.on && !confirm(`Make a new SCIM token for ${props.provider.name}? The old one stops working at once: give the new one to the provider.`)) return
  busy.value = true
  error.value = ''
  try {
    const made = await api.createScimToken(props.provider.id)
    token.value = made.token
    scim.value = made.provider.scim
    emit('changed')
  } catch (e) {
    error.value = errorText(e, 'The token couldn\'t be made.')
  } finally {
    busy.value = false
  }
}

async function stop() {
  if (!confirm(`Stop ${props.provider.name} provisioning? Its users, and the groups it sent, stay; its groups claim decides its mappings again.`)) return
  busy.value = true
  error.value = ''
  try {
    scim.value = (await api.removeScimToken(props.provider.id)).scim
    token.value = ''
    emit('changed')
  } catch (e) {
    error.value = errorText(e, 'Provisioning couldn\'t be stopped.')
  } finally {
    busy.value = false
  }
}

async function copy(text: string) {
  await navigator.clipboard.writeText(text)
  toast.add({ title: 'Copied.', color: 'success', icon: 'copy' })
}
</script>

<template>
  <div class="vstack gap-3">
    <div>
      <h4 class="mb-1">Provisioning (SCIM)</h4>
      <p class="text-secondary small mb-0">
        The provider creates people here before their first sign-in, keeps their names and emails current, turns them off, and removes them,
        which disables and unlinks them and revokes their access tokens. Its groups count through the mappings above, and once it sends
        groups they decide instead of the groups claim. It sees only the people linked to it.
      </p>
    </div>
    <TAlert v-if="!scim.allowed" color="info" icon="lock" title="Provisioning over SCIM comes with the Department and Enterprise editions." class="mb-0" />
    <template v-else>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField label="SCIM address" description="The provider adds /Users and /Groups itself." class="mb-0">
        <div class="d-flex gap-2">
          <TInput :model-value="scim.url" readonly class="font-monospace" aria-label="SCIM address" />
          <TButton color="neutral" variant="outline" icon="copy" square aria-label="Copy the SCIM address" @click="copy(scim.url)" />
        </div>
      </TFormField>
      <TAlert v-if="token" color="warning" icon="key" title="The new token, shown only now" class="mb-0">
        <div class="d-flex gap-2 mt-2">
          <TInput :model-value="token" readonly class="font-monospace" aria-label="SCIM token" />
          <TButton color="neutral" variant="outline" icon="copy" square aria-label="Copy the SCIM token" @click="copy(token)" />
        </div>
      </TAlert>
      <div class="d-flex flex-wrap align-items-center gap-2">
        <TBadge :color="scim.on ? 'success' : 'neutral'" :label="scim.on ? 'On' : 'Off'" />
        <span v-if="scim.on" class="small text-secondary">
          Token made {{ scim.created ? formatDate(scim.created) : '' }} · {{ scim.lastUsed ? `last used ${formatDate(scim.lastUsed)}` : 'not used yet' }}
        </span>
        <span class="ms-auto d-flex gap-2">
          <TButton v-if="scim.on" color="error" variant="ghost" icon="player-stop" label="Stop provisioning" :loading="busy" @click="stop" />
          <TButton icon="key" :label="scim.on ? 'New token' : 'Make a token'" :loading="busy" @click="makeToken" />
        </span>
      </div>
      <details class="small text-secondary">
        <summary>Setting it up at the provider</summary>
        <ul class="mt-2 mb-0">
          <li><strong>Pocket ID:</strong> the client's SCIM tab: the SCIM endpoint is the address above, the SCIM token is the token.</li>
          <li>
            <strong>Microsoft Entra ID:</strong> the enterprise application's Provisioning: Tenant URL is the address above, Secret Token the token.
            In its attribute mappings, map <code>objectId</code> to <code>externalId</code>: Gears knows Entra users by their object id.
          </li>
          <li>The provider's own id for each user (<code>externalId</code>) must be the one it signs them in with (the token's <code>sub</code>).</li>
        </ul>
      </details>
    </template>
  </div>
</template>
