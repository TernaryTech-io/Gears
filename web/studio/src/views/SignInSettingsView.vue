<script setup lang="ts">
// Administration › Sign-in (Authentication plan, AU3): the identity providers people sign in to
// the Studio with, and whether passwords are for break-glass admins only. An OpenID Connect
// provider is set up from its issuer (checked against its discovery document), the client id and
// secret Gears is registered under there, and the redirect URI shown here; the secret is never
// shown again. A SAML provider (AU6, Department and Enterprise) is set up from its metadata, and
// Gears' own metadata is registered there. Google, Microsoft Entra ID and GitHub (AU7) start from
// presets: Google and Entra are OpenID Connect providers with their own rules, and GitHub is OAuth.
import { computed, onMounted, ref } from 'vue'
import { useToast, type DropdownItem, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, type Discovery, type IdentityProvider, type IdentityProviderInput, type IdentityProviderKind, type IdentityProviderVendor, type SamlMetadata } from '../api'
import { session } from '../session'
import StudioPage from '../components/StudioPage.vue'
import GroupMappingsPanel from '../components/GroupMappingsPanel.vue'
import ScimPanel from '../components/ScimPanel.vue'

interface Form {
  name: string; slug: string; enabled: boolean; issuer: string; clientId: string; clientSecret: string; scopes: string
  emailClaim: string; nameClaim: string; groupsClaim: string; justInTime: boolean; linkByVerifiedEmail: boolean
  allowedDomains: string; requiredAmr: string; acrValues: string; allowUnmapped: boolean; signOutAtProvider: boolean
  kind: IdentityProviderKind
  samlMetadataUrl: string; samlSsoUrl: string; samlSloUrl: string; samlCertificates: string; subjectAttribute: string; trustEmails: boolean
  vendor: IdentityProviderVendor; allowedTenants: string
}
type Preset = 'oidc' | 'google' | 'entra' | 'github' | 'saml'

const toast = useToast()
const providers = ref<IdentityProvider[]>([])
const breakGlassOnly = ref(false)
const ssoTokenDays = ref(90)
const requireSecondFactor = ref(false)
const savedTokenDays = ref(90)
const redirectBase = ref('')
const error = ref('')
const editing = ref<IdentityProvider | 'new' | null>(null)
const form = ref<Form>(blank('oidc'))
const formError = ref('')
const busy = ref(false)
const checking = ref(false)
const discovery = ref<Discovery | null>(null)

function blank(preset: Preset): Form {
  const kind: IdentityProviderKind = preset === 'saml' ? 'Saml' : preset === 'github' ? 'GitHub' : 'Oidc'
  const form: Form = {
    name: '', slug: '', enabled: true, issuer: '', clientId: '', clientSecret: '', scopes: 'openid profile email',
    emailClaim: 'email', nameClaim: 'name', groupsClaim: 'groups', justInTime: false, linkByVerifiedEmail: false,
    allowedDomains: '', requiredAmr: '', acrValues: '', allowUnmapped: false,
    // On for an organization's own OpenID Connect provider; Google and GitHub sign people out of
    // everything. SAML's single logout is off until it's set up at the provider too.
    signOutAtProvider: preset === 'oidc' || preset === 'entra',
    kind, samlMetadataUrl: '', samlSsoUrl: '', samlSloUrl: '', samlCertificates: '', subjectAttribute: '', trustEmails: false,
    vendor: 'Generic', allowedTenants: ''
  }
  if (preset === 'google')
    Object.assign(form, { name: 'Google', slug: 'google', issuer: 'https://accounts.google.com', vendor: 'Google', groupsClaim: 'hd' })
  else if (preset === 'entra')
    Object.assign(form, { name: 'Microsoft', slug: 'entra', issuer: 'https://login.microsoftonline.com/{tenant}/v2.0', vendor: 'Entra' })
  else if (preset === 'github')
    Object.assign(form, { name: 'GitHub', slug: 'github', issuer: 'https://github.com', scopes: 'read:user user:email read:org' })
  return form
}

