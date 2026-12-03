<script setup lang="ts">
// Administration › AI (AI-Studio-Plan step 1): the install's AI provider, one for everyone. A base
// address, the API it speaks (Anthropic's Messages, or OpenAI's Chat Completions, which OpenRouter,
// Azure, Ollama, LM Studio and vLLM speak too), the key (never shown again once saved; empty keeps
// it) and the model; who may use it, and a monthly token limit. The connection test asks the model
// to call a tool and say a sentence, as it must to build. This month's use is below.
import { computed, onMounted, ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type AiAccess, type AiProtocol, type AiSettings, type AiSettingsInput, type AiTestResult, type AiUsage } from '../api'
import StudioPage from '../components/StudioPage.vue'
import AiTurnsCard from '../components/ai/AiTurnsCard.vue'
import { refreshAiStatus } from '../components/ai/aiStatus'

interface Form { enabled: boolean; protocol: AiProtocol; baseAddress: string; apiKey: string; clearKey: boolean; model: string; maxOutputTokens: string; access: AiAccess; monthlyTokenLimit: string }
const toast = useToast()
const form = ref<Form>(blank())
const hasKey = ref(false)
const saved = ref('')
const error = ref('')
const busy = ref(false)
const testing = ref(false)
const result = ref<AiTestResult | null>(null)
const usage = ref<AiUsage | null>(null)

function blank(): Form {
  return { enabled: false, protocol: 'Messages', baseAddress: '', apiKey: '', clearKey: false, model: '', maxOutputTokens: '', access: 'Builders', monthlyTokenLimit: '' }
}
function apply(s: AiSettings) {
  form.value = {
    enabled: s.enabled, protocol: s.protocol, baseAddress: s.baseAddress ?? '', apiKey: '', clearKey: false, model: s.model,
    maxOutputTokens: s.maxOutputTokens?.toString() ?? '', access: s.access, monthlyTokenLimit: s.monthlyTokenLimit?.toString() ?? ''
  }
  hasKey.value = s.hasKey
  saved.value = JSON.stringify(form.value)
}
async function loadUsage() {
  try {
    usage.value = await api.aiUsage()
  } catch {
    usage.value = null
  }
}
onMounted(async () => {
  try {
    apply(await api.aiSettings())
  } catch (e) {
    error.value = errorText(e, 'The AI settings couldn\'t be read.')
  }
  await loadUsage()
})
const dirty = computed(() => JSON.stringify(form.value) !== saved.value)

const protocolItems = [
  { value: 'Messages', label: 'Messages (Anthropic)' },
  { value: 'ChatCompletions', label: 'Chat Completions (OpenAI and compatible)' }
]
const accessItems = [
  { value: 'Builders', label: 'Builders: anyone who can build a project' },
  { value: 'Administrators', label: 'Administrators only' }
]
const defaultAddress = computed(() => form.value.protocol === 'ChatCompletions' ? 'https://api.openai.com/v1' : 'https://api.anthropic.com')
const modelHint = computed(() => form.value.protocol === 'ChatCompletions' ? 'The model as the endpoint names it.' : 'claude-opus-5-5, say.')
const keyKept = computed(() => hasKey.value && !form.value.clearKey)

/** A number field's value: none when empty, NaN (which the server refuses) when it isn't a number. */
const numberOf = (text: string) => text.trim() === '' ? null : Number(text.replace(/[,\s]/g, ''))
function input(): AiSettingsInput {
  const f = form.value
  return {
    enabled: f.enabled, protocol: f.protocol, baseAddress: f.baseAddress.trim() || null, apiKey: f.apiKey.trim() || null, model: f.model.trim(),
    maxOutputTokens: numberOf(f.maxOutputTokens), access: f.access, monthlyTokenLimit: numberOf(f.monthlyTokenLimit), clearKey: f.clearKey
  }
}

