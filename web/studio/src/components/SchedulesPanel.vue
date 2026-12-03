<script setup lang="ts">
// Schedules: the Schedule triggers of the environment selected in the top bar's pipelines and
// workflows (A5 step 5), fired by the Gears server (decision 36). They fire in every environment
// they're in unless its switch is off (decision 41): kept by Gears per environment, not in git.
// Each shows what it says, its next times, and how its last time went (a run, or why it missed);
// Builders can run one now, as its schedule would.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type ScheduleInfo, type ScheduleSet } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const set = ref<ScheduleSet | null>(null)
const error = ref('')
const switching = ref(false)
const running = ref<string | null>(null)
const environment = computed(() => environmentName(session.environment))

async function load() {
  try {
    set.value = await api.schedules(props.projectId, session.environment)
    error.value = ''
  } catch (e) {
    error.value = errorText(e, "The schedules couldn't be read.")
  }
}
watch(() => [props.projectId, session.environment], load, { immediate: true })
// Their last results change as they fire.
const timer = setInterval(load, 30_000)
onBeforeUnmount(() => clearInterval(timer))

async function toggle(on: boolean) {
  switching.value = true
  try {
    set.value = await api.setSchedules(props.projectId, session.environment, on)
    toast.add({ title: on ? `Schedules fire in ${environment.value}.` : `Schedules are stopped in ${environment.value}.`, color: 'success' })
  } catch (e) {
    toast.add({ title: "The switch couldn't be changed.", description: errorText(e, ''), color: 'error' })
  } finally {
    switching.value = false
  }
}

const keyOf = (s: ScheduleInfo) => `${s.kind}/${s.automation}/${s.nodeId}`
async function runNow(s: ScheduleInfo) {
  running.value = keyOf(s)
  try {
    const { result } = await api.runSchedule(props.projectId, session.environment, s.kind, s.automation, s.nodeId)
    toast.add({ title: `${s.automation}: ${result}`, color: 'success' })
    await load()
  } catch (e) {
    toast.add({ title: `${s.automation} couldn't run.`, description: errorText(e, ''), color: 'error' })
  } finally {
    running.value = null
  }
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />

    <TCard title="Schedules" class="mb-0"
      :subtitle="`The Schedule triggers of ${environment}'s pipelines and workflows. The Gears server fires them; a pipeline's starts in ${environment}'s running Worker.`">
      <template #actions>
        <TSwitch v-if="set" :model-value="set.on" :label="set.on ? `On in ${environment}` : `Off in ${environment}`" :disabled="!canEdit || switching" class="mb-0"
          aria-label="Schedules fire in this environment" @update:model-value="v => toggle(!!v)" />
      </template>
      <p v-if="!set" class="small text-secondary mb-0">Loading…</p>
      <TAlert v-else-if="!set.on" color="warning" icon="player-pause" class="mb-3"
        :title="`Schedules are stopped in ${environment}.`" description="Their times pass without a run. Turn them on to fire them again; each counts from then." />
      <p v-if="set && !set.schedules.length" class="small text-secondary mb-0">
        None yet. Add a Schedule trigger to a pipeline or workflow, and save it{{ session.environment === 'development' ? '' : ', then promote it here' }}.
      </p>
      <div v-else-if="set" class="list-group list-group-flush">
        <div v-for="s in set.schedules" :key="keyOf(s)" class="list-group-item px-0 d-flex align-items-start gap-3">
          <TIcon :name="s.kind === 'pipeline' ? 'route-2' : 'git-merge'" class="text-secondary mt-1" />
          <div class="flex-fill" style="min-width: 0">
            <div class="d-flex flex-wrap align-items-center gap-2">
              <strong>{{ s.automation }}</strong>
              <span class="small text-secondary">{{ s.kind }} · {{ s.nodeName || s.nodeId }}</span>
            </div>
            <div class="small">{{ s.description }}</div>
            <div v-if="s.problem" class="small text-danger">{{ s.problem }}</div>
            <div v-else-if="s.next.length && set.on" class="small text-secondary">Next: {{ s.next.map(n => formatDate(n)).join(' · ') }}</div>
            <div v-if="s.lastResult" :class="['small', s.missed ? 'text-warning' : 'text-secondary']">
              <TIcon v-if="s.missed" name="alert-triangle" /> Last: {{ s.lastResult }}<template v-if="s.lastFired && !s.missed"> ({{ formatDate(s.lastFired) }})</template>
            </div>
          </div>
          <TButton v-if="canEdit" size="sm" variant="outline" color="neutral" icon="player-play" label="Run now" :disabled="!!s.problem"
            :loading="running === keyOf(s)" @click="runNow(s)" />
        </div>
      </div>
    </TCard>
  </div>
</template>