/** Google's and Entra's issuers say whose provider it is; otherwise it stays what it was. */
function vendorOf(issuer: string, was: IdentityProviderVendor): IdentityProviderVendor {
  try {
    const host = new URL(issuer).host.toLowerCase()
    return host === 'accounts.google.com' ? 'Google' : host === 'login.microsoftonline.com' ? 'Entra' : was
  } catch {
    return was
  }
}
/** An Entra issuer anyone's tenant signs in to: organizations or common. */
const entraMultiTenant = computed(() => form.value.kind === 'Oidc' && vendorOf(form.value.issuer, form.value.vendor) === 'Entra'
  && /^\/(organizations|common)\//i.test((() => { try { return new URL(form.value.issuer).pathname } catch { return '' } })()))
const isGitHub = computed(() => form.value.kind === 'GitHub')
const isGoogle = computed(() => form.value.kind === 'Oidc' && vendorOf(form.value.issuer, form.value.vendor) === 'Google')

const addItems = computed<DropdownItem[][]>(() => [
  [
    { label: 'OpenID Connect', description: 'Pocket ID, Keycloak, Okta, Auth0 and others', icon: 'id', onSelect: () => add('oidc') },
    { label: 'Google', description: 'Google accounts and Workspace', icon: 'brand-google', onSelect: () => add('google') },
    { label: 'Microsoft Entra ID', description: 'Work and school accounts', icon: 'brand-windows', onSelect: () => add('entra') },
    { label: 'GitHub', description: 'github.com or GitHub Enterprise Server', icon: 'brand-github', onSelect: () => add('github') }
  ],
  [
    { label: 'SAML 2.0', icon: 'certificate', disabled: !samlIncluded.value, onSelect: () => add('saml'),
      description: samlIncluded.value ? 'FusionAuth, ADFS, Shibboleth and others' : 'Comes with the Department and Enterprise editions' }
  ]
])
const formTitle = computed(() => {
  if (editing.value !== 'new') return `Edit ${editing.value?.name ?? ''}`
  if (isSaml.value) return 'Add a SAML 2.0 provider'
  if (isGitHub.value) return 'Add GitHub'
  const vendor = vendorOf(form.value.issuer, form.value.vendor)
  return vendor === 'Google' ? 'Add Google' : vendor === 'Entra' ? 'Add Microsoft Entra ID' : 'Add an OpenID Connect provider'
})

/** SAML comes with the Department and Enterprise editions. */
const samlIncluded = computed(() => ['department', 'enterprise'].includes((session.license?.edition ?? '').toLowerCase()))
const isSaml = computed(() => form.value.kind === 'Saml')
const metadataXml = ref('')
const reading = ref(false)
const metadata = ref<SamlMetadata | null>(null)

/** Reads the provider's metadata, from its address or as pasted, and fills in what it says. */
async function readMetadata(pasted: boolean) {
  reading.value = true
  metadata.value = null
  formError.value = ''
  try {
    const read = await api.samlMetadata(pasted ? { xml: metadataXml.value } : { url: form.value.samlMetadataUrl.trim() })
    metadata.value = read
    if (read.ok) {
      const f = form.value
      f.issuer = read.entityId ?? f.issuer
      f.samlSsoUrl = read.ssoUrl ?? f.samlSsoUrl
      f.samlSloUrl = read.sloUrl ?? ''
      f.samlCertificates = read.certificates
      if (pasted) f.samlMetadataUrl = ''
    }
  } catch (e) {
    formError.value = errorText(e, 'The metadata couldn\'t be read.')
  } finally {
    reading.value = false
  }
}

const columns: TableColumn<IdentityProvider>[] = [
  { key: 'name', label: 'Provider' },
  { key: 'issuer', label: 'Issuer' },
  { key: 'signIn', label: 'New people' },
  { key: 'links', label: 'Linked users', align: 'end' },
  { key: 'mappings', label: 'Mappings', align: 'end' },
  { key: 'actions', label: '', align: 'end' }
]

async function load() {
  try {
    const [list, settings] = await Promise.all([api.identityProviders(), api.signInSettings()])
    providers.value = list
    breakGlassOnly.value = settings.passwordsForBreakGlassOnly
    requireSecondFactor.value = settings.requireSecondFactorForBreakGlass
    ssoTokenDays.value = savedTokenDays.value = settings.ssoTokenDays
    redirectBase.value = settings.redirectBase
  } catch (e) {
    error.value = errorText(e, 'The sign-in settings couldn\'t be read.')
  }
}
onMounted(load)

function add(preset: Preset) {
  editing.value = 'new'
  form.value = blank(preset)
  slugTouched.value = false
  formError.value = ''
  discovery.value = null
  metadata.value = null
  metadataXml.value = ''
}
function edit(p: IdentityProvider) {
  editing.value = p
  form.value = {
    name: p.name, slug: p.slug, enabled: p.enabled, issuer: p.issuer, clientId: p.clientId, clientSecret: '', scopes: p.scopes,
    emailClaim: p.emailClaim, nameClaim: p.nameClaim, groupsClaim: p.groupsClaim, justInTime: p.justInTime, linkByVerifiedEmail: p.linkByVerifiedEmail,
    allowedDomains: p.allowedDomains ?? '', requiredAmr: p.requiredAmr ?? '', acrValues: p.acrValues ?? '', allowUnmapped: p.allowUnmapped,
    signOutAtProvider: p.signOutAtProvider,
    kind: p.kind, samlMetadataUrl: p.saml?.metadataUrl ?? '', samlSsoUrl: p.saml?.ssoUrl ?? '', samlSloUrl: p.saml?.sloUrl ?? '',
    samlCertificates: p.saml?.certificates ?? '', subjectAttribute: p.saml?.subjectAttribute ?? '', trustEmails: p.saml?.trustEmails ?? false,
    vendor: p.vendor ?? 'Generic', allowedTenants: p.allowedTenants ?? ''
  }
  formError.value = ''
  discovery.value = null
  metadata.value = null
  metadataXml.value = ''
}

/** A slug from the name, until one's typed. */
function nameChanged() {
  if (editing.value === 'new' && !slugTouched.value)
    form.value.slug = form.value.name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40)
}
const slugTouched = ref(false)