async function save() {
  busy.value = true
  error.value = ''
  try {
    apply(await api.saveAiSettings(input()))
    // The builders' chats follow what's saved.
    void refreshAiStatus()
    toast.add({ title: 'The AI settings are saved.', color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The AI settings couldn\'t be saved.')
  } finally {
    busy.value = false
  }
}
async function test() {
  testing.value = true
  result.value = null
  error.value = ''
  try {
    result.value = await api.testAi(input())
    await loadUsage()
  } catch (e) {
    error.value = errorText(e, 'The connection couldn\'t be tested.')
  } finally {
    testing.value = false
  }
}
const tokens = (n: number) => n.toLocaleString()
const month = computed(() => usage.value ? new Date(usage.value.from).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' }) : '')
const used = computed(() => usage.value ? usage.value.inputTokens + usage.value.outputTokens : 0)
</script>

<template>
  <StudioPage narrow title="AI" description="The model the Studio builds with: one provider for everyone. The key stays on the server; the Studio talks to Gears, and Gears to the provider.">
    <TCard>
      <TAlert v-if="error" color="error" :title="error" class="mb-3" />
      <TSwitch v-model="form.enabled" label="Offer AI in the Studio" class="mb-3" />
      <div class="vstack gap-3">
        <TFormField label="API" description="Messages is Anthropic's API. Chat Completions is OpenAI's, which OpenRouter, Azure OpenAI, Ollama, LM Studio and vLLM speak too.">
          <TSelect v-model="form.protocol" :items="protocolItems" aria-label="API" />
        </TFormField>
        <TFormField label="Base address" :description="`Empty for ${defaultAddress}. For another endpoint, its address${form.protocol === 'ChatCompletions' ? ' up to /v1' : ''}.`">
          <TInput v-model="form.baseAddress" class="font-monospace" :placeholder="defaultAddress" aria-label="Base address" />
        </TFormField>
        <TFormField label="API key" :description="keyKept ? 'Saved: empty keeps it.' : form.protocol === 'ChatCompletions' ? 'A local endpoint may need none.' : 'From the provider\'s console.'">
          <TInput v-model="form.apiKey" type="password" autocomplete="off" :placeholder="keyKept ? '••••••••' : ''" aria-label="API key" />
        </TFormField>
        <TCheckbox v-if="hasKey" v-model="form.clearKey" label="Take the saved key off" />
        <TFormField label="Model" :description="modelHint">
          <TInput v-model="form.model" class="font-monospace" :placeholder="form.protocol === 'Messages' ? 'claude-opus-5-5' : ''" aria-label="Model" />
        </TFormField>
        <div class="d-flex gap-3">
          <TFormField label="Longest reply" description="In tokens. Empty for 16,000." class="flex-fill mb-0">
            <TInput v-model="form.maxOutputTokens" inputmode="numeric" placeholder="16000" aria-label="Longest reply" />
          </TFormField>
          <TFormField label="Monthly limit" description="Tokens read and written, for everyone. Empty for none." class="flex-fill mb-0">
            <TInput v-model="form.monthlyTokenLimit" inputmode="numeric" aria-label="Monthly limit" />
          </TFormField>
        </div>
        <TFormField label="Who can use it">
          <TSelect v-model="form.access" :items="accessItems" aria-label="Who can use it" />
        </TFormField>
      </div>

      <TAlert v-if="result && !result.problem" color="success" icon="plug-connected" class="mt-3" title="Connected"
        :description="`${result.model} called the tool and replied: “${result.reply ?? ''}” (${tokens(result.inputTokens + result.outputTokens)} tokens, ${(result.milliseconds / 1000).toFixed(1)} s)`" />
      <TAlert v-else-if="result" :color="result.answered ? 'warning' : 'error'" icon="plug-connected-x" class="mt-3"
        :title="result.answered ? 'It answered, but can\'t build' : 'It didn\'t connect'" :description="result.problem ?? ''" />

      <div class="d-flex justify-content-between mt-3">
        <TButton variant="outline" icon="plug-connected" label="Test the connection" :loading="testing" @click="test" />
        <TButton icon="device-floppy" label="Save" :loading="busy" :disabled="!dirty" @click="save" />
      </div>
    </TCard>

    <TCard v-if="usage" class="mt-3" :title="`Use in ${month}`">
      <p class="mb-2" data-testid="ai-usage">
        {{ usage.requests.toLocaleString() }} requests, {{ tokens(used) }} tokens<template v-if="usage.limit"> of {{ tokens(usage.limit) }}</template>
        ({{ tokens(usage.inputTokens) }} read, {{ tokens(usage.outputTokens) }} written).
      </p>
      <TProgress v-if="usage.limit" :value="Math.min(100, used / usage.limit * 100)" :color="used >= usage.limit ? 'error' : 'primary'" size="sm" label="Monthly limit used" class="mb-3" />
      <table v-if="usage.users.length" class="table table-sm mb-0">
        <thead><tr><th>Person</th><th class="text-end">Requests</th><th class="text-end">Tokens read</th><th class="text-end">Tokens written</th></tr></thead>
        <tbody>
          <tr v-for="u in usage.users" :key="u.userName">
            <td>{{ u.userName }}</td>
            <td class="text-end">{{ u.requests.toLocaleString() }}</td>
            <td class="text-end">{{ tokens(u.inputTokens) }}</td>
            <td class="text-end">{{ tokens(u.outputTokens) }}</td>
          </tr>
        </tbody>
      </table>
    </TCard>

    <AiTurnsCard />
  </StudioPage>
</template>
