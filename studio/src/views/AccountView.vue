<script setup lang="ts">
// The signed-in user's own account: profile, password and access tokens. More to come
// (linked sign-ins, sessions, preferences).
import { ref } from 'vue'
import { useToast } from '@nuxt/ui/composables'
import { api, errorText } from '../api'
import StudioPage from '../components/StudioPage.vue'
import TokensPanel from '../components/TokensPanel.vue'
import { initials } from '../format'
import { session } from '../session'

const toast = useToast()
const name = ref(session.user?.name ?? '')
const error = ref('')
const seatLabel = { None: 'Viewer (no seat)', Editor: 'Editor seat', Builder: 'Builder seat' } as const

async function saveName() {
  error.value = ''
  try {
    session.user = await api.updateMe(name.value)
    toast.add({ title: 'Saved.', color: 'success', icon: 'i-lucide-check' })
  } catch (e) {
    error.value = errorText(e, 'Your name could not be saved.')
  }
}
</script>

<template>
  <StudioPage title="Account" description="Your profile, password and access tokens.">
    <div class="grid gap-6 lg:grid-cols-[2fr_1fr]">
      <UCard v-if="session.user">
        <template #header>
          <div class="flex items-center gap-3">
            <UAvatar :text="initials(session.user.name)" size="lg" class="bg-primary/15 text-primary" />
            <div>
              <h2 class="font-semibold text-highlighted">{{ session.user.name }}</h2>
              <p class="text-sm text-muted">{{ session.user.email }}</p>
            </div>
          </div>
        </template>
        <div class="flex flex-col gap-5">
          <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
          <form class="flex items-end gap-2" @submit.prevent="saveName">
            <UFormField label="Name" required class="flex-1">
              <UInput v-model="name" autocomplete="name" required class="w-full" />
            </UFormField>
            <UButton type="submit" :disabled="name.trim() === session.user.name">Save</UButton>
          </form>
          <dl class="grid grid-cols-[7rem_1fr] gap-x-4 gap-y-2 text-sm">
            <dt class="text-muted">Seat</dt>
            <dd class="flex items-center gap-2">
              {{ seatLabel[session.user.seat] }}
              <UBadge v-if="session.user.isAdmin" variant="subtle" size="sm">Instance admin</UBadge>
            </dd>
            <dt class="text-muted">Sign-in</dt>
            <dd>{{ [session.user.hasPassword ? 'Password' : null, ...session.user.externalLogins.map(l => l === 'ternary' ? 'Ternary account' : l)].filter(Boolean).join(', ') }}</dd>
          </dl>
        </div>
      </UCard>

      <UCard>
        <template #header>
          <h2 class="font-semibold text-highlighted">Password</h2>
        </template>
        <div class="flex flex-col items-start gap-3">
          <p class="text-sm text-muted">{{ session.user?.hasPassword ? 'Change the password you sign in with.' : 'You sign in with your Ternary account. You can also set a password.' }}</p>
          <UButton color="neutral" variant="outline" icon="i-lucide-key-round" to="/change-password">
            {{ session.user?.hasPassword ? 'Change password' : 'Set a password' }}
          </UButton>
        </div>
      </UCard>
    </div>

    <TokensPanel />
  </StudioPage>
</template>
