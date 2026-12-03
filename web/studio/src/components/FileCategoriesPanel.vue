<script setup lang="ts">
// Schema › File Categories (File-Storage-Plan S6b step 2): every file type is in exactly one
// category, and access to files is given by category (later steps). The project's own categories
// are named and described here and saved to .gears/file-categories.json at the head of Development,
// promoted with the project's files. Which file types each holds is the Model Builder's: a file
// type model chooses its category there. A category that still holds file types can't be removed.
// The reserved categories hold the system's own types (Unclassified, and the data sources' files),
// and can't be changed. Below them, each category's grants in the top bar's environment (S6b step
// 3), kept in its Project Database: Owners give them in FileGrantsDialog.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, ApiError, errorText, type CategoryGrants, type FileCategory, type FileGrantsState, type ModelIssue, type ReservedFileCategory } from '../api'
import SaveBuildGroup from './SaveBuildGroup.vue'
import FileGrantsDialog from './FileGrantsDialog.vue'
import { environmentName, session } from '../session'
import { projectSaved } from '../projectBuild'

const props = defineProps<{ projectId: string; canEdit: boolean; isOwner?: boolean }>()
const toast = useToast()

const loaded = ref<FileCategory[]>([])
const rows = ref<FileCategory[]>([])
const reserved = ref<ReservedFileCategory[]>([])
const unplaced = ref<string[]>([])
const loading = ref(false)
const saving = ref(false)
const error = ref('')
const issues = ref<ModelIssue[]>([])

/** Copies for editing, each with the name it was read with, so a rename keeps its file types. */
const copy = (list: FileCategory[]) => list.map(c => ({ name: c.name, description: c.description ?? null, fileTypes: [...c.fileTypes], originalName: c.name }))
const dirty = computed(() => JSON.stringify(rows.value) !== JSON.stringify(copy(loaded.value)))
/** How the Studio names a file type: the system's own by their labels. */
const typeLabel = (type: string) => type === 'DataSourceFile' ? 'Data source file' : type
const issue = (path: string) => issues.value.find(i => i.path === path)?.message
const general = computed(() => issues.value.filter(i => !/^categories\[\d+\]\./.test(i.path)).map(i => i.message))

async function load() {
  loading.value = true
  error.value = ''
  try {
    const state = await api.fileCategories(props.projectId)
    loaded.value = state.categories
    rows.value = copy(state.categories)
    reserved.value = state.reserved
    unplaced.value = state.unplaced
    issues.value = []
  } catch (e) {
    error.value = errorText(e, "The File Categories couldn't be read.")
  } finally {
    loading.value = false
  }
}
watch(() => props.projectId, load, { immediate: true })

// ---- Grants in the top bar's environment ----
const grants = ref<FileGrantsState | null>(null)
const grantsError = ref('')
const granting = ref<CategoryGrants | null>(null)
const grantsOpen = ref(false)
const envName = computed(() => environmentName(session.environment))
async function loadGrants() {
  grantsError.value = ''
  try {
    grants.value = await api.fileGrants(props.projectId, session.environment)
  } catch (e) {
    grantsError.value = errorText(e, "The grants couldn't be read.")
  }
}
watch(() => [props.projectId, session.environment], loadGrants, { immediate: true })
/** A grant's summary: "Finance: See, Add". */
const summary = (entry: CategoryGrants) => entry.grants.map(g => `${g.kind === 'Role' ? `Every ${g.grantee}` : g.grantee}: ${
  [g.permissions.see && 'See', g.permissions.add && 'Add', g.permissions.change && 'Change', g.permissions.move && 'Move',
    g.permissions.delete && 'Delete', g.permissions.manageHolds && 'Holds'].filter(Boolean).join(', ')}`)
function grantsFor(entry: CategoryGrants) {
  granting.value = entry
  grantsOpen.value = true
}
function granted(saved: CategoryGrants) {
  if (!grants.value) return
  const i = grants.value.categories.findIndex(c => c.category === saved.category)
  if (i >= 0) grants.value.categories.splice(i, 1, saved)
  void loadGrants()
}

async function save() {
  saving.value = true
  error.value = ''
  try {
    const state = await api.saveFileCategories(props.projectId, rows.value)
    loaded.value = state.categories
    rows.value = copy(state.categories)
    unplaced.value = state.unplaced
    issues.value = []
    toast.add({ title: 'Saved the File Categories.', color: 'success' })
    void loadGrants()
    void projectSaved(props.projectId)
  } catch (e) {
    if (e instanceof ApiError && Array.isArray(e.body?.issues)) {
      issues.value = e.body.issues as ModelIssue[]
      error.value = 'Some File Categories have problems. Nothing was saved.'
    } else error.value = errorText(e, "The File Categories couldn't be saved.")
  } finally {
    saving.value = false
  }
}
function discard() {
  rows.value = copy(loaded.value)
  issues.value = []
  error.value = ''
}

