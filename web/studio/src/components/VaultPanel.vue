<script setup lang="ts">
// Vault: the secrets and credentials of the environment selected in the top bar, stored in its
// Project Database with their values encrypted by the environment's key. The list never carries
// values; Builders and up add, change, reveal and delete secrets. Promotion brings the names to
// the next environment without values, to be set there. The app's code reads them by name
// (IGearsVault, in the API project's GearsVault.cs).
import { computed, ref, watch } from 'vue'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type VaultSecret } from '../api'
import CredentialModal from './CredentialModal.vue'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const secrets = ref<VaultSecret[]>([])
const unavailable = ref('')
const error = ref('')
const loading = ref(false)
const busy = ref<string | null>(null)
// The credential shapes the environment knows, by key: their names, and whether they have a test.
const shapeNames = ref<Record<string, { name: string; testable: boolean }>>({})
const shapeOf = (secret: VaultSecret) => secret.shape ? shapeNames.value[secret.shape.toLowerCase()] ?? null : null
// Values revealed on this page, by name; forgotten when the environment changes.
const revealed = ref<Record<string, string | null>>({})

async function load() {
  loading.value = true
  error.value = ''
  try {
    const listing = await api.vault(props.projectId, session.environment)
    unavailable.value = listing.available ? '' : listing.message ?? ''
    secrets.value = listing.secrets
    // Which credentials' shapes have a test, and what they're called.
    if (listing.secrets.some(s => s.shape)) {
      const known = await api.integrations(props.projectId, session.environment).catch(() => null)
      shapeNames.value = Object.fromEntries([...(known?.shapes ?? []), ...(known?.integrations ?? []).flatMap(i => i.credentials)]
        .map(s => [s.key.toLowerCase(), { name: s.name, testable: s.testable }]))
    }
  } catch (e) {
    error.value = errorText(e, 'The vault couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, () => {
  revealed.value = {}
  load()
}, { immediate: true })

const search = ref('')
const shown = computed(() => {
  const text = search.value.trim().toLowerCase()
  return secrets.value.filter(s => !text || s.name.toLowerCase().includes(text) || (s.description ?? '').toLowerCase().includes(text))
})
const missing = computed(() => secrets.value.filter(s => !s.hasValue).length)

const columns: TableColumn<VaultSecret>[] = [
  { key: 'name', label: 'Name' },
  { key: 'value', label: 'Value' },
  { key: 'updatedAt', label: 'Updated' },
  { key: 'actions', label: '', align: 'end' }
]

// ---- Reveal ----
async function reveal(secret: VaultSecret) {
  busy.value = secret.name
  error.value = ''
  try {
    const result = await api.revealSecret(props.projectId, session.environment, secret.name)
    revealed.value = { ...revealed.value, [secret.name]: result.value }
  } catch (e) {
    error.value = errorText(e, `${secret.name}'s value couldn't be read.`)
  } finally {
    busy.value = null
  }
}
function hide(secret: VaultSecret) {
  const { [secret.name]: _, ...rest } = revealed.value
  revealed.value = rest
}

// ---- Add and edit ----
const editorOpen = ref(false)
const editing = ref<VaultSecret | null>(null)
const form = ref({ name: '', description: '', value: '' })
const saving = ref(false)
const formError = ref('')
function add() {
  editing.value = null
  form.value = { name: '', description: '', value: '' }
  formError.value = ''
  editorOpen.value = true
}
function edit(secret: VaultSecret) {
  // A credential is edited as its shape's form.
  if (secret.shape) {
    credentialName.value = secret.name
    credentialOpen.value = true
    return
  }
  editing.value = secret
  form.value = { name: secret.name, description: secret.description ?? '', value: '' }
  formError.value = ''
  editorOpen.value = true
}
async function save() {
  saving.value = true
  formError.value = ''
  try {
    const name = form.value.name.trim()
    // Editing with no new value keeps the current one.
    const value = form.value.value.length || !editing.value ? form.value.value : undefined
    await api.setSecret(props.projectId, session.environment, name, form.value.description.trim() || null, value)
    hide({ name } as VaultSecret)
    editorOpen.value = false
    toast.add({ title: editing.value ? `${name} is saved.` : `${name} is added.`, description: `In ${environmentName(session.environment)}'s vault.`, color: 'success', icon: 'check' })
    await load()
  } catch (e) {
    formError.value = errorText(e, 'The secret couldn\'t be saved.')
  } finally {
    saving.value = false
  }
}

// ---- Credentials: one secret of a shape's fields ----
const credentialOpen = ref(false)
const credentialName = ref<string | null>(null)
function addCredential() {
  credentialName.value = null
  credentialOpen.value = true
}
async function credentialSaved(name: string) {
  hide({ name } as VaultSecret)
  await load()
}
async function test(secret: VaultSecret) {
  busy.value = secret.name
  error.value = ''
  try {
    const result = await api.testCredential(props.projectId, session.environment, secret.name)
    toast.add({
      title: result.succeeded ? `${secret.name} signed in.` : `${secret.name} didn't sign in.`, description: result.message,
      color: result.succeeded ? 'success' : 'warning', icon: result.succeeded ? 'circle-check' : 'alert-triangle'
    })
  } catch (e) {
    error.value = errorText(e, `${secret.name} couldn't be tested.`)
  } finally {
    busy.value = null
  }
}

// ---- Delete ----
async function remove(secret: VaultSecret) {
  if (!confirm(`Delete ${secret.name} from ${environmentName(session.environment)}'s vault? Code that reads it gets nothing from then on. This can't be undone.`)) return
  busy.value = secret.name
  error.value = ''
  try {
    await api.deleteSecret(props.projectId, session.environment, secret.name)
    hide(secret)
    await load()
  } catch (e) {
    error.value = errorText(e, `${secret.name} couldn't be deleted.`)
  } finally {
    busy.value = null
  }
}

const example = `public class PaymentsController(IGearsVault vault) : ControllerBase
{
    [Authorize, HttpPost("charge")]
    public IActionResult Charge()
    {
        var apiKey = vault.Require("Stripe.ApiKey");
        ...
    }
}`
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />

    <TCard v-if="unavailable" class="mb-0">
      <TEmpty icon="database-off" :title="`${environmentName(session.environment)} has no vault yet`" :description="unavailable" />
    </TCard>

    <template v-else>
      <TAlert v-if="missing" color="warning" icon="alert-triangle" class="mb-0"
        :title="`${missing} ${missing === 1 ? 'secret has' : 'secrets have'} no value in ${environmentName(session.environment)}.`"
        :description="canEdit ? 'Promotion brings secrets\' names without their values. Set them here; until then the app gets nothing for them.' : 'A Builder sets them here; until then the app gets nothing for them.'" />

      <TCard flush class="mb-0">
        <div class="d-flex flex-wrap gap-2 p-3">
          <TInput v-model="search" icon="search" placeholder="Search names and descriptions" style="max-width: 22rem" />
          <span class="ms-auto small text-secondary align-self-center">
            {{ shown.length.toLocaleString() }} {{ shown.length === 1 ? 'secret' : 'secrets' }}
          </span>
          <TButton v-if="canEdit" color="neutral" variant="soft" icon="id-badge-2" label="Add credential" @click="addCredential" />
          <TButton v-if="canEdit" icon="plus" label="Add secret" @click="add" />
        </div>
        <div class="table-responsive">
          <TTable :rows="shown" :columns="columns" row-key="name" :loading="loading" class="mb-0"
            :empty="search ? 'No secrets match.' : `${environmentName(session.environment)}'s vault is empty.`">
            <template #name-cell="{ row }">
              <div class="text-break"><span class="fw-medium font-monospace">{{ row.name }}</span>
                <TBadge v-if="row.shape" color="info" variant="soft" icon="id-badge-2" :label="shapeOf(row)?.name ?? row.shape" class="ms-1" title="A credential: its fields, as one secret" />
              </div>
              <div v-if="row.description" class="small text-secondary">{{ row.description }}</div>
            </template>
            <template #value-cell="{ row }">
              <TBadge v-if="!row.hasValue" color="warning" label="Not set" />
              <div v-else-if="row.name in revealed" class="d-flex align-items-center gap-1">
                <code class="text-break" style="white-space: pre-wrap; max-width: 28rem">{{ revealed[row.name] }}</code>
                <TCopyButton :text="revealed[row.name] ?? ''" icon-only />
                <TButton size="sm" variant="ghost" color="neutral" icon="eye-off" square aria-label="Hide the value" title="Hide" @click="hide(row)" />
              </div>
              <div v-else class="d-flex align-items-center gap-1">
                <span class="text-secondary" aria-label="Hidden">••••••••</span>
                <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" icon="eye" square :loading="busy === row.name"
                  :aria-label="`Reveal ${row.name}`" title="Reveal" @click="reveal(row)" />
              </div>
            </template>
            <template #updatedAt-cell="{ row }">
              <div class="small text-nowrap">{{ row.updatedAt ? formatDate(row.updatedAt) : '—' }}</div>
              <div v-if="row.updatedBy" class="small text-secondary">{{ row.updatedBy }}</div>
            </template>
            <template #actions-cell="{ row }">
              <div v-if="canEdit" class="d-flex justify-content-end gap-1">
                <TButton v-if="shapeOf(row)?.testable" size="sm" variant="ghost" color="neutral" icon="plug-connected" square :loading="busy === row.name"
                  :aria-label="`Test ${row.name}`" title="Test: sign in with it" @click="test(row)" />
                <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Edit ${row.name}`" title="Edit" @click="edit(row)" />
                <TButton size="sm" variant="ghost" color="error" icon="trash" square :disabled="busy === row.name"
                  :aria-label="`Delete ${row.name}`" title="Delete" @click="remove(row)" />
              </div>
            </template>
          </TTable>
        </div>
      </TCard>

      <TCard title="Using secrets in the app" subtitle="The app's code reads them by name; values are decrypted in the app, never sent to the browser." class="mb-0">
        <p class="small text-secondary">
          Inject <code>IGearsVault</code> (in the API project's <code>GearsVault.cs</code>) and call <code>Get</code> or
          <code>Require</code>. Gears gives the app the environment's key when it starts the app.
        </p>
        <pre class="small mb-0"><code>{{ example }}</code></pre>
      </TCard>
    </template>

    <CredentialModal v-model:open="credentialOpen" :project-id="projectId" :name="credentialName" @saved="credentialSaved" />

    <TModal v-model:open="editorOpen" :title="editing ? `Edit ${editing.name}` : 'Add a secret'">
      <div class="vstack gap-3">
        <TAlert v-if="formError" color="error" :title="formError" class="mb-0" />
        <TFormField label="Name" description="Letters, digits, dots, dashes, underscores and colons, such as Stripe.ApiKey. Code reads it by this name.">
          <TInput v-model="form.name" :disabled="!!editing" placeholder="Stripe.ApiKey" autofocus />
        </TFormField>
        <TFormField label="Description" description="What it's for. Promotion brings it to the next environment with the name.">
          <TInput v-model="form.description" placeholder="The live API key for payments" />
        </TFormField>
        <TFormField label="Value" :description="editing ? (editing.hasValue ? 'Leave it empty to keep the current value.' : 'It has no value yet.') : 'Stored encrypted. It can be empty for now.'">
          <TTextarea v-model="form.value" :rows="3" autoresize class="font-monospace" :placeholder="editing?.hasValue ? 'Unchanged' : ''" />
        </TFormField>
      </div>
      <template #footer="{ close }">
        <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
        <TButton icon="check" :label="editing ? 'Save' : 'Add'" :loading="saving" :disabled="!form.name.trim()" @click="save" />
      </template>
    </TModal>
  </div>
</template>
