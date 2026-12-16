<script setup lang="ts">
// A storage's definition in .gears/storage.json, saved to Development as a commit (no build):
// its kind (Gears' folders, or a connector's), its name, managed or connected, read-only, its
// upload limit, and the credential it signs in with. The name and kind can't change once it's
// added: its files are recorded under its name. Where it is in each environment is its location,
// set apart (StorageLocationModal). A connected storage is scanned by its Index pipeline, with
// these filters: only some folders, name patterns to take or leave, and hidden and temporary files.
// When no pipeline scans it yet, saving can make its Index pipeline, scanning hourly, daily or
// only on Scan now.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, shapeKeys, type IndexSchedule, type StorageKind, type StorageView, type VaultSecret } from '../api'
import CredentialModal from './CredentialModal.vue'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; storage: StorageView | null; kinds: StorageKind[] }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [view: StorageView, added: boolean] }>()
const toast = useToast()

const form = ref({ kind: '', name: '', description: '', managed: true, readOnly: false, maxUploadMb: '' as string | number, credential: '' })
/** The scan filters (storage.json's scan), as the form edits them: one folder or pattern a line. */
const scan = ref({ folders: '', include: '', exclude: '', skipHidden: true, skipTemporary: true })
const lines = (text: string) => text.split(/[\r\n,]+/).map(l => l.trim()).filter(Boolean)
const listOf = (value: unknown) => Array.isArray(value) ? value.map(String).join('\n') : ''
const secrets = ref<VaultSecret[]>([])
/** Its folder rules (storage.json's rules, File-Storage-Plan S6b step 6): files arriving with no type under a path get a file type, the first match winning. */
const rules = ref<{ path: string; fileType: string }[]>([])
const fileTypes = ref<string[]>([])
const fileTypeItems = computed(() => [{ label: 'Pick a file type', value: '' }, ...fileTypes.value.map(t => ({ label: t, value: t }))])
/** Its Index pipeline, made on saving when nothing scans it yet. */
const index = ref<{ create: boolean; schedule: Exclude<IndexSchedule, 'none'>; at: string }>({ create: true, schedule: 'hourly', at: '02:00' })
const scheduleItems = [
  { label: 'Every hour', value: 'hourly' },
  { label: 'Each day', value: 'daily' },
  { label: 'Only on Scan now', value: 'manual', description: 'From the Storages page or the File Explorer' }
]
/** The pipeline that scans it already (Development's), if any. */
const indexPipeline = computed(() => props.storage?.indexPipeline ?? null)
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
  const filters = s?.scan ?? {}
  scan.value = {
    folders: listOf(filters.folders), include: listOf(filters.include), exclude: listOf(filters.exclude),
    skipHidden: filters.skipHidden !== false, skipTemporary: filters.skipTemporary !== false
  }
  index.value = { create: true, schedule: 'hourly', at: '02:00' }
  rules.value = Array.isArray(s?.rules)
    ? (s!.rules as { path?: unknown; fileType?: unknown }[]).map(r => ({ path: String(r.path ?? ''), fileType: String(r.fileType ?? '') }))
    : []
  loadSecrets()
  void api.model(props.projectId).then(m => { fileTypes.value = m.document.models.filter(x => x.fileType && x.name).map(x => x.name).sort() }).catch(() => undefined)
}, { immediate: true })
function addRule() {
  rules.value.push({ path: '', fileType: fileTypes.value[0] ?? '' })
}
function moveRule(index: number, by: number) {
  const to = index + by
  if (to < 0 || to >= rules.value.length) return
  const [rule] = rules.value.splice(index, 1)
  rules.value.splice(to, 0, rule!)
}

