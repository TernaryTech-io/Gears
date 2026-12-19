<script setup lang="ts">
// A break-glass admin this instance requires a second factor of, without one (AU10): setting it
// up comes before anything else, as a temporary password's change does.
import { useRouter } from 'vue-router'
import AuthCard from '../components/AuthCard.vue'
import SecondFactorSetup from '../components/SecondFactorSetup.vue'
import { loadSession, signOut } from '../session'

const router = useRouter()

async function done() {
  await loadSession()
  await router.push({ name: 'projects' })
}

async function leave() {
  await signOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <AuthCard title="Set up a second factor" subtitle="Break-glass admins sign in with a code from an authenticator app here, after their password.">
    <SecondFactorSetup cancel-label="Sign out" @done="done" @cancel="leave" />
  </AuthCard>
</template>
