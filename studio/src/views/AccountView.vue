<script setup lang="ts">
// The signed-in user's own account: profile, password and access tokens. More to come
// (linked sign-ins, sessions, preferences).
import { ref } from 'vue'
import { api, ApiError } from '../api'
import TokensPanel from '../components/TokensPanel.vue'
import { session } from '../session'

const name = ref(session.user?.name ?? '')
const notice = ref('')
const error = ref('')
const seatLabel = { None: 'Viewer (no seat)', Editor: 'Editor seat', Builder: 'Builder seat' } as const

async function saveName() {
  error.value = ''
  notice.value = ''
  try {
    session.user = await api.updateMe(name.value)
    notice.value = 'Saved.'
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Your name could not be saved.'
  }
}
</script>

<template>
  <div class="page-header">
    <div>
      <h1>Account</h1>
      <p class="muted">Your profile, password and access tokens.</p>
    </div>
  </div>

  <div class="stack">
    <section v-if="session.user" class="card stack">
      <h2>Profile</h2>
      <div v-if="error" class="alert error" role="alert">{{ error }}</div>
      <div v-if="notice" class="alert success" role="status">{{ notice }}</div>
      <form class="row end" @submit.prevent="saveName">
        <label class="field grow"><span>Name</span><input v-model="name" autocomplete="name" required /></label>
        <button class="btn primary" type="submit" :disabled="name.trim() === session.user.name">Save</button>
      </form>
      <dl class="details">
        <dt>Email</dt><dd>{{ session.user.email }}</dd>
        <dt>Seat</dt><dd>{{ seatLabel[session.user.seat] }}<span v-if="session.user.isAdmin" class="badge primary">Instance admin</span></dd>
        <dt>Sign-in</dt><dd>{{ [session.user.hasPassword ? 'Password' : null, ...session.user.externalLogins.map(l => l === 'ternary' ? 'Ternary account' : l)].filter(Boolean).join(', ') }}</dd>
      </dl>
    </section>

    <section class="card stack">
      <h2>Password</h2>
      <p class="muted">{{ session.user?.hasPassword ? 'Change the password you sign in with.' : 'You sign in with your Ternary account. You can also set a password.' }}</p>
      <div><RouterLink class="btn" to="/change-password">{{ session.user?.hasPassword ? 'Change password' : 'Set a password' }}</RouterLink></div>
    </section>

    <TokensPanel />
  </div>
</template>

<style scoped>
.end { align-items: flex-end; }
.grow { flex: 1 1 260px; }
.details { display: grid; grid-template-columns: 120px 1fr; gap: 6px 16px; margin: 0; }
.details dt { color: var(--text-muted); }
.details dd { margin: 0; display: flex; gap: 8px; align-items: center; }
</style>