/** The provider being edited, once it's saved (mappings need its id). */
const saved = computed(() => editing.value !== null && editing.value !== 'new' ? editing.value : null)
const hasSecret = computed(() => editing.value !== null && editing.value !== 'new' && editing.value.hasSecret)
const redirectUri = computed(() => `${redirectBase.value}/api/auth/sso/${form.value.slug || '…'}/callback`)
// What to register at the provider for logout (AU5).
const logoutUris = computed(() => [
  { label: 'Post-logout redirect URI', value: `${redirectBase.value}/login`, description: 'Where its sign-out page sends people back to.' },
  { label: 'Back-channel logout URI', value: `${redirectBase.value}/api/auth/sso/${form.value.slug || '…'}/backchannel`, description: 'Its server posts here when someone signs out there. The one to rely on.' },
  { label: 'Front-channel logout URI', value: `${redirectBase.value}/api/auth/sso/${form.value.slug || '…'}/frontchannel`, description: 'For providers without back-channel logout (Entra). Best effort: browsers often block it.' }
])

function input(): IdentityProviderInput {
  const f = form.value
  const text = (value: string) => value.trim() || null
  return {
    name: f.name.trim(), slug: f.slug.trim(), enabled: f.enabled, issuer: f.issuer.trim(), clientId: f.clientId.trim(), clientSecret: text(f.clientSecret),
    scopes: text(f.scopes), emailClaim: text(f.emailClaim), nameClaim: text(f.nameClaim), groupsClaim: text(f.groupsClaim),
    justInTime: f.justInTime, linkByVerifiedEmail: f.linkByVerifiedEmail, allowedDomains: text(f.allowedDomains), requiredAmr: text(f.requiredAmr), acrValues: text(f.acrValues),
    allowUnmapped: f.allowUnmapped, signOutAtProvider: f.signOutAtProvider, kind: f.kind,
    vendor: f.kind === 'Oidc' ? vendorOf(f.issuer, f.vendor) : null, allowedTenants: entraMultiTenant.value ? text(f.allowedTenants) : null,
    ...(f.kind === 'GitHub' ? { requiredAmr: null, acrValues: null, signOutAtProvider: false, emailClaim: null, nameClaim: null, groupsClaim: null } : {}),
    ...(f.kind === 'Saml'
      ? {
          samlMetadataUrl: text(f.samlMetadataUrl), samlSsoUrl: text(f.samlSsoUrl), samlSloUrl: text(f.samlSloUrl),
          samlCertificates: text(f.samlCertificates), subjectAttribute: text(f.subjectAttribute), trustEmails: f.trustEmails,
          clientSecret: null, scopes: null, requiredAmr: null, acrValues: null
        }
      : {})
  }
}

