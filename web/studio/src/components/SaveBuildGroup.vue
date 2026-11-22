<script setup lang="ts">
// [ Save | Build | Discard ] (Project-Build-Plan): Save and Discard are the editor's own; Build is
// the project's, the same in every editor. It counts what's waiting (model saves not built, and
// running parts that read files changed since they started), asks to confirm saved changes that
// affect existing data, and shows the build's log.
import { computed, ref } from 'vue'
import { api, ApiError, type BuildRun, type ModelChange } from '../api'
import { useProjectBuild } from '../projectBuild'
import BuildLog from './BuildLog.vue'

const props = withDefaults(defineProps<{
  projectId: string
  /** Unsaved changes in the editor. */
  dirty: boolean
  busy?: boolean
  canEdit?: boolean
  saveLabel?: string
  /** Save can't run (a problem in the editor), though there are changes. */
  saveDisabled?: boolean
}>(), { busy: false, canEdit: true, saveLabel: 'Save', saveDisabled: false })
const emit = defineEmits<{ save: []; discard: []; built: [run: BuildRun] }>()

const build = useProjectBuild(props.projectId)
const waiting = computed(() => (build.preview?.saves ?? 0) + (build.preview?.parts?.length ?? 0))
const buildTitle = computed(() => {
  if (props.dirty) return "Save first: a build builds what's saved."
  const p = build.preview
  if (!p || !waiting.value) return 'Nothing waits for a build.'
  const what = [p.saves ? `${p.saves} model ${p.saves === 1 ? 'save' : 'saves'} to build` : '',
    ...(p.parts ?? []).map(x => `the ${x.part === 'Api' ? 'API' : 'Worker'} to ${x.running ? 'restart on what\'s saved' : 'start'}`)].filter(Boolean)
  return `Build: ${what.join('; ')}.`
})

const building = ref(false)
const confirmOpen = ref(false)
const changes = ref<ModelChange[]>([])
const acknowledged = ref(false)
const logOpen = ref(false)
const runId = ref<string | null>(null)
const runDone = ref(false)
const error = ref('')

async function start(confirmed = false) {
  error.value = ''
  building.value = true
  try {
    const result = await api.buildProject(props.projectId, confirmed)
    confirmOpen.value = false
    runId.value = result.run.id
    runDone.value = false
    logOpen.value = true
  } catch (e) {
    if (e instanceof ApiError && e.code === 'confirmation_required') {
      changes.value = (e.body?.changes ?? []) as ModelChange[]
      acknowledged.value = false
      confirmOpen.value = true
    } else error.value = e instanceof ApiError ? e.message : 'The project could not be built.'
  } finally {
    building.value = false
  }
}
async function finished(run: BuildRun) {
  runDone.value = true
  await build.refresh()
  emit('built', run)
}
const riskColor = { Safe: 'success', Risky: 'warning', Destructive: 'error' } as const
</script>

<template>
  <div class="d-flex align-items-center gap-2">
    <TButton v-if="runId && !runDone" color="neutral" loading label="Building…" @click="logOpen = true" />
    <div class="btn-group" role="group" aria-label="Save, build or discard">
      <TButton icon="device-floppy" :loading="busy" :disabled="!dirty || !canEdit || saveDisabled" :label="saveLabel" @click="emit('save')" />
      <TButton color="neutral" icon="hammer" :loading="building" :disabled="dirty || busy || !canEdit || (!!runId && !runDone)"
        :label="waiting ? `Build (${waiting})` : 'Build'" :title="buildTitle" @click="start()" />
      <TButton color="neutral" icon="arrow-back-up" :disabled="!dirty || busy || !canEdit" label="Discard" @click="emit('discard')" />
    </div>
  </div>
  <TAlert v-if="error" color="error" :title="error" dismissible class="position-fixed bottom-0 end-0 m-3" style="z-index: 1080; max-width: 28rem" @close="error = ''" />

  <!-- Saved changes that affect existing data are confirmed before the database changes -->
  <TModal v-model:open="confirmOpen" title="Build: confirm the changes" size="lg">
    <div class="vstack gap-3">
      <p class="small mb-0">These saved changes affect existing data in the Development database when they're built.</p>
      <ul class="list-unstyled vstack gap-2 mb-0 overflow-auto" style="max-height: 20rem">
        <li v-for="(c, i) in changes" :key="i" class="d-flex align-items-baseline gap-2">
          <TBadge :color="riskColor[c.risk]" :label="c.risk" class="flex-shrink-0" />
          <span><strong>{{ c.target }}</strong>: {{ c.description }}</span>
        </li>
      </ul>
      <TAlert color="warning" class="mb-0">
        <TCheckbox v-model="acknowledged" label="I understand these changes affect existing data." class="mb-0" />
      </TAlert>
    </div>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="confirmOpen = false" />
      <TButton icon="hammer" :loading="building" :disabled="!acknowledged" label="Build and migrate" @click="start(true)" />
    </template>
  </TModal>

  <TModal v-model:open="logOpen" title="Build" size="lg">
    <BuildLog v-if="runId" :project-id="projectId" :run-id="runId" @finished="finished" />
    <template #footer>
      <TButton color="neutral" :label="runDone ? 'Close' : 'Hide (keeps running)'" @click="logOpen = false" />
    </template>
  </TModal>
</template>
