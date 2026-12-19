<script setup lang="ts">
// Sign in: a button for each identity provider an admin turned on (Settings › Sign-in), and the
// password form. When passwords are for break-glass admins only, the form waits behind "Sign in
// with a password". A refused identity-provider sign-in comes back here with ?sso=<reason>. With
// a second factor (AU10), the right password asks next for the authenticator's code.
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorText, type ProviderButton } from '../api'
import AuthCard from '../components/AuthCard.vue'
import { ssoProblem } from '../format'
import { loadLicense, session } from '../session'

const route = useRoute()
const router = useRouter()
const email = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)
// No admin has a password (an instance set up when Ternary accounts signed in): say where the way in is.
const recovery = ref(false)
const providers = ref<ProviderButton[]>([])
const breakGlassOnly = ref(false)
const showPassword = ref(true)
const leaving = ref('')
// The second factor's step: the challenge the right password gave, and the code for it.
const challenge = ref('')
const code = ref('')

const next = computed(() => typeof route.query.next === 'string' && route.query.next.startsWith('/') && !route.query.next.startsWith('//') ? route.query.next : '/projects')
const ssoError = computed(() => typeof route.query.sso === 'string' ? ssoProblem(route.query.sso) : '')

onMounted(async () => {
  const [setup, choices] = await Promise.all([
    api.setupState().catch(() => ({ recovery: false })),
    api.signInChoices().catch(() => ({ providers: [], passwordsForBreakGlassOnly: false }))
  ])
  recovery.value = setup.recovery === true
  providers.value = choices.providers
  breakGlassOnly.value = choices.passwordsForBreakGlassOnly
  showPassword.value = !breakGlassOnly.value || providers.value.length === 0
})

async function signedIn() {
  // With a temporary password only the password change answers; the license loads after it.
  if (session.user?.mustChangePassword) {
    await router.push({ name: 'change-password' })
    return
  }
  if (session.user?.mustSetUpSecondFactor) {
    await router.push({ name: 'second-factor' })
    return
  }
  await loadLicense()
  await router.push(next.value)
}

async function login() {
  error.value = ''
  busy.value = true
  try {
    const answer = await api.login(email.value, password.value)
    if ('challenge' in answer) {
      challenge.value = answer.challenge
      code.value = ''
      return
    }
    session.user = answer
    session.studio = null
    await signedIn()
  } catch (e) {
    error.value = errorText(e, 'Sign-in failed.')
  } finally {
    busy.value = false
  }
}

async function loginWithCode() {
  error.value = ''
  busy.value = true
  try {
    session.user = await api.loginWithCode(challenge.value, code.value.trim())
    session.studio = null
    await signedIn()
  } catch (e) {
    error.value = errorText(e, 'That code isn\'t right.')
    // Too many wrong codes, or too slow: the password again.
    if (/password again/.test(error.value)) {
      challenge.value = ''
      password.value = ''
    }
  } finally {
    busy.value = false
  }
}

function back() {
  challenge.value = ''
  password.value = ''
  error.value = ''
}

/** Off to the identity provider, which sends the browser back to Gears. */
function sso(provider: ProviderButton) {
  leaving.value = provider.slug
  window.location.assign(api.ssoStartUrl(provider.slug, next.value))
}
</script>

<template>
  <AuthCard v-if="challenge" title="Enter your code" subtitle="Open your authenticator app for the code for Gears. A recovery code works too.">
    <form class="vstack gap-3" @submit.prevent="loginWithCode">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField label="Code" required>
        <TInput v-model="code" autocomplete="one-time-code" maxlength="11" required autofocus data-testid="login-code" />
      </TFormField>
      <TButton type="submit" block :loading="busy" label="Sign in" />
      <TButton block variant="ghost" color="neutral" label="Back" @click="back" />
    </form>
  </AuthCard>
  <AuthCard v-else title="Sign in" subtitle="Welcome back. Sign in to design and build your apps.">
    <div class="vstack gap-3">
      <TAlert v-if="recovery" color="warning" title="No admin has a password yet."
        description="Open the recovery link from the server's log to set one." class="mb-0" />
      <TAlert v-if="ssoError" color="error" :title="ssoError" class="mb-0" data-testid="sso-error" />

      <template v-if="providers.length">
        <TButton v-for="p in providers" :key="p.slug" block color="neutral" variant="outline" icon="login"
          :label="`Sign in with ${p.name}`" :loading="leaving === p.slug" :disabled="!!leaving" @click="sso(p)" />
        <div v-if="showPassword" class="hr-text my-1">or</div>
        <TButton v-else block variant="ghost" color="neutral" label="Sign in with a password" @click="showPassword = true" />
      </template>

      <form v-if="showPassword" class="vstack gap-3" @submit.prevent="login">
        <TAlert v-if="breakGlassOnly" color="info" title="Passwords are for break-glass admins only." class="mb-0" />
        <TAlert v-if="error" color="error" :title="error" class="mb-0" />
        <TFormField label="Email" required>
          <TInput v-model="email" type="email" autocomplete="username" required :autofocus="!providers.length" />
        </TFormField>
        <TFormField label="Password" required>
          <TInput v-model="password" type="password" autocomplete="current-password" required />
        </TFormField>
        <TButton type="submit" block :loading="busy" label="Sign in" />
      </form>
    </div>
  </AuthCard>
</template>