// What a SAML provider is told about Gears: its entity id (by default its metadata's address),
// where answers go, its metadata, and its single logout.
const samlUris = computed(() => {
  const slug = form.value.slug || '…'
  return [
    { label: 'Gears\' metadata', value: `${redirectBase.value}/api/auth/sso/${slug}/metadata`, description: 'Give the provider this address, or the file at it: it has everything below, and Gears\' certificate.' },
    { label: 'Assertion consumer service (ACS)', value: `${redirectBase.value}/api/auth/sso/${slug}/acs`, description: 'Where the provider posts its answers (HTTP-POST).' },
    ...(form.value.signOutAtProvider ? [{ label: 'Single logout', value: `${redirectBase.value}/api/auth/sso/${slug}/slo`, description: 'Where its logout requests and answers go (HTTP-Redirect).' }] : [])
  ]
})
const defaultEntityId = computed(() => `${redirectBase.value}/api/auth/sso/${form.value.slug || '…'}/metadata`)

async function save() {
  busy.value = true
  formError.value = ''
  try {
    if (editing.value === 'new') await api.createIdentityProvider(input())
    else if (editing.value) await api.updateIdentityProvider(editing.value.id, input())
    toast.add({ title: `${form.value.name} is saved.`, color: 'success', icon: 'check' })
    editing.value = null
    await load()
  } catch (e) {
    formError.value = errorText(e, 'The identity provider couldn\'t be saved.')
  } finally {
    busy.value = false
  }
}

async function check() {
  checking.value = true
  discovery.value = null
  formError.value = ''
  try {
    discovery.value = await api.discover(form.value.issuer.trim())
  } catch (e) {
    formError.value = errorText(e, 'The issuer couldn\'t be checked.')
  } finally {
    checking.value = false
  }
}

async function remove(p: IdentityProvider) {
  const users = p.links ? ` ${p.links} user${p.links === 1 ? ' is' : 's are'} linked to it; anyone without a password or another link won't be able to sign in.` : ''
  if (!confirm(`Remove ${p.name}?${users} Turning it off keeps the links.`)) return
  error.value = ''
  try {
    await api.deleteIdentityProvider(p.id)
    await load()
  } catch (e) {
    error.value = errorText(e, 'The identity provider couldn\'t be removed.')
  }
}

async function setBreakGlassOnly(on: boolean) {
  error.value = ''
  try {
    breakGlassOnly.value = (await api.saveSignInSettings({ passwordsForBreakGlassOnly: on })).passwordsForBreakGlassOnly
  } catch (e) {
    breakGlassOnly.value = !on
    error.value = errorText(e, 'The setting couldn\'t be saved.')
  }
}

/** Break-glass admins sign in with an authenticator's code too (AU10). */
async function setRequireSecondFactor(on: boolean) {
  error.value = ''
  try {
    requireSecondFactor.value = (await api.saveSignInSettings({ requireSecondFactorForBreakGlass: on })).requireSecondFactorForBreakGlass
    // You may be one: then the Studio asks you to set it up.
    if (on) session.user = await api.me()
  } catch (e) {
    requireSecondFactor.value = !on
    error.value = errorText(e, 'The setting couldn\'t be saved.')
  }
}

