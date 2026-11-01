<script setup lang="ts">
import { onMounted, ref } from 'vue'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type Token } from '../api'
import { session } from '../session'

const tokens = ref<Token[]>([])
const error = ref('')
const created = ref('')
const form = ref({ name: '', days: '90' })

// "Never" is a value of its own, so every choice is a string.
const expiries = [
  { label: '30 days', value: '30' }, { label: '90 days', value: '90' }, { label: '1 year', value: '365' }, { label: 'Never', value: 'never' }
]
const columns: TableColumn<Token>[] = [
  { key: 'name', label: 'Name' },
  { key: 'prefix', label: 'Token' },
  { key: 'created', label: 'Created' },
  { key: 'expires', label: 'Expires' },
  { key: 'lastUsed', label: 'Last used' },
  { key: 'actions', label: '', align: 'end' }
]

async function load() {
  try {
    tokens.value = await api.tokens()
  } catch (e) {
    error.value = errorText(e, 'Tokens could not be loaded.')
  }
}
onMounted(load)

async function create() {
  error.value = ''
  try {
    const result = await api.createToken(form.value.name, form.value.days === 'never' ? null : Number(form.value.days))
    created.value = result.token
    form.value = { name: '', days: '90' }
    await load()
  } catch (e) {
    error.value = errorText(e, 'The token could not be created.')
  }
}

async function revoke(token: Token) {
  if (!confirm(`Revoke ${token.name}? Anything using it stops working.`)) return
  try {
    await api.revokeToken(token.id)
    await load()
  } catch (e) {
    error.value = errorText(e, 'The token could not be revoked.')
  }
}
</script>

<template>
  <TCard flush>
    <template #header>
      <div class="w-100">
        <h3 class="card-title">Access tokens</h3>
        <p class="card-subtitle mb-0">For the <code>gears</code> CLI. Tokens act as you ({{ session.user?.email }}).</p>
        <div class="vstack gap-3 mt-3">
          <TAlert v-if="error" color="error" :title="error" class="mb-0" />
          <TAlert v-if="created" color="success" icon="key" title="Copy this token now. It won't be shown again." dismissible class="mb-0"
            @close="created = ''">
            <div class="d-flex flex-wrap align-items-center gap-2 mt-2">
              <code class="text-break">{{ created }}</code>
              <TCopyButton :text="created" size="sm" color="success" variant="outline" />
            </div>
          </TAlert>
          <form class="d-flex flex-wrap align-items-end gap-2" @submit.prevent="create">
            <TFormField label="Name" required class="flex-fill" style="min-width: 15rem">
              <TInput v-model="form.name" placeholder="e.g. work laptop" required />
            </TFormField>
            <TFormField label="Expires">
              <TSelect v-model="form.days" :items="expiries" style="width: 9rem" />
            </TFormField>
            <TButton type="submit" icon="plus" label="Create token" />
          </form>
        </div>
      </div>
    </template>

    <TTable card :rows="tokens" :columns="columns" empty="No tokens yet.">
      <template #name-cell="{ row }"><span class="fw-medium">{{ row.name }}</span></template>
      <template #prefix-cell="{ row }"><code class="text-secondary">{{ row.prefix }}…</code></template>
      <template #created-cell="{ row }">{{ formatDate(row.created) }}</template>
      <template #expires-cell="{ row }">{{ row.expires ? formatDate(row.expires) : 'Never' }}</template>
      <template #lastUsed-cell="{ row }">{{ formatDate(row.lastUsed) }}</template>
      <template #actions-cell="{ row }">
        <TButton size="sm" color="error" variant="ghost" icon="trash" label="Revoke" @click="revoke(row)" />
      </template>
    </TTable>
  </TCard>
</template>
