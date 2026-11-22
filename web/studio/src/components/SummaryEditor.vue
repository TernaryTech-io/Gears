<script setup lang="ts">
// The query builder's Summarize step: the fields to group by (dates by year, month or day) and the
// totals to work out (count, sum, average, minimum, maximum). With either, the query returns one
// row per group, and sorts by those columns. The database does the work, over every row. `part`
// shows one of the two (the builder's Group By and Total tabs); both by default.
import { computed } from 'vue'
import type { SelectItem } from '@ternarytech-io/gears-ui'
import type { AggregateFunction, DateBucket, FieldType, QueryAggregate, QueryField, QueryGroup } from '../api'

const props = defineProps<{ fields: QueryField[]; part?: 'groups' | 'totals' }>()
const groupBy = defineModel<QueryGroup[]>('groupBy', { required: true })
const aggregates = defineModel<QueryAggregate[]>('aggregates', { required: true })

const numeric: FieldType[] = ['Integer', 'Decimal', 'Double']
const ordered: FieldType[] = [...numeric, 'DateTime', 'Date', 'Time', 'Text']
const isDate = (name: string) => ['DateTime', 'Date'].includes(props.fields.find(f => f.name === name)?.type ?? '')

const functionItems: SelectItem<AggregateFunction>[] = [
  { label: 'Count', value: 'Count' }, { label: 'Sum', value: 'Sum' }, { label: 'Average', value: 'Average' },
  { label: 'Minimum', value: 'Minimum' }, { label: 'Maximum', value: 'Maximum' }
]
const bucketItems: SelectItem<DateBucket | null>[] = [
  { label: 'Value', value: null }, { label: 'Year', value: 'Year' }, { label: 'Month', value: 'Month' }, { label: 'Day', value: 'Day' }
]
// Listed under their model or join, when the query joins.
const groupItems = computed<SelectItem<string>[]>(() => props.fields.filter(f => f.type !== 'Key' || f.name !== 'Id')
  .map(f => ({ label: f.name, value: f.name, group: f.group })))

/** The fields a function can total: any for a count (or none, for the rows), numbers for sums and averages. */
function fieldItems(fn: AggregateFunction): SelectItem<string | null>[] {
  const allowed = fn === 'Count' ? props.fields : props.fields.filter(f => (fn === 'Sum' || fn === 'Average' ? numeric : ordered).includes(f.type))
  return [...(fn === 'Count' ? [{ label: 'Rows', value: null }] : []), ...allowed.map(f => ({ label: f.name, value: f.name, group: f.group }))]
}

function addGroup() {
  const used = new Set(groupBy.value.map(g => g.field))
  const next = groupItems.value.map(i => i.value).find(f => !used.has(f))
  if (next) groupBy.value.push({ field: next, bucket: isDate(next) ? 'Month' : null })
}
function setGroupField(group: QueryGroup, field: string) {
  group.field = field
  group.bucket = isDate(field) ? group.bucket ?? 'Month' : null
}

function addTotal() {
  aggregates.value.push({ function: 'Count', field: null, name: null })
}
function setFunction(aggregate: QueryAggregate, fn: AggregateFunction) {
  aggregate.function = fn
  // A field the new function can't total gives way to the first it can.
  if (!fieldItems(fn).some(i => i.value === aggregate.field)) aggregate.field = fieldItems(fn)[0]?.value ?? null
}
</script>

<template>
  <div class="d-flex flex-column gap-3">
    <div v-if="part !== 'totals'">
      <div v-if="!part" class="small text-secondary mb-1">Group by</div>
      <div class="d-flex flex-column gap-1">
        <div v-for="(g, i) in groupBy" :key="i" class="d-flex align-items-center gap-1">
          <TSelect :model-value="g.field" :items="groupItems" size="sm" class="flex-fill" aria-label="Group by field"
            @update:model-value="v => setGroupField(g, v as string)" />
          <TSelect v-if="isDate(g.field)" v-model="g.bucket" :items="bucketItems" size="sm" style="width: 6.5rem" aria-label="Group dates by" />
          <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove group" @click="groupBy.splice(i, 1)" />
        </div>
        <div><TButton size="xs" color="neutral" variant="ghost" icon="plus" label="Group by" :disabled="groupBy.length >= groupItems.length" @click="addGroup" /></div>
      </div>
    </div>

    <div v-if="part !== 'groups'">
      <div v-if="!part" class="small text-secondary mb-1">Totals</div>
      <div class="d-flex flex-column gap-1">
        <div v-for="(a, i) in aggregates" :key="i" class="total">
          <TSelect :model-value="a.function" :items="functionItems" size="sm" aria-label="Total"
            @update:model-value="v => setFunction(a, v as AggregateFunction)" />
          <TSelect v-model="a.field" :items="fieldItems(a.function)" size="sm" aria-label="Of" />
          <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove total" @click="aggregates.splice(i, 1)" />
          <div class="total-name"><TInput :model-value="a.name ?? ''" size="sm" :placeholder="`Column: ${a.field ? `${a.function} of ${a.field}` : 'Count'}`"
            aria-label="Column name" @update:model-value="v => a.name = String(v ?? '').trim() || null" /></div>
        </div>
        <div><TButton size="xs" color="neutral" variant="ghost" icon="plus" label="Total" @click="addTotal" /></div>
      </div>
    </div>
  </div>
</template>

<style scoped>
/* A total: the function and its field side by side, then the column's name under them. */
.total { display: grid; grid-template-columns: minmax(6rem, 1fr) minmax(0, 2fr) auto; gap: 0.25rem; }
.total + .total { margin-top: 0.5rem; }
.total-name { grid-column: 1 / 3; }
</style>