/** How long access tokens last for identity-provider users (AU8). */
async function saveTokenDays() {
  error.value = ''
  try {
    const settings = await api.saveSignInSettings({ ssoTokenDays: Number(ssoTokenDays.value) })
    ssoTokenDays.value = savedTokenDays.value = settings.ssoTokenDays
    toast.add({ title: 'Saved.', color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The setting couldn\'t be saved.')
  }
}

async function copy(text: string) {
  await navigator.clipboard.writeText(text)
  toast.add({ title: 'Copied.', color: 'success', icon: 'copy' })
}
</script>

<template>
  <StudioPage narrow title="Sign-in" description="How people sign in to the Studio: identity providers (OpenID Connect), and passwords. Multi-factor sign-in through a provider is set up there; passwords can ask for an authenticator code too.">
    <TAlert v-if="error" color="error" :title="error" />

    <TCard title="Passwords">
      <TSwitch :model-value="breakGlassOnly" label="Only break-glass admins sign in with a password" @update:model-value="setBreakGlassOnly" />
      <p class="text-secondary small mt-2 mb-0">
        Everyone else signs in through an identity provider. Break-glass admins always keep their password, so someone can sign in when a provider is down.
      </p>
      <TSwitch :model-value="requireSecondFactor" label="Break-glass admins need a second factor" class="mt-3" @update:model-value="setRequireSecondFactor"
        data-testid="require-second-factor" />
      <p class="text-secondary small mt-2 mb-0">
        A code from an authenticator app, after the password. One without an authenticator sets it up at their next sign-in, before anything else.
        Anyone else with a password can turn one on from Account.
      </p>
    </TCard>

    <TCard title="Access tokens">
      <TFormField label="Tokens for people who sign in through an identity provider last"
        description="Their CLI tokens (gears login, or made on the Account page) stop working after this many days, so someone removed at the provider loses access in time. Older tokens stop too. Break-glass admins' tokens aren't limited.">
        <div class="d-flex align-items-center gap-2">
          <TInput v-model="ssoTokenDays" type="number" min="1" max="365" class="w-auto" aria-label="Days" />
          <span>days</span>
          <TButton variant="outline" label="Save" :disabled="Number(ssoTokenDays) === savedTokenDays" @click="saveTokenDays" />
        </div>
      </TFormField>
    </TCard>

    <TCard flush>
      <template #header>
        <div class="d-flex w-100 align-items-start justify-content-between gap-2">
          <div>
            <h3 class="card-title">Identity providers</h3>
            <p class="card-subtitle mb-0">Each one is a button on the sign-in page. People link one from their Account page, or an admin lets it create users.</p>
          </div>
          <div class="d-flex gap-2">
            <TDropdown v-if="editing === null" :items="addItems" align="end" icon="plus" label="Add a provider" color="primary" />
          </div>
        </div>
      </template>
      <TTable card :rows="providers" :columns="columns" empty="No identity providers yet.">
        <template #name-cell="{ row }">
          <div class="d-flex align-items-center gap-2">
            <span class="fw-medium">{{ row.name }}</span>
            <TBadge :color="row.enabled ? 'success' : 'neutral'" :label="row.enabled ? 'On' : 'Off'" />
            <TBadge v-if="row.kind === 'Saml'" color="neutral" variant="soft" label="SAML" />
            <TBadge v-else-if="row.kind === 'GitHub'" color="neutral" variant="soft" label="GitHub" />
            <TBadge v-else-if="row.vendor !== 'Generic'" color="neutral" variant="soft" :label="row.vendor === 'Entra' ? 'Entra ID' : row.vendor" />
            <TBadge v-if="!row.included" color="warning" label="Not in this edition" />
          </div>
          <div class="text-secondary small font-monospace">{{ row.slug }}</div>
        </template>
        <template #issuer-cell="{ row }"><span class="font-monospace small">{{ row.issuer }}</span></template>
        <template #signIn-cell="{ row }">
          <span class="small">{{ [row.justInTime ? 'Created at first sign-in' : null, row.linkByVerifiedEmail ? 'Linked by verified email' : null].filter(Boolean).join(', ') || 'Linked by hand' }}</span>
        </template>
        <template #links-cell="{ row }">{{ row.links }}</template>
        <template #mappings-cell="{ row }">{{ row.mappings }}</template>
        <template #actions-cell="{ row }">
          <div class="d-flex justify-content-end gap-1">
            <TButton size="sm" color="neutral" variant="ghost" icon="pencil" label="Edit" :aria-label="`Edit ${row.name}`" @click="edit(row)" />
            <TButton size="sm" color="error" variant="ghost" icon="trash" label="Remove" :aria-label="`Remove ${row.name}`" @click="remove(row)" />
          </div>
        </template>
      </TTable>
    </TCard>

    <TCard v-if="editing" :title="formTitle">
      <TAlert v-if="formError" color="error" :title="formError" class="mb-3" style="white-space: pre-line" />
      <div class="vstack gap-3">
        <div class="d-flex gap-3">
          <TFormField label="Name" description="On the sign-in button." required class="flex-fill mb-0">
            <TInput v-model="form.name" aria-label="Name" @update:model-value="nameChanged" />
          </TFormField>
          <TFormField label="Slug" description="In its addresses." required class="flex-fill mb-0">
            <TInput v-model="form.slug" class="font-monospace" aria-label="Slug" @update:model-value="slugTouched = true" />
          </TFormField>
        </div>

        <template v-if="isSaml">
          <TFormField label="The provider's metadata" description="Its address (FusionAuth: Tenants › SAML, or the application's SAML tab), to fill in what follows.">
            <div class="d-flex gap-2">
              <TInput v-model="form.samlMetadataUrl" class="font-monospace flex-fill" placeholder="https://auth.example.com/samlv2/metadata/…" aria-label="Metadata address" />
              <TButton variant="outline" icon="download" label="Read" :loading="reading" :disabled="!form.samlMetadataUrl.trim()" @click="readMetadata(false)" />
            </div>
          </TFormField>
          <details>
            <summary class="text-secondary">Or paste the metadata</summary>
            <div class="vstack gap-2 mt-2">
              <TTextarea v-model="metadataXml" :rows="5" class="font-monospace small" aria-label="Metadata XML" />
              <div><TButton variant="outline" icon="file-import" label="Read" :loading="reading" :disabled="!metadataXml.trim()" @click="readMetadata(true)" /></div>
            </div>
          </details>
          <TAlert v-if="metadata?.ok" color="success" icon="check" title="The metadata has what Gears needs."
            :description="`${metadata.certificateDetails.length} signing certificate${metadata.certificateDetails.length === 1 ? '' : 's'}; ${metadata.sloUrl ? 'single logout offered' : 'no single logout'}.`" />
          <TAlert v-else-if="metadata" color="error" title="The metadata isn't ready for Gears." :description="metadata.problems.join(' ')" />

          <TFormField label="The provider's entity id" required>
            <TInput v-model="form.issuer" class="font-monospace" aria-label="Entity id" />
          </TFormField>
          <TFormField label="Single sign-on address" description="HTTP-Redirect: Gears sends its signed requests here." required>
            <TInput v-model="form.samlSsoUrl" class="font-monospace" aria-label="Single sign-on address" />
          </TFormField>
          <TFormField label="Signing certificates" description="Base64 or PEM. Gears trusts only these: when the provider changes its certificate, read its metadata again." required>
            <TTextarea v-model="form.samlCertificates" :rows="3" class="font-monospace small" aria-label="Signing certificates" />
          </TFormField>
          <ul v-if="saved?.saml?.certificateDetails.length && form.samlCertificates === saved.saml.certificates" class="small text-secondary mb-0">
            <li v-for="c in saved.saml.certificateDetails" :key="c.thumbprint">{{ c.subject }}, until {{ new Date(c.notAfter).toLocaleDateString() }}</li>
          </ul>

          <TFormField label="Gears' entity id" :description="`What the provider knows Gears by. Empty for ${defaultEntityId}.`">
            <TInput v-model="form.clientId" class="font-monospace" :placeholder="defaultEntityId" aria-label="Gears' entity id" />
          </TFormField>
          <TFormField v-for="uri in samlUris" :key="uri.label" :label="uri.label" :description="uri.description" class="mb-0">
            <div class="d-flex gap-2">
              <TInput :model-value="uri.value" readonly class="font-monospace flex-fill" :aria-label="uri.label" />
              <TButton variant="outline" color="neutral" icon="copy" label="Copy" :disabled="!form.slug" @click="copy(uri.value)" />
            </div>
          </TFormField>

          <TSwitch v-model="form.signOutAtProvider" label="Single logout"
            description="Signing out of Gears signs out at the provider, and the provider's signed logout requests end Gears sessions. Register the single logout address there too." />
          <TFormField v-if="form.signOutAtProvider" label="The provider's single logout address" description="HTTP-Redirect." required>
            <TInput v-model="form.samlSloUrl" class="font-monospace" aria-label="The provider's single logout address" />
          </TFormField>
          <TSwitch v-model="form.trustEmails" label="Count its emails as verified"
            description="SAML doesn't say whether an email is the user's. Turn this on only if the provider checks them: linking by email and email domains need it." />
        </template>

        <template v-else>
        <TFormField v-if="isGitHub" label="GitHub's address" required
          description="https://github.com, or your GitHub Enterprise Server. Register an OAuth app there (Settings › Developer settings › OAuth Apps) with the redirect URI below.">
          <TInput v-model="form.issuer" class="font-monospace" placeholder="https://github.com" aria-label="GitHub's address" />
        </TFormField>
        <template v-else>
        <TFormField label="Issuer" required
          :description="isGoogle ? 'Register Gears in the Google Cloud console (APIs & Services › Credentials › OAuth client ID, a web application).'
            : 'The provider\'s address, as its discovery document names it (Pocket ID: its URL; Entra: https://login.microsoftonline.com/{tenant id}/v2.0, or organizations for any tenant).'">
          <div class="d-flex gap-2">
            <TInput v-model="form.issuer" class="font-monospace flex-fill" placeholder="https://id.example.com" aria-label="Issuer" />
            <TButton variant="outline" icon="plug-connected" label="Check" :loading="checking" :disabled="!form.issuer.trim()" @click="check" />
          </div>
        </TFormField>
        <TAlert v-if="discovery?.ok" color="success" icon="check" title="The provider answers, and offers what Gears needs."
          :description="`${discovery.keys} signing key${discovery.keys === 1 ? '' : 's'}; ${discovery.pkce ? 'PKCE' : 'no PKCE'}; logout: ${[discovery.backChannelLogout ? 'back-channel' : null, discovery.frontChannelLogout ? 'front-channel' : null, discovery.endSessionEndpoint ? 'sign-out page' : null].filter(Boolean).join(', ') || 'none'}.`" />
        <TAlert v-else-if="discovery" color="error" title="The provider isn't ready for Gears." :description="discovery.problems.join(' ')" />
        <TFormField v-if="entraMultiTenant" label="Allowed tenants" required
          description="The directory (tenant) ids whose people may sign in, separated by spaces. Tokens from any other tenant are refused.">
          <TInput v-model="form.allowedTenants" class="font-monospace" placeholder="00000000-0000-0000-0000-000000000000" aria-label="Allowed tenants" />
        </TFormField>
        <TAlert v-if="form.vendor === 'Entra' || vendorOf(form.issuer, form.vendor) === 'Entra'" color="info" icon="info-circle"
          title="Entra: people are known by their object id."
          description="For groups, add the groups claim in the app's Token configuration (group ids). Past 200 groups Gears reads them from Microsoft Graph, which needs the GroupMember.Read.All permission." />
        <TAlert v-if="isGoogle" color="info" icon="info-circle" title="Google: the groups are the Workspace domain."
          description="Google sends no groups. Map the Workspace domain (the hd claim, such as example.com) to roles; personal Gmail accounts have none." />
        </template>
        <TAlert v-if="isGitHub" color="info" icon="info-circle" title="GitHub: people are known by their user id."
          description="Their groups are their organizations (acme) and teams (acme/ops). The read:org scope is needed for them, and an organization may need to grant the app access." />

        <TFormField label="Redirect URI" description="Register this at the provider, for the client below.">
          <div class="d-flex gap-2">
            <TInput :model-value="redirectUri" readonly class="font-monospace flex-fill" aria-label="Redirect URI" />
            <TButton variant="outline" color="neutral" icon="copy" label="Copy" :disabled="!form.slug" @click="copy(redirectUri)" />
          </div>
        </TFormField>
        <div class="d-flex gap-3">
          <TFormField label="Client ID" required class="flex-fill mb-0">
            <TInput v-model="form.clientId" class="font-monospace" autocomplete="off" aria-label="Client ID" />
          </TFormField>
          <TFormField label="Client secret" :description="hasSecret ? 'Saved: empty keeps it.' : 'Gears signs in as a confidential client.'" class="flex-fill mb-0">
            <TInput v-model="form.clientSecret" type="password" autocomplete="off" :placeholder="hasSecret ? '••••••••' : ''" aria-label="Client secret" />
          </TFormField>
        </div>

        <details v-if="!isGitHub">
          <summary class="text-secondary">Logout</summary>
          <div class="vstack gap-3 mt-3">
            <TSwitch v-model="form.signOutAtProvider" label="Signing out of Gears signs out at the provider too"
              description="Goes on to its sign-out page. Turn it off for providers people use for more than Gears, such as Google." />
            <TFormField v-for="uri in logoutUris" :key="uri.label" :label="uri.label" :description="uri.description" class="mb-0">
              <div class="d-flex gap-2">
                <TInput :model-value="uri.value" readonly class="font-monospace flex-fill" :aria-label="uri.label" />
                <TButton variant="outline" color="neutral" icon="copy" label="Copy" :disabled="!form.slug" @click="copy(uri.value)" />
              </div>
            </TFormField>
          </div>
        </details>
        </template>

        <TSwitch v-model="form.justInTime" label="Create a Gears user at someone's first sign-in" />
        <TSwitch v-if="form.justInTime" v-model="form.allowUnmapped" label="Let in people it created whose groups match no mapping"
          description="Off: once it has group mappings, only people in a mapped group are created and let in. People linked by hand always are." />
        <TSwitch v-model="form.linkByVerifiedEmail" label="Link an existing user with the same verified email" />
        <TFormField label="Allowed email domains"
          description="For new users and linking by email: example.com, example.org. Needed for linking by email. At providers anyone can join (Google, GitHub, Entra for any tenant), new users need a domain here or a mapped group. With domains, the email must be verified (Google: the Workspace domain).">
          <TInput v-model="form.allowedDomains" placeholder="example.com" aria-label="Allowed email domains" />
        </TFormField>

        <details>
          <summary class="text-secondary">{{ isSaml ? 'Attributes' : isGitHub ? 'Scopes' : 'Claims, scopes and a second factor' }}</summary>
          <div class="vstack gap-3 mt-3">
            <TFormField v-if="!isSaml" label="Scopes" class="mb-0">
              <TInput v-model="form.scopes" class="font-monospace" aria-label="Scopes" />
            </TFormField>
            <div v-if="!isGitHub" class="d-flex gap-3">
              <TFormField :label="isSaml ? 'Email attribute' : 'Email claim'" class="flex-fill mb-0"><TInput v-model="form.emailClaim" class="font-monospace" aria-label="Email claim" /></TFormField>
              <TFormField :label="isSaml ? 'Name attribute' : 'Name claim'" class="flex-fill mb-0"><TInput v-model="form.nameClaim" class="font-monospace" aria-label="Name claim" /></TFormField>
              <TFormField :label="isSaml ? 'Groups attribute' : 'Groups claim'" class="flex-fill mb-0"><TInput v-model="form.groupsClaim" class="font-monospace" aria-label="Groups claim" /></TFormField>
            </div>
            <TFormField v-if="isSaml" label="Subject attribute"
              description="The attribute holding the user's immutable id. Empty for the persistent NameID (FusionAuth: the user's id). Never an email." class="mb-0">
              <TInput v-model="form.subjectAttribute" class="font-monospace" aria-label="Subject attribute" />
            </TFormField>
            <template v-if="!isSaml && !isGitHub">
            <TFormField label="Require a second factor (amr)" description="A token must carry one of these amr values, such as mfa, otp or hwk. Empty for no requirement." class="mb-0">
              <TInput v-model="form.requiredAmr" class="font-monospace" aria-label="Required amr values" />
            </TFormField>
            <TFormField label="acr_values" description="Asked of the provider at sign-in, if it needs one for a second factor." class="mb-0">
              <TInput v-model="form.acrValues" class="font-monospace" aria-label="acr_values" />
            </TFormField>
            </template>
          </div>
        </details>

        <TSwitch v-model="form.enabled" label="On: show it on the sign-in page" />

        <GroupMappingsPanel v-if="saved" :key="saved.id" :provider-id="saved.id" :groups-claim="form.groupsClaim || 'groups'"
          class="border-top pt-3" @changed="load" />
        <ScimPanel v-if="saved" :key="`scim-${saved.id}`" :provider="saved" class="border-top pt-3" @changed="load" />
        <p v-if="!saved" class="text-secondary small mb-0">Save the provider to map its groups to Gears groups and admin, and to provision over SCIM.</p>
      </div>
      <div class="d-flex justify-content-end gap-2 mt-3">
        <TButton color="neutral" variant="ghost" label="Cancel" @click="editing = null" />
        <TButton icon="device-floppy" label="Save" :loading="busy" @click="save" />
      </div>
    </TCard>
  </StudioPage>
</template>