function add() {
  let n = rows.value.length + 1
  while (rows.value.some(c => c.name.toLowerCase() === `category ${n}`)) n++
  rows.value.push({ name: `Category ${n}`, description: null, fileTypes: [], originalName: null })
}
function remove(index: number) {
  rows.value.splice(index, 1)
  issues.value = []
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />
    <TAlert v-for="(message, i) in general" :key="i" color="error" :title="message" class="mb-0" />
    <TAlert v-if="unplaced.length" color="warning" class="mb-0"
      :title="`${unplaced.join(', ')} ${unplaced.length === 1 ? 'isn\'t' : 'aren\'t'} in a category yet.`"
      description="Every file type needs one: choose it in the Models, on the file type model. Until then the model can't be saved." />

    <TCard flush class="mb-0">
      <div class="d-flex flex-wrap align-items-center gap-2 p-3 border-bottom">
        <span class="small text-secondary">
          {{ rows.length.toLocaleString() }} {{ rows.length === 1 ? 'category' : 'categories' }} of the project's own. File type models choose theirs in the Models.
        </span>
        <span class="ms-auto" />
        <SaveBuildGroup v-if="canEdit" :project-id="projectId" :dirty="dirty" :busy="saving" @save="save" @discard="discard" />
      </div>

      <TSkeleton v-if="loading" :lines="4" class="p-3" />
      <div v-else class="vstack">
        <div v-for="(category, i) in rows" :key="i" class="d-flex flex-wrap align-items-start gap-3 p-3 border-bottom">
          <TFormField label="Name" :error="issue(`categories[${i}].name`)" class="flex-fill" style="min-width: 12rem; max-width: 20rem">
            <TInput v-model="category.name" :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Description" :error="issue(`categories[${i}].description`)" class="flex-fill" style="min-width: 14rem">
            <TInput :model-value="category.description ?? ''" :disabled="!canEdit" placeholder="What it holds"
              @update:model-value="v => category.description = String(v).trim() ? String(v) : null" />
          </TFormField>
          <div class="flex-fill" style="min-width: 12rem">
            <div class="form-label">File types</div>
            <div class="d-flex flex-wrap gap-1">
              <TBadge v-for="type in category.fileTypes" :key="type" color="neutral" :label="type" />
              <span v-if="!category.fileTypes.length" class="small text-secondary">None yet: a file type model chooses it in the Models.</span>
            </div>
          </div>
          <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" icon="trash" :aria-label="`Remove ${category.name}`" class="mt-4"
            :disabled="category.fileTypes.length > 0" :title="category.fileTypes.length ? 'It holds file types: give them another category in the Models first.' : undefined"
            @click="remove(i)" />
        </div>
        <TEmpty v-if="!rows.length" icon="category" title="No categories yet" class="py-4"
          description="A category groups file types, such as HR for Employment Contract, Review and Timesheet. Access to files is given by category.">
          <TButton v-if="canEdit" icon="plus" label="New category" @click="add" />
        </TEmpty>
        <div v-else-if="canEdit" class="p-2">
          <TButton size="sm" variant="ghost" color="neutral" icon="plus" label="New category" @click="add" />
        </div>
      </div>
    </TCard>

    <TCard :title="`Access in ${envName}`" class="mb-0">
      <p class="small text-secondary">
        What each User Group or role may do with a category's files in {{ envName }}: see, add, change, move, delete and manage holds. A category with
        no grants works by roles alone. {{ isOwner ? 'Owners give grants, as they manage groups.' : 'Owners give them.' }} Switch the environment in the top bar.
      </p>
      <TAlert v-if="grantsError" color="error" :title="grantsError" class="mb-0" />
      <TAlert v-else-if="grants && !grants.available" color="info" :title="grants.message ?? 'Grants need the environment’s database.'" class="mb-0" />
      <div v-else-if="grants" class="vstack gap-2">
        <div v-for="entry in grants.categories" :key="entry.category" class="d-flex flex-wrap align-items-center gap-2 border-bottom pb-2">
          <TIcon :name="entry.reserved ? 'lock' : entry.known ? 'category' : 'alert-triangle'" :class="entry.known ? 'text-secondary' : 'text-warning'" />
          <span class="fw-medium">{{ entry.category }}</span>
          <span v-if="!entry.known" class="small text-warning">Not a category in {{ envName }}: its grants do nothing.</span>
          <span class="small text-secondary text-truncate flex-fill">{{ entry.grants.length ? summary(entry).join(' · ') : 'Roles alone' }}</span>
          <TButton size="sm" variant="outline" color="neutral" icon="lock" :label="isOwner ? 'Access' : 'View'" @click="grantsFor(entry)" />
        </div>
      </div>
    </TCard>
    <FileGrantsDialog v-model:open="grantsOpen" :project-id="projectId" :environment="session.environment" :environment-name="envName" :entry="granting"
      :can-edit="!!isOwner" @saved="granted" />

    <TCard title="Reserved" class="mb-0">
      <p class="small text-secondary">Gears keeps these: they hold the system's own file types, and can't be changed or removed.</p>
      <div class="vstack gap-2">
        <div v-for="category in reserved" :key="category.name" class="d-flex flex-wrap align-items-center gap-2">
          <TIcon name="lock" class="text-secondary" />
          <span class="fw-medium">{{ category.name }}</span>
          <span class="small text-secondary">{{ category.description }}</span>
          <TBadge v-for="type in category.fileTypes" :key="type" color="neutral" :label="typeLabel(type)" class="ms-auto" />
        </div>
      </div>
    </TCard>
  </div>
</template>
