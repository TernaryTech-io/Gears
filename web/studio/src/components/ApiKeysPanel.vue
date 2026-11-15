<script setup lang="ts">
// The API Builder's Api Keys, for the environment selected in the top bar: keys that call its app's
// API from outside the Studio, through Gears (Authorization: Bearer gak_…). Each member makes and
// revokes their own user keys, which act as them within their role; Builders make service keys for
// services and automations; Owners also see and revoke everyone's. A key is shown once, when it's
// made; only its first characters are kept to recognize it. The Api Endpoints limit what keys reach.
import { computed, ref, watch } from 'vue'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type ApiKey, type ApiKeyKind } from '../api'
import { environmentName, session } from '../session'
import { apiBase } from '../apiAddress'

const props = defineProps<{ projectId: string; canBuild: boolean; isOwner: boolean }>()
const toast = useToast()

const keys = ref<ApiKey[]>([])
const loading = ref(false)
const error = ref('')

async function load() {
  loading.value = true
  error.value = ''
  try {
    keys.value = await api.apiKeys(props.projectId, session.environment)
  } catch (e) {
    error.value = errorText(e, 'The keys couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
const mine = computed(() => keys.value.filter(k => k.kind === 'User' && k.mine))
const services = computed(() => keys.value.filter(k => k.kind === 'Service'))
const others = computed(() => keys.value.filter(k => k.kind === 'User' && !k.mine))

// ---- Making a key: shown once ----
const names = ref<Record<ApiKeyKind, string>>({ User: '', Service: '' })
const created = ref<{ kind: ApiKeyKind; name: string; key: string } | null>(null)
const busy = ref<string | null>(null)
// Another environment: its keys, and the key just made is no longer shown.
watch(() => [props.projectId, session.environment], () => {
  created.value = null
  load()
}, { immediate: true })
async function create(kind: ApiKeyKind) {
  busy.value = kind
  error.value = ''
  try {
    const made = await api.createApiKey(props.projectId, session.environment, kind, names.value[kind])
    created.value = { kind, name: made.record.name, key: made.key }
    names.value[kind] = ''
    await load()
  } catch (e) {
    error.value = errorText(e, 'The key couldn\'t be made.')
  } finally {
    busy.value = null
  }
}
async function revoke(key: ApiKey) {
  if (!confirm(`Revoke ${key.name}? Anything using it stops working.`)) return
  busy.value = key.id
  error.value = ''
  try {
    await api.revokeApiKey(props.projectId, session.environment, key.id)
    if (created.value?.name === key.name) created.value = null
    await load()
    toast.add({ title: `Revoked ${key.name}.`, color: 'success' })
  } catch (e) {
    error.value = errorText(e, 'The key couldn\'t be revoked.')
  } finally {
    busy.value = null
  }
}

/**
 * The example: the environment's API at /{environment}/api/{interface}/{model} (apiAddress.ts; the
 * key names the project), with one of the environment's models (its route, api/{interface}/{model}),
 * or placeholders before anything is deployed there.
 */
const firstRoute = ref<string | null>(null)
watch(() => [props.projectId, session.environment] as const, async ([id, environment]) => {
  try {
    firstRoute.value = (await api.runtime(id, environment)).models[0]?.route ?? null
  } catch {
    firstRoute.value = null
  }
}, { immediate: true })
const address = computed(() => firstRoute.value
  ? `${apiBase(session.environment)}/${firstRoute.value.replace(/^api\//, '')}`
  : `${apiBase(session.environment)}/{interface}/{model}`)
const example = computed(() => created.value ? `curl -H "Authorization: Bearer ${created.value.key}" ${address.value}` : '')

const columns = (maker: boolean): TableColumn<ApiKey>[] => [
  { key: 'name', label: 'Name' },
  { key: 'prefix', label: 'Key' },
  ...(maker ? [{ key: 'createdBy', label: 'Made by' }] : []),
  { key: 'createdAt', label: 'Made' },
  { key: 'lastUsed', label: 'Last used' },
  { key: 'actions', label: '', align: 'end' as const }
]
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />

    <TAlert v-if="created" color="success" icon="key" dismissible class="mb-0"
      :title="`Copy ${created.name} now. It won't be shown again.`" @close="created = null">
      <div class="vstack gap-2 mt-2">
        <div class="d-flex flex-wrap align-items-center gap-2">
          <code class="text-break">{{ created.key }}</code>
          <TCopyButton :text="created.key" size="sm" color="success" variant="outline" />
        </div>
        <div class="small">
          Send it as <code>Authorization: Bearer …</code> to {{ environmentName(session.environment) }}'s app, for example:
          <code class="d-block text-break mt-1">{{ example }}</code>
        </div>
      </div>
    </TAlert>

    <TCard flush class="mb-0">
      <template #header>
        <div class="w-100">
          <h3 class="card-title">Your keys</h3>
          <p class="card-subtitle mb-0">
            For your own scripts. They act as you, within your role on the project, and reach only what the Api Endpoints offer,
            in {{ environmentName(session.environment) }}.
          </p>
          <form class="d-flex flex-wrap align-items-end gap-2 mt-3" @submit.prevent="create('User')">
            <TFormField label="Name" required class="flex-fill" style="min-width: 15rem">
              <TInput v-model="names.User" placeholder="e.g. nightly export" required />
            </TFormField>
            <TButton type="submit" icon="plus" label="Make a key" :loading="busy === 'User'" />
          </form>
        </div>
      </template>
      <TTable card :rows="mine" :columns="columns(false)" row-key="id" :loading="loading" :empty="`You have no keys for ${environmentName(session.environment)}.`">
        <template #name-cell="{ row }"><span class="fw-medium">{{ row.name }}</span></template>
        <template #prefix-cell="{ row }"><code class="text-secondary">{{ row.prefix }}…</code></template>
        <template #createdAt-cell="{ row }">{{ formatDate(row.createdAt) }}</template>
        <template #lastUsed-cell="{ row }">{{ row.lastUsed ? formatDate(row.lastUsed) : 'Never' }}</template>
        <template #actions-cell="{ row }">
          <TButton size="sm" color="error" variant="ghost" icon="trash" label="Revoke" :loading="busy === row.id" @click="revoke(row)" />
        </template>
      </TTable>
    </TCard>

    <TCard v-if="canBuild" flush class="mb-0">
      <template #header>
        <div class="w-100">
          <h3 class="card-title">Service keys</h3>
          <p class="card-subtitle mb-0">
            For a service or automation, not a person. They reach only what the Api Endpoints offer, in {{ environmentName(session.environment) }},
            and the app sees the service rather than a user.
          </p>
          <form class="d-flex flex-wrap align-items-end gap-2 mt-3" @submit.prevent="create('Service')">
            <TFormField label="Name" required class="flex-fill" style="min-width: 15rem">
              <TInput v-model="names.Service" placeholder="e.g. order sync" required />
            </TFormField>
            <TButton type="submit" icon="plus" label="Make a service key" :loading="busy === 'Service'" />
          </form>
        </div>
      </template>
      <TTable card :rows="services" :columns="columns(true)" row-key="id" :loading="loading" :empty="`${environmentName(session.environment)} has no service keys.`">
        <template #name-cell="{ row }"><span class="fw-medium">{{ row.name }}</span></template>
        <template #prefix-cell="{ row }"><code class="text-secondary">{{ row.prefix }}…</code></template>
        <template #createdAt-cell="{ row }">{{ formatDate(row.createdAt) }}</template>
        <template #lastUsed-cell="{ row }">{{ row.lastUsed ? formatDate(row.lastUsed) : 'Never' }}</template>
        <template #actions-cell="{ row }">
          <TButton size="sm" color="error" variant="ghost" icon="trash" label="Revoke" :loading="busy === row.id" @click="revoke(row)" />
        </template>
      </TTable>
    </TCard>

    <TCard v-if="isOwner && others.length" title="Members' keys" subtitle="Other members' own keys. As an Owner you can revoke them." flush class="mb-0">
      <TTable card :rows="others" :columns="columns(true)" row-key="id">
        <template #name-cell="{ row }"><span class="fw-medium">{{ row.name }}</span></template>
        <template #prefix-cell="{ row }"><code class="text-secondary">{{ row.prefix }}…</code></template>
        <template #createdAt-cell="{ row }">{{ formatDate(row.createdAt) }}</template>
        <template #lastUsed-cell="{ row }">{{ row.lastUsed ? formatDate(row.lastUsed) : 'Never' }}</template>
        <template #actions-cell="{ row }">
          <TButton size="sm" color="error" variant="ghost" icon="trash" label="Revoke" :loading="busy === row.id" @click="revoke(row)" />
        </template>
      </TTable>
    </TCard>
  </div>
</template>