const kind = computed(() => props.kinds.find(k => k.kind.toLowerCase() === form.value.kind.toLowerCase()) ?? null)
const kindItems = computed(() => [
  { label: 'Pick a kind', value: '' },
  ...props.kinds.map(k => ({ label: k.name, value: k.kind, description: k.connector ? `From the ${k.connector} connector` : 'Gears\' own', icon: k.connector ? 'plug-connected' : 'folder' }))
])
// The credentials of the kind's shape in this environment's vault (the name is the same in every environment).
const credentialItems = computed(() => {
  const shapes = shapeKeys(kind.value?.credentials)
  const listed = secrets.value.filter(s => shapes.some(k => k.toLowerCase() === s.shape?.toLowerCase())).map(s => ({ label: s.name, value: s.name, description: s.description ?? undefined }))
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
      managed: form.value.managed, readOnly: form.value.readOnly, maxUploadMb: limit, credential: form.value.credential || null,
      scan: form.value.managed ? props.storage?.storage.scan ?? null : {
        folders: lines(scan.value.folders), include: lines(scan.value.include), exclude: lines(scan.value.exclude),
        skipHidden: scan.value.skipHidden, skipTemporary: scan.value.skipTemporary
      },
      // An empty list clears them.
      rules: rules.value.filter(r => r.path.trim() || r.fileType).map(r => ({ path: r.path.trim(), fileType: r.fileType }))
    }
    // Its Index pipeline, when it's connected and nothing scans it yet.
    const indexing = form.value.managed || indexPipeline.value ? undefined
      : { schedule: index.value.create ? index.value.schedule : 'none' as const, at: index.value.at || null }
    const view = editing.value ? await api.saveStorage(props.projectId, storage, indexing) : await api.addStorage(props.projectId, storage, indexing)
    const made = !indexPipeline.value && view.indexPipeline
    toast.add({
      title: `${view.storage.name} is ${editing.value ? 'saved' : 'added'}.`,
      description: `Committed to Development: no build needed.${made ? ` ${view.indexPipeline} scans it: Scan now on the Storages page, with the Worker running, brings in what's there.` : ''}`,
      color: 'success', icon: 'check'
    })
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
      <TFormField label="Kind" description="What it is: a folder or share, a bucket, or a connector's storage.">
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
      <template v-if="!form.managed">
        <div class="hr-text my-1">Scans</div>
        <p class="small text-secondary mb-0">
          A scan finds what's new, changed and gone, so the File Explorer shows what was there already, not only what the app wrote. It takes in what these
          filters leave; a file it already has is marked Missing when it's gone, whatever they say.
        </p>
        <p v-if="indexPipeline" class="small mb-0"><TIcon name="refresh" class="text-secondary" /> Scanned by <strong>{{ indexPipeline }}</strong>: change when it runs on the Pipelines page.</p>
        <template v-else>
          <TSwitch v-model="index.create" label="Create its Index pipeline"
            :description="index.create ? 'A pipeline in the System group that scans it, with Scan now on the Storages page and in the File Explorer.' : 'Nothing scans it: the File Explorer shows only what the app writes. A pipeline can be made later, here or from the Index a storage template.'" />
          <div v-if="index.create" class="d-flex gap-2 align-items-end">
            <TFormField label="Scan" class="flex-fill">
              <TSelect v-model="index.schedule" :items="scheduleItems" aria-label="How often it scans" />
            </TFormField>
            <TFormField v-if="index.schedule === 'daily'" label="At">
              <TInput v-model="index.at" placeholder="02:00" aria-label="Time of day" style="width: 7rem" />
            </TFormField>
          </div>
        </template>
        <TFormField label="Only these folders" description="One a line, from the storage's root (/Projects). Every folder when it's empty.">
          <TTextarea v-model="scan.folders" :rows="2" placeholder="/Projects" />
        </TFormField>
        <TFormField label="Only files named" description="Patterns with * and ?, one a line (*.pdf). Every file when it's empty.">
          <TTextarea v-model="scan.include" :rows="2" placeholder="*.pdf" />
        </TFormField>
        <TFormField label="Leave out" description="Files and folders whose names match, one a line (*.bak, node_modules), and what's in such a folder.">
          <TTextarea v-model="scan.exclude" :rows="2" placeholder="*.bak" />
        </TFormField>
        <TSwitch v-model="scan.skipHidden" label="Leave out hidden files" description="Hidden by the storage, or named with a leading dot." />
        <TSwitch v-model="scan.skipTemporary" label="Leave out temporary files" description="Office's ~$ files, *.tmp, partial downloads, Thumbs.db, .DS_Store." />
      </template>
      <div class="hr-text my-1">Folder rules</div>
      <p class="small text-secondary mb-0">
        Files that arrive with no type, uploaded or found by a scan, get the file type of the first rule their path matches. A folder (/Invoices) holds
        everything under it; a pattern uses * for any name, ** for any folders and ? for one character (/Invoices/**/*.pdf).
      </p>
      <div v-for="(rule, i) in rules" :key="i" class="d-flex align-items-center gap-2">
        <TInput v-model="rule.path" placeholder="/Invoices" class="flex-fill" :aria-label="`Rule ${i + 1}'s path`" />
        <TSelect v-model="rule.fileType" :items="fileTypeItems" :aria-label="`Rule ${i + 1}'s file type`" style="min-width: 12rem" />
        <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" :disabled="i === 0" aria-label="Move up" @click="moveRule(i, -1)" />
        <TButton size="sm" variant="ghost" color="neutral" icon="x" :aria-label="`Remove rule ${i + 1}`" @click="rules.splice(i, 1)" />
      </div>
      <div>
        <TButton size="sm" variant="ghost" color="neutral" icon="plus" label="Add a rule" :disabled="!fileTypes.length"
          :title="fileTypes.length ? undefined : 'Mark a model as a file type in the Model Builder first.'" @click="addRule" />
      </div>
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
