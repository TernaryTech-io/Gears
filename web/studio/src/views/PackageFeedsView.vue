<script setup lang="ts">
// Administration › Package feeds (Project-Export-Plan step 6): the NuGet feeds node packages come
// from, in the order they're tried: nuget.org until others are set, a v3 feed's index.json or a
// folder of .nupkg files, a private one with a user name and a password or token (never shown
// again once saved; empty keeps it). Imports fetch the packages they need from them, and Builders
// add packages by id from the node palette.
import { computed, onMounted, ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type PackageFeed } from '../api'
import StudioPage from '../components/StudioPage.vue'

interface Row { name: string; source: string; userName: string; password: string; hasPassword: boolean; clearPassword: boolean }
const toast = useToast()
const rows = ref<Row[]>([])
const saved = ref('')
const error = ref('')
const busy = ref(false)

function apply(feeds: PackageFeed[]) {
  rows.value = feeds.map(f => ({ name: f.name, source: f.source, userName: f.userName ?? '', password: '', hasPassword: f.hasPassword, clearPassword: false }))
  saved.value = JSON.stringify(rows.value)
}
onMounted(async () => {
  try {
    apply(await api.packageFeeds())
  } catch (e) {
    error.value = errorText(e, 'The feeds couldn\'t be read.')
  }
})
const dirty = computed(() => JSON.stringify(rows.value) !== saved.value)

function add() {
  rows.value.push({ name: '', source: '', userName: '', password: '', hasPassword: false, clearPassword: false })
}
function move(index: number, by: number) {
  const [row] = rows.value.splice(index, 1)
  rows.value.splice(index + by, 0, row!)
}
async function save() {
  busy.value = true
  error.value = ''
  try {
    apply(await api.savePackageFeeds(rows.value.map(r => ({
      name: r.name, source: r.source, userName: r.userName.trim() || null, password: r.password || null, clearPassword: r.clearPassword
    }))))
    toast.add({ title: 'The feeds are saved.', color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The feeds couldn\'t be saved.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <StudioPage narrow title="Package feeds" description="Where node packages come from: imports fetch the ones they need, and Builders add them by id. The first feed that has a package gives it.">
    <TCard>
      <TAlert v-if="error" color="error" :title="error" class="mb-3" />
      <div class="vstack gap-3">
        <div v-for="(feed, at) in rows" :key="at" class="feed-row">
          <div class="d-flex gap-2 align-items-end">
            <TFormField label="Name" class="mb-0 feed-name">
              <TInput v-model="feed.name" :aria-label="`Name of feed ${at + 1}`" />
            </TFormField>
            <TFormField label="Source" class="mb-0 flex-fill">
              <TInput v-model="feed.source" class="font-monospace" placeholder="A feed's index.json address, or a folder" :aria-label="`Source of feed ${at + 1}`" />
            </TFormField>
            <div class="btn-list flex-nowrap">
              <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square :aria-label="`Move feed ${at + 1} up`" :disabled="at === 0" @click="move(at, -1)" />
              <TButton size="sm" variant="ghost" color="neutral" icon="arrow-down" square :aria-label="`Move feed ${at + 1} down`" :disabled="at === rows.length - 1" @click="move(at, 1)" />
              <TButton size="sm" variant="ghost" color="error" icon="trash" square :aria-label="`Remove feed ${at + 1}`" :disabled="rows.length === 1" @click="rows.splice(at, 1)" />
            </div>
          </div>
          <div class="d-flex gap-2 mt-2">
            <TFormField label="User name" class="mb-0 flex-fill" description="For a private feed.">
              <TInput v-model="feed.userName" :aria-label="`User name for feed ${at + 1}`" />
            </TFormField>
            <TFormField label="Password or token" class="mb-0 flex-fill" :description="feed.hasPassword && !feed.clearPassword ? 'Saved: empty keeps it.' : 'For a private feed.'">
              <TInput v-model="feed.password" type="password" :placeholder="feed.hasPassword && !feed.clearPassword ? '••••••••' : ''" :aria-label="`Password for feed ${at + 1}`" />
            </TFormField>
          </div>
          <TCheckbox v-if="feed.hasPassword" v-model="feed.clearPassword" label="Take the saved password off" class="mt-2" />
        </div>
      </div>
      <div class="d-flex justify-content-between mt-3">
        <TButton variant="outline" icon="plus" label="Add a feed" @click="add" />
        <TButton icon="device-floppy" label="Save" :loading="busy" :disabled="!dirty" @click="save" />
      </div>
    </TCard>
  </StudioPage>
</template>

<style scoped>
.feed-row { padding-bottom: 1rem; border-bottom: 1px solid var(--tblr-border-color); }
.feed-row:last-child { border-bottom: 0; padding-bottom: 0; }
.feed-name { width: 12rem; }
</style>
