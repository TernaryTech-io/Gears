<script setup lang="ts">
// Mail: the mail server of the environment selected in the top bar, which its workflows' Email
// nodes send through. Each environment has its own (Development can send to a mail catcher), kept
// by Gears rather than in git, so promotion doesn't bring it. The password is a secret in the
// environment's Vault, picked here by name. Builders and up set it up and send a test email to
// themselves.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type MailSecurity, type MailServerInfo, type MailServerSettings } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const info = ref<MailServerInfo | null>(null)
const secrets = ref<string[]>([])
const error = ref('')
const loading = ref(false)
const saving = ref(false)
const testing = ref(false)

const blank = (): MailServerSettings => ({ host: '', port: 587, security: 'Auto', user: null, passwordSecret: null, fromAddress: '', fromName: null })
const form = ref<MailServerSettings>(blank())
const signIn = ref(true)

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [server, vault] = await Promise.all([
      api.mailServer(props.projectId, session.environment),
      api.vault(props.projectId, session.environment).catch(() => null)
    ])
    info.value = server
    secrets.value = vault?.secrets.map(s => s.name) ?? []
    form.value = server.settings ? { ...server.settings } : blank()
    signIn.value = server.settings ? !!server.settings.user : true
  } catch (e) {
    error.value = errorText(e, 'The mail server couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, load, { immediate: true })

const environment = computed(() => environmentName(session.environment))
const configured = computed(() => !!info.value?.settings)
const dirty = computed(() => JSON.stringify(normalized()) !== JSON.stringify(info.value?.settings ?? null))

const securityItems: { label: string; value: MailSecurity; description: string }[] = [
  { label: 'Automatic', value: 'Auto', description: 'TLS on port 465; otherwise STARTTLS when the server offers it' },
  { label: 'STARTTLS', value: 'StartTls', description: 'Required, usually on port 587' },
  { label: 'TLS', value: 'Tls', description: 'From the start, usually on port 465' },
  { label: 'None', value: 'None', description: 'Only for a mail catcher on this machine or network' }
]
const secretItems = computed(() => {
  const items: { label: string; value: string; icon?: string; description?: string }[] = secrets.value.map(name => ({ label: name, value: name, icon: 'key' }))
  const current = form.value.passwordSecret
  if (current && !secrets.value.includes(current))
    items.unshift({ label: current, value: current, icon: 'alert-triangle', description: `Not in ${environment.value}'s Vault` })
  return [{ label: 'None', value: '' }, ...items]
})

function normalized(): MailServerSettings {
  const f = form.value
  return {
    host: f.host.trim(),
    port: Number(f.port) || 0,
    security: f.security,
    user: signIn.value && f.user?.trim() ? f.user.trim() : null,
    passwordSecret: signIn.value && f.user?.trim() && f.passwordSecret ? f.passwordSecret : null,
    fromAddress: f.fromAddress.trim(),
    fromName: f.fromName?.trim() || null
  }
}

async function save() {
  saving.value = true
  error.value = ''
  try {
    info.value = await api.saveMailServer(props.projectId, session.environment, normalized())
    form.value = { ...info.value.settings! }
    toast.add({ title: 'The mail server is saved.', description: `${environment.value}'s Email nodes send through it.`, color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The mail server couldn\'t be saved.')
  } finally {
    saving.value = false
  }
}

async function test() {
  testing.value = true
  error.value = ''
  try {
    const sent = await api.testMailServer(props.projectId, session.environment)
    toast.add({ title: `A test email is on its way to ${sent.to}.`, description: `${sent.server} took it.`, color: 'success', icon: 'mail-check' })
  } catch (e) {
    error.value = errorText(e, 'The test email couldn\'t be sent.')
  } finally {
    testing.value = false
  }
}

async function remove() {
  if (!confirm(`Remove ${environment.value}'s mail server? Its workflows' Email nodes fail until one is set up again.`)) return
  saving.value = true
  error.value = ''
  try {
    await api.deleteMailServer(props.projectId, session.environment)
    await load()
  } catch (e) {
    error.value = errorText(e, 'The mail server couldn\'t be removed.')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />
    <TAlert v-if="info?.problem" color="warning" icon="alert-triangle" :title="info.problem" class="mb-0"
      description="Set its value in the Vault (Environment › Vault) for this environment." />

    <TCard title="Mail server" class="mb-0"
      :subtitle="!info ? undefined : configured ? `${environment}'s Email nodes send through it.` : `${environment} has no mail server yet, so its Email nodes fail. Set one up here.`">
      <p v-if="!info" class="small text-secondary mb-0">{{ loading ? 'Loading…' : '' }}</p>
      <div v-else class="row g-3">
        <div class="col-md-8">
          <TFormField label="Server" description="The SMTP server's host name." required>
            <TInput v-model="form.host" placeholder="smtp.example.com" :disabled="!canEdit || loading" />
          </TFormField>
        </div>
        <div class="col-md-4">
          <TFormField label="Port" description="Usually 587, or 465." required>
            <TInput v-model.number="form.port" type="number" min="1" max="65535" :disabled="!canEdit || loading" />
          </TFormField>
        </div>
        <div class="col-md-8">
          <TFormField label="Security">
            <TSelect v-model="form.security" :items="securityItems" :disabled="!canEdit || loading" aria-label="Security" />
          </TFormField>
        </div>
        <div class="col-12">
          <TSwitch v-model="signIn" label="Sign in to the server" :disabled="!canEdit || loading" class="mb-0" />
        </div>
        <template v-if="signIn">
          <div class="col-md-6">
            <TFormField label="User">
              <TInput :model-value="form.user ?? ''" placeholder="orders@example.com" :disabled="!canEdit || loading" @update:model-value="v => form.user = String(v ?? '')" />
            </TFormField>
          </div>
          <div class="col-md-6">
            <TFormField label="Password" :description="`A secret in ${environment}'s Vault: each environment has its own.`">
              <TSelect :model-value="form.passwordSecret ?? ''" :items="secretItems" :disabled="!canEdit || loading" aria-label="Password"
                @update:model-value="v => form.passwordSecret = v ? String(v) : null" />
            </TFormField>
          </div>
        </template>
        <div class="col-md-6">
          <TFormField label="From address" description="The address emails come from." required>
            <TInput v-model="form.fromAddress" placeholder="orders@example.com" :disabled="!canEdit || loading" />
          </TFormField>
        </div>
        <div class="col-md-6">
          <TFormField label="From name">
            <TInput :model-value="form.fromName ?? ''" placeholder="Example Shop" :disabled="!canEdit || loading" @update:model-value="v => form.fromName = String(v ?? '')" />
          </TFormField>
        </div>
      </div>
      <div v-if="info?.updatedAt" class="small text-secondary mt-3">
        Changed {{ formatDate(info.updatedAt) }}<template v-if="info.updatedBy"> by {{ info.updatedBy }}</template>.
      </div>
      <template v-if="canEdit" #footer>
        <div class="d-flex flex-wrap gap-2">
          <TButton icon="check" label="Save" :loading="saving" :disabled="!dirty || !form.host.trim() || !form.fromAddress.trim()" @click="save" />
          <TButton icon="send" variant="outline" color="neutral" label="Send a test email" :loading="testing" :disabled="!configured || dirty"
            :title="dirty ? 'Save first' : 'Sends a test email to you'" @click="test" />
          <TButton v-if="configured" class="ms-auto" icon="trash" variant="ghost" color="error" label="Remove" :disabled="saving" @click="remove" />
        </div>
      </template>
    </TCard>

    <TCard title="Sending from a workflow" class="mb-0">
      <p class="small text-secondary mb-2">
        A workflow's <strong>Email</strong> node sends through the mail server of the environment it runs in, so
        Development can send to a test inbox and Production to customers. An Execute step never sends: it shows what a run would send.
      </p>
      <p class="small text-secondary mb-0">
        For Development, a mail catcher such as Mailpit on <code>localhost</code> port <code>1025</code>, with Security set to None
        and no sign-in, keeps test emails from leaving the machine.
      </p>
    </TCard>
  </div>
</template>
