<script setup lang="ts">
import { onMounted, ref } from 'vue'
import type { TableColumn } from '@nuxt/ui'
import { api, errorText, formatDate, type Token } from '../api'
import { session } from '../session'

const tokens = ref<Token[]>([])
const error = ref('')
const created = ref('')
const copied = ref(false)
const form = ref({ name: '', days: '90' })

// Select items can't have an empty value, so "never" is its own value.
const expiries = [
  { label: '30 days', value: '30' }, { label: '90 days', value: '90' }, { label: '1 year', value: '365' }, { label: 'Never', value: 'never' }
]
const columns: TableColumn<Token>[] = [
  { accessorKey: 'name', header: 'Name' },
  { accessorKey: 'prefix', header: 'Token' },
  { accessorKey: 'created', header: 'Created' },
  { accessorKey: 'expires', header: 'Expires' },
  { accessorKey: 'lastUsed', header: 'Last used' },
  { id: 'actions', header: '' }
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
    copied.value = false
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

async function copy() {
  await navigator.clipboard?.writeText(created.value).then(() => { copied.value = true }).catch(() => {})
}
</script>

<template>
  <UCard :ui="{ body: 'p-0 sm:p-0' }">
    <template #header>
      <h2 class="font-semibold text-highlighted">Access tokens</h2>
      <p class="text-sm text-muted">For the <code>gears</code> CLI. Tokens act as you ({{ session.user?.email }}).</p>
      <div class="mt-4 flex flex-col gap-4">
        <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
        <UAlert v-if="created" color="success" variant="subtle" icon="i-lucide-key-round" title="Copy this token now. It won't be shown again."
          :close="true" @update:open="created = ''">
          <template #description>
            <div class="mt-2 flex flex-wrap items-center gap-2">
              <code class="break-all">{{ created }}</code>
              <UButton size="xs" color="success" variant="outline" :icon="copied ? 'i-lucide-check' : 'i-lucide-copy'" @click="copy">
                {{ copied ? 'Copied' : 'Copy' }}
              </UButton>
            </div>
          </template>
        </UAlert>
        <form class="flex flex-wrap items-end gap-2" @submit.prevent="create">
          <UFormField label="Name" required class="min-w-60 flex-1">
            <UInput v-model="form.name" placeholder="e.g. work laptop" required class="w-full" />
          </UFormField>
          <UFormField label="Expires">
            <USelect v-model="form.days" :items="expiries" class="w-36" />
          </UFormField>
          <UButton type="submit" icon="i-lucide-plus">Create token</UButton>
        </form>
      </div>
    </template>

    <UTable :data="tokens" :columns="columns" empty="No tokens yet.">
      <template #name-cell="{ row }"><span class="font-medium text-highlighted">{{ row.original.name }}</span></template>
      <template #prefix-cell="{ row }"><code class="text-muted">{{ row.original.prefix }}…</code></template>
      <template #created-cell="{ row }">{{ formatDate(row.original.created) }}</template>
      <template #expires-cell="{ row }">{{ row.original.expires ? formatDate(row.original.expires) : 'Never' }}</template>
      <template #lastUsed-cell="{ row }">{{ formatDate(row.original.lastUsed) }}</template>
      <template #actions-cell="{ row }">
        <div class="text-right">
          <UButton size="xs" color="error" variant="ghost" icon="i-lucide-trash-2" @click="revoke(row.original)">Revoke</UButton>
        </div>
      </template>
    </UTable>
  </UCard>
</template>
