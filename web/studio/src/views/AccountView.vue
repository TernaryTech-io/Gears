<script setup lang="ts">
// The signed-in user's own account: profile, password, sessions and access tokens. More to come
// (linked sign-ins, preferences).
import { ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText } from '../api'
import StudioPage from '../components/StudioPage.vue'
import TokensPanel from '../components/TokensPanel.vue'
import SessionsPanel from '../components/SessionsPanel.vue'
import { initials } from '../format'
import { session } from '../session'
import AiNotesCard from '../components/ai/AiNotesCard.vue'
import { useAiStatus } from '../components/ai/aiStatus'

// What the AI remembers about you (AI-Studio-Plan step 7), while AI is on.
const aiStatus = useAiStatus()

const toast = useToast()
const name = ref(session.user?.name ?? '')
const error = ref('')
const seatLabel = { None: 'Viewer (no seat)', Editor: 'Editor seat', Builder: 'Builder seat' } as const

async function saveName() {
  error.value = ''
  try {
    session.user = await api.updateMe(name.value)
    toast.add({ title: 'Saved.', color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'Your name could not be saved.')
  }
}
</script>

<template>
  <StudioPage title="Account" description="Your profile, password, sessions and access tokens.">
    <div class="row row-cards">
      <div class="col-lg-8">
        <TCard v-if="session.user" class="h-100">
          <template #header>
            <div class="d-flex align-items-center gap-3">
              <TAvatar :text="initials(session.user.name)" size="lg" />
              <div>
                <h3 class="card-title">{{ session.user.name }}</h3>
                <div class="text-secondary small">{{ session.user.email }}</div>
              </div>
            </div>
          </template>
          <div class="vstack gap-4">
            <TAlert v-if="error" color="error" :title="error" class="mb-0" />
            <form class="d-flex align-items-end gap-2" @submit.prevent="saveName">
              <TFormField label="Name" required class="flex-fill">
                <TInput v-model="name" autocomplete="name" required />
              </TFormField>
              <TButton type="submit" :disabled="name.trim() === session.user.name" label="Save" />
            </form>
            <div class="datagrid">
              <div class="datagrid-item">
                <div class="datagrid-title">Seat</div>
                <div class="datagrid-content d-flex align-items-center gap-2">
                  {{ seatLabel[session.user.seat] }}
                  <TBadge v-if="session.user.isAdmin" label="Instance admin" />
                </div>
              </div>
              <div class="datagrid-item">
                <div class="datagrid-title">Sign-in</div>
                <div class="datagrid-content">
                  {{ [session.user.hasPassword ? 'Password' : null, ...session.user.externalLogins].filter(Boolean).join(', ') || 'None' }}
                </div>
              </div>
            </div>
          </div>
        </TCard>
      </div>

      <div class="col-lg-4">
        <TCard title="Password" class="h-100">
          <div class="vstack gap-3 align-items-start">
            <p class="text-secondary mb-0">{{ session.user?.hasPassword ? 'Change the password you sign in with.' : 'You have no password yet. Set one to sign in with your email.' }}</p>
            <TButton color="neutral" icon="key" to="/change-password" :label="session.user?.hasPassword ? 'Change password' : 'Set a password'" />
          </div>
        </TCard>
      </div>
    </div>

    <AiNotesCard v-if="aiStatus?.available" />

    <SessionsPanel />

    <TokensPanel />
  </StudioPage>
</template>
