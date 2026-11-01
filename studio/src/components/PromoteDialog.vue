<script setup lang="ts">
// Promoting to an environment after Development: the commits that move, a preview that builds
// them and shows the migration SQL for the target database, then the promotion itself.
import { computed, ref, watch } from 'vue'
import type { TabItem } from '@ternarytech-io/gears-ui'
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'
import { api, errorText, formatDate, type BuildRun, type EnvironmentSlug, type PromotionPlan } from '../api'
import BuildLog from './BuildLog.vue'
import { environmentName } from '../session'

const props = defineProps<{ projectId: string; target: EnvironmentSlug }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ promoted: [] }>()

const plan = ref<PromotionPlan | null>(null)
const targetName = computed(() => environmentName(props.target))
const sourceName = computed(() => plan.value ? environmentName(plan.value.source) : '')
const error = ref('')
const runId = ref<string | null>(null)
const running = ref<'preview' | 'promote' | null>(null)
const confirmed = ref(false)
const category = ref('0')

const steps = computed(() => plan.value?.migrations ?? [])
const changed = computed(() => steps.value.filter(s => s.changed))
const script = computed(() => changed.value[Number(category.value)]?.script ?? '')
const categoryTabs = computed<TabItem[]>(() => changed.value.map((s, i) => ({ label: s.category, value: String(i) })))

async function load() {
  error.value = ''
  try {
    plan.value = await api.promotion(props.projectId, props.target)
  } catch (e) {
    error.value = errorText(e, 'The promotion could not be loaded.')
  }
}

watch(open, value => {
  if (!value) return
  plan.value = null
  runId.value = null
  running.value = null
  confirmed.value = false
  category.value = '0'
  load()
}, { immediate: true })

async function preview() {
  error.value = ''
  try {
    runId.value = (await api.previewPromotion(props.projectId, props.target)).run.id
    running.value = 'preview'
  } catch (e) {
    error.value = errorText(e, 'The preview could not start.')
  }
}

async function promote() {
  if (!plan.value?.commit) return
  error.value = ''
  try {
    runId.value = (await api.promote(props.projectId, props.target, plan.value.commit, confirmed.value)).run.id
    running.value = 'promote'
  } catch (e) {
    error.value = errorText(e, 'The promotion could not start.')
  }
}

async function finished(run: BuildRun) {
  const was = running.value
  running.value = null
  if (run.status !== 'Succeeded') return
  if (was === 'promote') {
    emit('promoted')
    open.value = false
  } else {
    runId.value = null
    await load()
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="`Promote to ${targetName}`" :description="plan ? `From ${sourceName}` : undefined"
    :dismissible="!running" size="lg">
    <div class="d-flex flex-column gap-4">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TSkeleton v-if="!plan && !error" :lines="4" />

      <template v-else-if="plan">
        <TAlert v-if="!plan.commit" color="info" :title="`${sourceName} has nothing to promote yet.`" class="mb-0" />
        <TAlert v-else-if="plan.upToDate" color="success" :title="`${targetName} is up to date with ${sourceName}.`" class="mb-0" />
        <TAlert v-else-if="!plan.configured" color="warning" :title="`The ${targetName} database isn't configured.`"
          description="An owner can set its connection on this tab." class="mb-0" />

        <div v-if="plan.commits.length && !plan.upToDate">
          <div class="fw-medium mb-2">{{ plan.commits.length }} commit{{ plan.commits.length === 1 ? '' : 's' }} to promote</div>
          <div class="list-group overflow-auto" style="max-height: 10rem">
            <div v-for="c in plan.commits" :key="c.commit" class="list-group-item d-flex flex-wrap align-items-baseline gap-2 py-2">
              <code class="small">{{ c.commit.slice(0, 7) }}</code>
              <span>{{ c.subject }}</span>
              <span class="small text-secondary">{{ c.author }} · {{ formatDate(c.date) }}</span>
            </div>
          </div>
        </div>

        <BuildLog v-if="runId" :key="runId" :project-id="projectId" :run-id="runId" @finished="finished" />

        <div v-else-if="plan.migrations">
          <div class="fw-medium mb-2">Database changes</div>
          <p v-if="!changed.length" class="text-secondary mb-0">None: the {{ targetName }} database already matches.</p>
          <template v-else>
            <TTabs v-if="changed.length > 1" v-model="category" :items="categoryTabs" variant="pills" size="sm" class="mb-2" />
            <p class="small text-secondary mb-2">Migrations: {{ changed[Number(category)]?.pending?.join(', ') }}</p>
            <TCodeEditor :model-value="script" language="sql" read-only label="Migration script" style="height: 16rem" />
          </template>
        </div>
      </template>
    </div>

    <template #footer>
      <div class="d-flex flex-wrap align-items-center justify-content-between gap-3 w-100">
        <TCheckbox v-if="plan?.changesDatabase && !runId" v-model="confirmed" :label="`I've reviewed the changes to the ${targetName} database.`" class="mb-0" />
        <span v-else />
        <div class="d-flex gap-2">
          <TButton color="neutral" label="Close" :disabled="!!running" @click="open = false" />
          <TButton v-if="plan && !plan.migrations" icon="scan" label="Preview" :loading="running === 'preview'"
            :disabled="!plan.commit || plan.upToDate || !plan.configured || !!running" @click="preview" />
          <TButton v-else-if="plan" icon="rocket" :label="`Promote to ${targetName}`" :loading="running === 'promote'"
            :disabled="plan.upToDate || !!running || (plan.changesDatabase && !confirmed)" @click="promote" />
        </div>
      </div>
    </template>
  </TModal>
</template>
