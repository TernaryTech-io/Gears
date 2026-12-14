<script setup lang="ts">
// A Database Data Source's connection string, with a Test button: Gears' server connects with
// the provider's driver and reports the server and database it reached, changing nothing (a
// SQLite file is opened read-only). With `secret` and no string typed, it tests the environment's
// connection string from its Vault instead.
import { ref, watch } from 'vue'
import { api, errorText, type ConnectionTest, type DatabaseProvider } from '../api'
import { connectionExamples, providerLabels } from '../dataSources'
import { environmentName, session } from '../session'

const props = defineProps<{
  projectId: string
  provider: DatabaseProvider
  /** The Vault secret to test when nothing is typed. */
  secret?: string | null
  label?: string
  description?: string
}>()
const value = defineModel<string>({ default: '' })
const emit = defineEmits<{ tested: [result: ConnectionTest | null] }>()

/** What a provider's connection string needs beyond its driver's own. */
const providerNotes: Partial<Record<DatabaseProvider, string>> = {
  Cosmos: ' Use the account\'s connection string (Keys, in the Azure portal) with the database added: …;Database=crm.',
  DuckDb: ' A full path on Gears\' server; Gears opens the file read-only, so it can\'t be read while another application writes it.'
}

const testing = ref(false)
const result = ref<ConnectionTest | null>(null)
const error = ref('')
watch([value, () => props.provider], () => {
  result.value = null
  error.value = ''
  emit('tested', null)
})

async function test() {
  testing.value = true
  result.value = null
  error.value = ''
  try {
    result.value = await api.testConnection(props.projectId, session.environment, props.provider, value.value.trim() || null, props.secret ?? null)
    emit('tested', result.value)
  } catch (e) {
    error.value = errorText(e, 'The connection couldn\'t be tested.')
    emit('tested', null)
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <div class="vstack gap-2">
    <TFormField :label="label ?? 'Connection string'"
      :description="description ?? `${environmentName(session.environment)}'s connection to the ${providerLabels[provider]} database. It's kept in the environment's Vault, never in git.${providerNotes[provider] ?? ''}`">
      <TTextarea v-model="value" :rows="2" class="font-monospace small" spellcheck="false" autocomplete="off"
        :placeholder="connectionExamples[provider]" />
    </TFormField>
    <div class="d-flex align-items-center gap-2">
      <TButton color="neutral" variant="outline" icon="plug-connected" label="Test connection" :loading="testing"
        :disabled="!value.trim() && !secret" @click="test" />
      <span class="small text-secondary">From Gears' server, which must be able to reach the database.</span>
    </div>
    <TAlert v-if="result" color="success" icon="circle-check" class="mb-0"
      :title="`Connected${result.database ? ` to ${result.database}` : ''} in ${result.milliseconds} ms.`"
      :description="result.serverVersion ? `${providerLabels[provider]} ${result.serverVersion}` : undefined" />
    <TAlert v-if="error" color="error" title="Gears couldn't connect." :description="error" class="mb-0" />
  </div>
</template>
