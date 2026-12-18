<script setup lang="ts">
// Your ways to sign in (Authentication plan, AU3): your password, and your links to identity
// providers. Linking goes to the provider and back (to /account?link=<outcome>), signed in as
// you the whole way; unlinking keeps at least one way in.
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type ProviderButton, type SignInMethods, type LinkedLogin } from '../api'
import { ssoProblem } from '../format'
import { loadSession } from '../session'

const route = useRoute()
const router = useRouter()
const toast = useToast()
const methods = ref<SignInMethods | null>(null)
const error = ref('')
const leaving = ref('')

onMounted(async () => {
  // Back from linking: say how it went, then drop the query.
  const outcome = typeof route.query.link === 'string' ? route.query.link : null
  if (outcome === 'Linked') {
    toast.add({ title: 'Linked. You can sign in with it now.', color: 'success', icon: 'link' })
    await loadSession()
  } else if (outcome) {
    error.value = ssoProblem(outcome)
  }
  if (outcome) await router.replace({ query: { ...route.query, link: undefined, provider: undefined } })
  try {
    methods.value = await api.signInMethods()
  } catch (e) {
    error.value = errorText(e, 'Your sign-in methods could not be loaded.')
  }
})

async function link(provider: ProviderButton) {
  error.value = ''
  leaving.value = provider.slug
  try {
    window.location.assign((await api.startLink(provider.slug)).url)
  } catch (e) {
    leaving.value = ''
    error.value = errorText(e, 'The link could not be started.')
  }
}

async function unlink(login: LinkedLogin) {
  if (!confirm(`Unlink ${login.name}? You won't be able to sign in with it until you link it again.`)) return
  error.value = ''
  try {
    methods.value = await api.unlink(login.providerId)
    await loadSession()
  } catch (e) {
    error.value = errorText(e, 'It could not be unlinked.')
  }
}
</script>

<template>
  <TCard title="Sign-in methods" subtitle="Sign in with your password or an identity provider. Gears knows you at a provider by its id for you, not your email.">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <div v-if="methods" class="vstack gap-2">
      <div class="d-flex align-items-center gap-2">
        <TIcon name="key" />
        <span class="fw-medium">Password</span>
        <TBadge v-if="methods.breakGlass" color="warning" label="Break-glass" />
        <span class="text-secondary small ms-auto">{{ methods.hasPassword ? 'Set' : 'None' }}</span>
      </div>
      <div v-for="l in methods.links" :key="l.providerId" class="d-flex align-items-center gap-2">
        <TIcon name="link" />
        <span class="fw-medium">{{ l.name }}</span>
        <TBadge v-if="!l.enabled" color="neutral" label="Turned off" />
        <span class="text-secondary small ms-auto">Linked {{ formatDate(l.linked) }}</span>
        <TButton size="sm" color="neutral" variant="ghost" icon="unlink" label="Unlink" :aria-label="`Unlink ${l.name}`" @click="unlink(l)" />
      </div>
      <p v-if="methods.breakGlass" class="text-secondary small mb-0">A break-glass admin signs in only with a password, so it isn't linked to identity providers.</p>
      <div v-else-if="methods.available.length" class="d-flex flex-wrap gap-2 mt-2">
        <TButton v-for="p in methods.available" :key="p.slug" color="neutral" variant="outline" icon="link"
          :label="`Link ${p.name}`" :loading="leaving === p.slug" :disabled="!!leaving" @click="link(p)" />
      </div>
    </div>
  </TCard>
</template>
