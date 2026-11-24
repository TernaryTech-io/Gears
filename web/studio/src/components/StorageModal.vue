<script setup lang="ts">
// A storage's definition in .gears/storage.json, saved to Development as a commit (no build):
// its kind (Gears' folders, or an integration's), its name, managed or connected, read-only, its
// upload limit, and the credential it signs in with. The name and kind can't change once it's
// added: its files are recorded under its name. Where it is in each environment is its location,
// set apart (StorageLocationModal).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type StorageKind, type StorageView, type VaultSecret } from '../api'
import CredentialModal from './CredentialModal.vue'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; storage: StorageView | null; kinds: StorageKind[] }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [view: StorageView, added: boolean] }>()
const toast = useToast()

const form = ref({ kind: '', name: '', description: '', managed: true, readOnly: false, maxUploadMb: '' as string | number, credential: '' })
const secrets = ref<VaultSecret[]>([])
const saving = ref(false)
const error = ref('')
const editing = computed(() => !!props.storage)

async function loadSecrets() {
  secrets.value = await api.vault(props.projectId, session.environment).then(v => v.secrets).catch(() => [])
}

watch(open, value => {
  if (!value) return
  error.value = ''
  const s = props.storage?.storage
  form.value = s
    ? { kind: s.kind, name: s.name, description: s.description ?? '', managed: s.managed, readOnly: s.readOnly, maxUploadMb: s.maxUploadMb ?? '', credential: s.credential ?? '' }
    : { kind: '', name: '', description: '', managed: true, readOnly: false, maxUploadMb: '', credential: '' }
  loadSecrets()
}, { immediate: true })

const kind = computed(() => props.kinds.find(k => k.kind.toLowerCase() === form.value.kind.toLowerCase()) ?? null)
const kindItems = computed(() => [
  { label: 'Pick a kind', value: '' },
  ...props.kinds.map(k => ({ label: k.name, value: k.kind, description: k.integration ? `From the ${k.integration} integration` : 'Gears\' own', icon: k.integration ? 'plug-connected' : 'folder' }))
])
// The credentials of the kind's shape in this environment's vault (the name is the same in every environment).
const credentialItems = computed(() => {
  const shape = kind.value?.credentials?.toLowerCase()
  const listed = secrets.value.filter(s => s.shape?.toLowerCase() === shape).map(s => ({ label: s.name, value: s.name, description: s.description ?? undefined }))
  if (form.value.credential && !listed.some(i => i.value === form.value.credential))
    listed.unshift({ label: form.value.credential, value: form.value.credential, description: `Not in ${environmentName(session.environment)}'s vault` })
  return [{ label: listed.length ? 'Pick a credential' : 'None of this kind yet', value: '' }, ...listed]
})
watch(() => form.value.managed, managed => { if (managed) form.value.readOnly = false })

const missing = computed(() => [
  ...(form.value.name.trim() ? [] : ['a name']),
  ...(kind.value ? [] : ['a kind']),
  ...(kind.value?.credentials && !form.value.credential ? ['a credential'] : [])
])

async function save() {
  saving.value = true
  error.value = ''
  try {
    const limit = form.value.maxUploadMb === '' ? null : Number(form.value.maxUploadMb)
    const storage = {
      name: form.value.name.trim(), kind: form.value.kind, description: form.value.description.trim() || null,
      managed: form.value.managed, readOnly: form.value.readOnly, maxUploadMb: limit, credential: form.value.credential || null
    }
    const view = editing.value ? await api.saveStorage(props.projectId, storage) : await api.addStorage(props.projectId, storage)
    toast.add({ title: `${view.storage.name} is ${editing.value ? 'saved' : 'added'}.`, description: 'Committed to Development: no build needed.', color: 'success', icon: 'check' })
    emit('saved', view, !editing.value)
    open.value = false
  } catch (e) {
    error.value = errorText(e, 'The storage couldn\'t be saved.')
  } finally {
    saving.value = false
  }
}

// ---- A credential added from here ----
const credentialOpen = ref(false)
async function credentialSaved(name: string) {
  await loadSecrets()
  form.value.credential = name
}
</script>

<template>
  <TModal v-model:open="open" :title="editing ? `Edit ${storage?.storage.name}` : 'Add a storage'">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField label="Kind" description="What it is: a folder or share, a bucket, or an integration's storage.">
        <TSelect v-model="form.kind" :items="kindItems" :disabled="editing" aria-label="Kind" />
      </TFormField>
      <p v-if="kind?.description" class="small text-secondary mb-0">{{ kind.description }}</p>
      <TFormField label="Name" description="The drive's name, and what its files are recorded under, so it can't change later. Letters, digits, dashes and underscores.">
        <TInput v-model="form.name" :disabled="editing" placeholder="Archive" />
      </TFormField>
      <TFormField label="Description">
        <TInput v-model="form.description" placeholder="Orders older than a year" />
      </TFormField>
      <TSwitch v-model="form.managed" label="Managed by the app"
        :description="form.managed ? 'Only Gears and the app write it, and Gears can make its folder or bucket in each environment.' : 'Connected: it\'s managed elsewhere, and other systems and people write it too. Gears points at what\'s there.'" />
      <TSwitch v-model="form.readOnly" label="Read-only" :disabled="form.managed"
        :description="form.managed ? 'A storage the app manages is written by it.' : 'Gears and the app only read it: uploads, moves and deletes are refused.'" />
      <TFormField label="Largest upload (MB)" description="Leave it empty for no limit of its own.">
        <TInput type="number" :model-value="String(form.maxUploadMb)" min="1" placeholder="No limit" @update:model-value="v => form.maxUploadMb = v ?? ''" />
      </TFormField>
      <TFormField v-if="kind?.credentials" label="Credential" required
        :description="`The vault credential it signs in with. Each environment's vault has its own of this name.`">
        <div class="d-flex gap-1">
          <TSelect class="flex-grow-1" v-model="form.credential" :items="credentialItems" aria-label="Credential" />
          <TButton color="neutral" variant="soft" icon="plus" label="New" title="Add a credential to this environment's vault" @click="credentialOpen = true" />
        </div>
      </TFormField>
      <TAlert v-if="session.environment !== 'development'" color="info" icon="info-circle" class="mb-0"
        title="Storages are saved to Development." :description="`Promotion brings them to ${environmentName(session.environment)}.`" />
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
      <TButton icon="check" :label="editing ? 'Save' : 'Add'" :loading="saving" :disabled="missing.length > 0"
        :title="missing.length ? `It needs ${missing.join(', ')}.` : undefined" @click="save" />
    </template>
  </TModal>
  <CredentialModal v-model:open="credentialOpen" :project-id="projectId" :name="null" @saved="credentialSaved" />
</template>
