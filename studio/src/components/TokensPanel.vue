<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { api, ApiError, formatDate, type Token } from '../api'
import { session } from '../session'

const tokens = ref<Token[]>([])
const error = ref('')
const created = ref('')
const form = ref({ name: '', days: '90' })

async function load() {
  try {
    tokens.value = await api.tokens()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Tokens could not be loaded.'
  }
}
onMounted(load)

async function create() {
  error.value = ''
  try {
    const result = await api.createToken(form.value.name, form.value.days ? Number(form.value.days) : null)
    created.value = result.token
    form.value = { name: '', days: '90' }
    await load()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The token could not be created.'
  }
}

async function revoke(token: Token) {
  if (!confirm(`Revoke ${token.name}? Anything using it stops working.`)) return
  try {
    await api.revokeToken(token.id)
    await load()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The token could not be revoked.'
  }
}

async function copy() {
  await navigator.clipboard?.writeText(created.value).catch(() => {})
}
</script>

<template>
  <section class="card stack">
    <div>
      <h2>Access tokens</h2>
      <p class="muted">For the <code>gears</code> CLI. Tokens act as you ({{ session.user?.email }}).</p>
    </div>
    <div v-if="error" class="alert error" role="alert">{{ error }}</div>
    <div v-if="created" class="alert success stack" role="status">
      <div>Copy this token now. It won't be shown again.</div>
      <div class="row"><code class="token">{{ created }}</code><button class="btn small" type="button" @click="copy">Copy</button></div>
    </div>

    <form class="row" @submit.prevent="create">
      <label class="field grow"><span>Name</span><input v-model="form.name" placeholder="e.g. work laptop" required /></label>
      <label class="field">
        <span>Expires</span>
        <select v-model="form.days">
          <option value="30">30 days</option>
          <option value="90">90 days</option>
          <option value="365">1 year</option>
          <option value="">Never</option>
        </select>
      </label>
      <button class="btn primary" type="submit">Create token</button>
    </form>

    <div class="table-wrap">
      <p v-if="tokens.length === 0" class="muted">No tokens yet.</p>
      <table v-else>
        <thead><tr><th>Name</th><th>Token</th><th>Created</th><th>Expires</th><th>Last used</th><th></th></tr></thead>
        <tbody>
          <tr v-for="token in tokens" :key="token.id">
            <td>{{ token.name }}</td>
            <td class="mono muted">{{ token.prefix }}…</td>
            <td>{{ formatDate(token.created) }}</td>
            <td>{{ token.expires ? formatDate(token.expires) : 'Never' }}</td>
            <td>{{ formatDate(token.lastUsed) }}</td>
            <td><button class="btn small danger" type="button" @click="revoke(token)">Revoke</button></td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>

<style scoped>
form.row { align-items: flex-end; }
.grow { flex: 1 1 240px; }
.token { word-break: break-all; }
</style>
