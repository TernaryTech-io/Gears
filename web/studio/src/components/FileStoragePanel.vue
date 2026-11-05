<script setup lang="ts">
// Database Storage: how much the Project Database file store of the environment selected in the top
// bar holds. The files shown and their size, the external data sources' share, the orphaned and
// deleted files (both still take space until they're purged), the size by file type and by the
// month files were uploaded, and the largest files. Read by the Gears server straight from the
// file store; before the environment's database exists it says so.
import { computed, ref, watch } from 'vue'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import TChart from '@ternarytech-io/gears-ui/components/TChart.vue'
import { api, errorText, formatDate, type FileStorageTotals, type StoredFile } from '../api'
import { fileSize, fileType, monthLabel } from '../files'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string }>()

const totals = ref<FileStorageTotals | null>(null)
const error = ref('')
const loading = ref(false)

async function load() {
  loading.value = true
  error.value = ''
  try {
    totals.value = await api.fileTotals(props.projectId, session.environment)
  } catch (e) {
    totals.value = null
    error.value = errorText(e, 'The file store couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, load, { immediate: true })

const filesHref = computed(() => `/projects/${props.projectId}/files`)

// Size by file type: one series, so no legend; the most space first.
const byType = computed(() => (totals.value?.byType ?? []).slice(0, 12))
const typeSeries = computed(() => [{ name: 'Size', data: byType.value.map(t => t.bytes) }])
const typeCategories = computed(() => byType.value.map(t => fileType(t.label)))
const typeHeight = computed(() => Math.max(160, byType.value.length * 36 + 60))

// Uploads by month: the size uploaded each month (files that are still kept).
const monthSeries = computed(() => [{ name: 'Uploaded', data: (totals.value?.byMonth ?? []).map(m => m.bytes) }])
const monthCategories = computed(() => (totals.value?.byMonth ?? []).map(m => monthLabel(m.label)))

const largestColumns: TableColumn<StoredFile>[] = [
  { key: 'fileName', label: 'File' },
  { key: 'type', label: 'Type' },
  { key: 'size', label: 'Size', align: 'end' },
  { key: 'uploaded', label: 'Uploaded' }
]
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />

    <TCard v-if="totals && !totals.available" class="mb-0">
      <TEmpty icon="database-off" :title="`${environmentName(session.environment)} has no file store yet`" :description="totals.message ?? ''" />
    </TCard>

    <template v-else-if="totals">
      <div class="row row-cards g-3">
        <div class="col-sm-6 col-xl">
          <TStatCard label="Files" :value="totals.files.toLocaleString()" :detail="fileSize(totals.bytes)" icon="files" />
        </div>
        <div class="col-sm-6 col-xl">
          <TStatCard label="Total size" :value="fileSize(totals.bytes + totals.deletedBytes)" detail="Including deleted files" icon="database" />
        </div>
        <div class="col-sm-6 col-xl">
          <TStatCard label="Data source files" :value="totals.dataSourceFiles.toLocaleString()" :detail="fileSize(totals.dataSourceBytes)" icon="plug-connected" />
        </div>
        <div class="col-sm-6 col-xl">
          <TStatCard label="Orphaned" :value="totals.orphanedFiles.toLocaleString()" :detail="`${fileSize(totals.orphanedBytes)}, no longer attached`" icon="link-off" />
        </div>
        <div class="col-sm-6 col-xl">
          <TStatCard label="Deleted" :value="totals.deletedFiles.toLocaleString()" :detail="`${fileSize(totals.deletedBytes)}, kept until purged`" icon="trash" />
        </div>
      </div>

      <TEmpty v-if="!totals.files && !totals.deletedFiles" icon="files" title="No files yet"
        :description="`${environmentName(session.environment)}'s file store is empty. Upload files on the Files page.`">
        <TButton :to="filesHref" icon="upload" label="Go to Files" />
      </TEmpty>

      <div v-else class="row g-3">
        <div class="col-lg-6">
          <TCard title="Size by file type" subtitle="Files shown, not deleted ones" class="mb-0 h-100">
            <TChart v-if="byType.length" type="bar" :series="typeSeries" :categories="typeCategories" :height="typeHeight"
              :format="fileSize" :legend="false" label="Size by file type" />
            <p v-else class="text-secondary small mb-0">No files shown.</p>
          </TCard>
        </div>
        <div class="col-lg-6">
          <TCard title="Uploaded by month" subtitle="The size of the files uploaded each month, of those still kept" class="mb-0 h-100">
            <TChart v-if="monthCategories.length" type="column" :series="monthSeries" :categories="monthCategories" :height="typeHeight"
              :format="fileSize" :legend="false" label="Uploaded by month" />
            <p v-else class="text-secondary small mb-0">No upload dates yet.</p>
          </TCard>
        </div>
        <div class="col-12">
          <TCard title="Largest files" class="mb-0">
            <template #actions>
              <TButton :to="filesHref" size="sm" variant="ghost" icon="folders" label="All files" />
            </template>
            <div class="table-responsive">
              <TTable :rows="totals.largest" :columns="largestColumns" row-key="id" class="mb-0">
                <template #fileName-cell="{ row }">
                  <span class="fw-medium">{{ row.fileName }}</span>
                  <TBadge v-if="row.dataSource" color="neutral" :label="row.dataSource" class="ms-2" />
                </template>
                <template #type-cell="{ row }"><span class="text-secondary">{{ fileType(row.mimeType) }}</span></template>
                <template #size-cell="{ row }">{{ fileSize(row.size) }}</template>
                <template #uploaded-cell="{ row }">
                  <span class="small text-secondary">{{ row.uploadedAt ? formatDate(row.uploadedAt) : '—' }}{{ row.uploadedBy ? ` · ${row.uploadedBy}` : '' }}</span>
                </template>
              </TTable>
            </div>
          </TCard>
        </div>
      </div>
    </template>

    <TCard v-else-if="loading" class="mb-0"><TSkeleton :lines="4" /></TCard>
  </div>
</template>
