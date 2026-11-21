<script setup lang="ts">
// A profile (Analyze's, decision 38), a property a row: how full it is, how many distinct values,
// the most common, its formats, its range and lengths, and what won't fit the target. Properties
// needing attention come first, marked; a row opens to list its values, formats and misfits.
// Compact (a narrow pane, as the node window's Output): a property a stacked entry instead.
import { ref } from 'vue'
import type { PropertyProfile } from '../../api'

defineProps<{ properties: PropertyProfile[]; target?: string | null; compact?: boolean }>()
const open = ref<string | null>(null)

const filled = (p: PropertyProfile) => p.seen - p.null - p.empty
const percent = (part: number, whole: number) => whole === 0 ? '—' : part === whole ? '100%' : part === 0 ? '0%' : `${Math.max(1, Math.min(99, Math.round(part * 100 / whole)))}%`
const misfits = (p: PropertyProfile) => p.misfits.reduce((sum, m) => sum + m.count, 0)
/** Distinct values: those listed, and "+" when there were more than the list holds. */
const distinct = (p: PropertyProfile) => `${p.distinct.toLocaleString()}${p.others ? '+' : ''}`
const range = (p: PropertyProfile) => p.min === null ? '' : p.min === p.max ? p.min : `${p.min} – ${p.max}`
const lengths = (p: PropertyProfile) => p.minLength === null ? '' : p.minLength === p.maxLength ? `${p.minLength}` : `${p.minLength}–${p.maxLength}`
</script>

<template>
  <div class="profile-table">
    <p v-if="!properties.length" class="text-secondary small mb-0 p-3">Nothing profiled yet.</p>
    <div v-else-if="compact" class="profile-list" role="list">
      <div v-for="p in properties" :key="p.property" role="listitem" :class="['profile-entry', { 'profile-attention': p.attention.length }]">
        <button type="button" class="profile-entry-head" :aria-expanded="open === p.property" @click="open = open === p.property ? null : p.property">
          <TIcon v-if="p.attention.length" name="alert-triangle" class="text-warning flex-shrink-0" />
          <code class="text-truncate">{{ p.property }}</code>
          <span class="small text-secondary ms-auto text-nowrap">{{ percent(filled(p), p.seen) }} filled · {{ distinct(p) }} distinct</span>
          <TBadge v-if="misfits(p)" color="error" variant="soft" :label="`${misfits(p).toLocaleString()} won't fit`" />
          <TIcon :name="open === p.property ? 'chevron-up' : 'chevron-down'" class="text-secondary flex-shrink-0" />
        </button>
        <div class="small text-secondary text-truncate">
          <template v-if="p.common.length">{{ p.common[0]!.value || '(empty)' }} · {{ p.common[0]!.count.toLocaleString() }}</template>
          <template v-if="p.formats.length"> · <code>{{ p.formats[0]!.value }}</code><template v-if="p.formats.length > 1"> +{{ p.formats.length - 1 }}</template></template>
          <template v-if="range(p)"> · {{ range(p) }}</template>
          <template v-if="lengths(p)"> · length {{ lengths(p) }}</template>
        </div>
        <div v-if="open === p.property" class="profile-entry-detail small">
          <ul v-if="p.attention.length" class="profile-attention-list mb-2">
            <li v-for="a in p.attention" :key="a" class="text-warning">{{ a }}</li>
          </ul>
          <div v-if="p.misfits.length" class="mb-2">
            <div class="fw-medium">Won't fit {{ target }}</div>
            <div v-for="m in p.misfits" :key="m.value" class="d-flex gap-2 text-danger"><span class="flex-fill">{{ m.value }}</span><span>{{ m.count.toLocaleString() }}</span></div>
          </div>
          <div class="fw-medium">Most common values</div>
          <div v-for="c in p.common" :key="c.value" class="d-flex gap-2"><span class="text-truncate flex-fill">{{ c.value || '(empty)' }}</span><span class="text-secondary">{{ c.count.toLocaleString() }}</span></div>
          <div v-if="p.others" class="text-secondary">{{ p.others.toLocaleString() }} more, among too many to list</div>
          <div v-if="p.formats.length" class="fw-medium mt-2">Formats <span class="fw-normal text-secondary">(9 a digit, A or a a run of letters)</span></div>
          <div v-for="f in p.formats" :key="f.value" class="d-flex gap-2"><code class="text-truncate flex-fill">{{ f.value }}</code><span class="text-secondary">{{ f.count.toLocaleString() }}</span></div>
          <div class="text-secondary mt-2">{{ p.seen.toLocaleString() }} seen · {{ p.null.toLocaleString() }} missing · {{ p.empty.toLocaleString() }} empty</div>
        </div>
      </div>
    </div>
    <table v-else class="table table-sm table-hover mb-0 small">
      <thead>
        <tr>
          <th>Property</th>
          <th class="text-end" title="Not null or empty">Filled</th>
          <th class="text-end">Distinct</th>
          <th>Most common</th>
          <th>Formats</th>
          <th>Range</th>
          <th class="text-end" title="Shortest–longest text">Length</th>
          <th v-if="target" class="text-end">Won't fit {{ target }}</th>
        </tr>
      </thead>
      <tbody>
        <template v-for="p in properties" :key="p.property">
          <tr :class="['profile-row', { 'profile-attention': p.attention.length }]" :aria-expanded="open === p.property"
            @click="open = open === p.property ? null : p.property">
            <td class="fw-medium">
              <TIcon v-if="p.attention.length" name="alert-triangle" class="text-warning me-1" />
              <code>{{ p.property }}</code>
            </td>
            <td class="text-end">{{ percent(filled(p), p.seen) }}</td>
            <td class="text-end">{{ distinct(p) }}</td>
            <td class="text-truncate profile-cell" :title="p.common.map(c => `${c.value} (${c.count})`).join(', ')">
              <template v-if="p.common.length">{{ p.common[0]!.value || '(empty)' }} <span class="text-secondary">· {{ p.common[0]!.count.toLocaleString() }}</span></template>
            </td>
            <td class="text-truncate profile-cell"><code v-if="p.formats.length">{{ p.formats[0]!.value }}</code><span v-if="p.formats.length > 1" class="text-secondary"> +{{ p.formats.length - 1 }}</span></td>
            <td class="text-truncate profile-cell" :title="range(p)">{{ range(p) }}</td>
            <td class="text-end">{{ lengths(p) }}</td>
            <td v-if="target" :class="['text-end', { 'text-danger fw-medium': misfits(p) }]">{{ misfits(p) ? misfits(p).toLocaleString() : '' }}</td>
          </tr>
          <tr v-if="open === p.property" class="profile-detail">
            <td :colspan="target ? 8 : 7">
              <ul v-if="p.attention.length" class="profile-attention-list mb-2">
                <li v-for="a in p.attention" :key="a" class="text-warning">{{ a }}</li>
              </ul>
              <div class="profile-detail-grid">
                <div>
                  <div class="fw-medium mb-1">Most common values</div>
                  <div v-for="c in p.common" :key="c.value" class="d-flex gap-2"><span class="text-truncate flex-fill">{{ c.value || '(empty)' }}</span><span class="text-secondary">{{ c.count.toLocaleString() }}</span></div>
                  <div v-if="p.others" class="text-secondary">{{ p.others.toLocaleString() }} more, among too many to list</div>
                  <div v-if="!p.common.length" class="text-secondary">None</div>
                </div>
                <div>
                  <div class="fw-medium mb-1">Formats</div>
                  <div v-for="f in p.formats" :key="f.value" class="d-flex gap-2"><code class="text-truncate flex-fill">{{ f.value }}</code><span class="text-secondary">{{ f.count.toLocaleString() }}</span></div>
                  <div v-if="!p.formats.length" class="text-secondary">No text</div>
                  <div class="text-secondary mt-1">9 is a digit, A or a a run of letters.</div>
                </div>
                <div>
                  <div class="fw-medium mb-1">Counts</div>
                  <div>{{ p.seen.toLocaleString() }} seen · {{ p.null.toLocaleString() }} missing · {{ p.empty.toLocaleString() }} empty</div>
                  <template v-if="p.misfits.length">
                    <div class="fw-medium mt-2 mb-1">Won't fit {{ target }}</div>
                    <div v-for="m in p.misfits" :key="m.value" class="d-flex gap-2 text-danger"><span class="flex-fill">{{ m.value }}</span><span>{{ m.count.toLocaleString() }}</span></div>
                  </template>
                </div>
              </div>
            </td>
          </tr>
        </template>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.profile-table { overflow: auto; min-height: 0; }
.profile-row { cursor: pointer; }
.profile-cell { max-width: 12rem; }
.profile-attention td:first-child { box-shadow: inset 3px 0 0 var(--tblr-warning); }
.profile-detail td { background: var(--tblr-bg-surface-secondary, transparent); }
.profile-attention-list { padding-left: 1.25rem; }
.profile-entry { display: flex; flex-direction: column; gap: 0.125rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color); min-width: 0; }
.profile-entry.profile-attention { box-shadow: inset 3px 0 0 var(--tblr-warning); }
.profile-entry-head { display: flex; align-items: center; gap: 0.5rem; border: 0; background: none; padding: 0; text-align: start; min-width: 0; color: var(--tblr-body-color); }
.profile-entry-detail { padding-top: 0.375rem; }
.profile-detail-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(12rem, 1fr)); gap: 1rem; }
</style>
