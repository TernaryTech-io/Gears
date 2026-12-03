<script setup lang="ts">
// The query builder's Join step (Query-Joins-Plan, step 3): other models brought into the rows.
// A join follows a relationship (the main model's, or an earlier join's: Order › Customer, or
// Customer › its orders) or matches fields that are equal (Invoice.CustomerNumber =
// Account.Number). Each keeps only matching rows, or every row. Its fields are named by it
// (Customer.Name) in the other steps; renaming or removing it is the parent's to carry through
// (`rename`, `remove`), since conditions, groups, totals and sorts name its fields.
import { computed, ref, watch } from 'vue'
import type { DropdownItem, SelectItem } from '@ternarytech-io/gears-ui'
import type { FieldType, JoinKind, QueryField, QueryJoin, QueryRelation, QuerySource } from '../api'

const props = defineProps<{ main: string; sources: QuerySource[]; datasets: QuerySource[] }>()
const joins = defineModel<QueryJoin[]>('joins', { required: true })
const emit = defineEmits<{ rename: [from: string, to: string]; remove: [index: number] }>()

const kindItems: SelectItem<JoinKind>[] = [
  { label: 'Keep rows without a match', value: 'Left' },
  { label: 'Only matching rows', value: 'Inner' }
]

const sourceOf = (name: string) => props.sources.find(s => s.name === name) ?? props.datasets.find(s => s.name === name)
/** The model a join's `from` names: the main model, or an earlier join's. */
const modelOf = (from: string | null | undefined) => from ? joins.value.find(j => j.name === from)?.source ?? '' : props.main
const relationsOf = (model: string) => sourceOf(model)?.relations ?? []
const relationOf = (j: QueryJoin) => j.relation ? relationsOf(modelOf(j.from)).find(r => r.name === j.relation) : undefined
/** A relationship as people read it: its name, or, for the other side of one, the model holding it and by what. */
function relationLabel(r: QueryRelation) {
  const dot = r.name.indexOf('.')
  return dot < 0 ? r.name : `${r.name.slice(0, dot)} (by ${r.name.slice(dot + 1)})`
}

function uniqueName(base: string) {
  const taken = new Set([props.main, ...joins.value.map(j => j.name)].map(n => n.toLowerCase()))
  let name = base
  for (let n = 2; taken.has(name.toLowerCase()); n++) name = `${base}${n}`
  return name
}

function addRelation(from: string | null, r: QueryRelation) {
  const dot = r.name.indexOf('.')
  joins.value.push({
    name: uniqueName(dot < 0 ? r.name : r.name.slice(0, dot)),
    source: r.target, from, kind: 'Left', relation: r.name,
    // Kept with the join, so it still matches if the relationship is renamed.
    on: r.on.map(p => ({ ...p }))
  })
}

function addMatch() {
  const target = props.sources.find(s => s.name !== props.main) ?? props.sources[0]
  if (!target) return
  joins.value.push({ name: uniqueName(target.name), source: target.name, from: null, kind: 'Left', relation: null, on: [{ from: '', to: '' }] })
}

/** The Add join menu: each model's relationships (the main one's, then each join's), then a manual match. */
const addItems = computed<DropdownItem[][]>(() => {
  const groups: DropdownItem[][] = []
  const froms: (string | null)[] = [null, ...joins.value.map(j => j.name)]
  for (const from of froms) {
    const relations = relationsOf(modelOf(from))
    if (!relations.length) continue
    groups.push([
      { type: 'label', label: from ? `From ${from}` : props.main },
      ...relations.map(r => ({
        label: relationLabel(r),
        description: `${r.target}: ${r.many ? 'many per row' : 'one per row'}`,
        icon: r.many ? 'arrows-split' : 'arrow-right',
        onSelect: () => addRelation(from, r)
      }))
    ])
  }
  groups.push([{ label: 'Match fields…', description: 'With a model nothing relates to', icon: 'arrows-left-right', onSelect: addMatch }])
  return groups
})

// ---- A join's fields, for its matches ----
const numbers: FieldType[] = ['Integer', 'Decimal', 'Double']
const fits = (a: FieldType, b: FieldType) => a === b || (numbers.includes(a) && numbers.includes(b))
const fieldsOf = (model: string): QueryField[] => sourceOf(model)?.fields ?? []
const fromItems = (j: QueryJoin) => fieldsOf(modelOf(j.from)).map(f => f.name)
/** The joined model's fields that fit the pair's other field (all of them until that's chosen). */
function toItems(j: QueryJoin, from: string) {
  const type = fieldsOf(modelOf(j.from)).find(f => f.name === from)?.type
  return fieldsOf(j.source).filter(f => !type || fits(type, f.type)).map(f => f.name)
}
const modelItems = computed(() => [
  ...props.sources.map(s => ({ label: s.name, value: s.name })),
  ...props.datasets.map(s => ({ label: s.name, value: s.name, group: 'Datasets' }))
])
/** What a join can be joined to: the main model, or a join before it. */
const fromChoices = (index: number) => [{ label: props.main, value: '' }, ...joins.value.slice(0, index).map(j => ({ label: j.name, value: j.name }))]

function setFrom(j: QueryJoin, from: string) {
  j.from = from || null
  j.on = j.on.map(p => ({ from: '', to: p.to }))
}
function setSource(j: QueryJoin, source: string) {
  j.source = source
  j.on = j.on.map(p => ({ from: p.from, to: '' }))
}
function setPairFrom(j: QueryJoin, index: number, from: string) {
  const pair = j.on[index]
  pair.from = from
  if (pair.to && !toItems(j, from).includes(pair.to)) pair.to = ''
}

// ---- Names: committed when the field is left, so the other steps follow it once ----
const names = ref<string[]>([])
watch(() => joins.value.map(j => j.name), value => { names.value = [...value] }, { immediate: true })
const nameError = ref<{ index: number; text: string } | null>(null)
function commitName(index: number) {
  const old = joins.value[index].name
  const name = (names.value[index] ?? '').trim()
  const problem = !name ? 'A join needs a name.'
    : name.includes('.') || name.startsWith('$') || name.length > 60 ? 'No dots, no leading $, at most 60 characters.'
    : [props.main, ...joins.value.filter((_, i) => i !== index).map(j => j.name)].some(n => n.toLowerCase() === name.toLowerCase())
      ? `${name} is taken in this query.` : ''
  if (problem) {
    nameError.value = { index, text: problem }
    names.value[index] = old
    return
  }
  nameError.value = null
  if (name !== old) emit('rename', old, name)
}

function describe(j: QueryJoin, r: QueryRelation | undefined) {
  if (!r) return ''
  const from = j.from || props.main
  return r.link ? `through ${r.link.table}` : r.on.map(p => `${from}.${p.from} = ${j.name}.${p.to}`).join(' and ')
}
</script>

<template>
  <div class="d-flex flex-column gap-2">
    <p v-if="!joins.length" class="small text-secondary mb-0">
      Bring in a related model's rows, or match a field with another model's. Its fields then show in the other steps under its name.
    </p>
    <div v-for="(j, i) in joins" :key="i" class="border rounded p-2 d-flex flex-column gap-2" :aria-label="`Join ${j.name}`" role="group">
      <div class="d-flex flex-wrap align-items-center gap-2">
        <TBadge color="neutral" :icon="relationOf(j)?.many ? 'arrows-split' : 'arrow-right'" :label="`${j.from || main} ›`" />
        <TInput v-model="names[i]" size="sm" style="width: 10rem" aria-label="Join name" @change="commitName(i)" @keydown.enter="commitName(i)" />
        <span v-if="j.relation" class="small text-secondary">{{ j.source }}</span>
        <TSelect v-model="j.kind" :items="kindItems" size="sm" style="width: 15rem" aria-label="Rows kept" class="ms-auto" />
        <TButton size="sm" color="neutral" variant="ghost" icon="x" :aria-label="`Remove ${j.name}`" @click="emit('remove', i)" />
      </div>
      <div v-if="nameError?.index === i" class="small text-danger">{{ nameError.text }}</div>

      <!-- Along a relationship: what it matches -->
      <template v-if="j.relation">
        <div v-if="relationOf(j)" class="small text-secondary">
          Follows {{ relationLabel(relationOf(j)!) }}: {{ describe(j, relationOf(j)) }}.
        </div>
        <div v-else class="small text-warning">
          {{ modelOf(j.from) }} has no relationship {{ j.relation }} any more.
          {{ j.on.length ? 'The join matches the fields it was saved with.' : 'Remove the join, or add it again.' }}
        </div>
        <div v-if="relationOf(j)?.many" class="small text-secondary">
          Each {{ j.from || main }} row gives a row per {{ j.name }}. Use Group By or Total to count or sum them.
        </div>
      </template>

      <!-- Matched fields: what it's joined to, the model, and the pairs that must be equal -->
      <template v-else>
        <div class="d-flex flex-wrap align-items-center gap-2">
          <span class="small text-secondary">Join</span>
          <TSelect :model-value="j.source" :items="modelItems" size="sm" style="width: 12rem" aria-label="Model to join"
            @update:model-value="setSource(j, String($event))" />
          <span class="small text-secondary">to</span>
          <TSelect :model-value="j.from ?? ''" :items="fromChoices(i)" size="sm" style="width: 12rem" aria-label="Joined to"
            @update:model-value="setFrom(j, String($event))" />
        </div>
        <div v-for="(p, k) in j.on" :key="k" class="d-flex align-items-center gap-1">
          <TSelect :model-value="p.from" :items="fromItems(j)" placeholder="Field" size="sm" class="flex-fill" :aria-label="`${j.from || main} field`"
            @update:model-value="setPairFrom(j, k, String($event))" />
          <span class="small text-secondary px-1">=</span>
          <TSelect v-model="p.to" :items="toItems(j, p.from)" placeholder="Field" size="sm" class="flex-fill" :aria-label="`${j.name} field`" />
          <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove match" :disabled="j.on.length === 1" @click="j.on.splice(k, 1)" />
        </div>
        <div><TButton size="xs" color="neutral" variant="ghost" icon="plus" label="Match another field" @click="j.on.push({ from: '', to: '' })" /></div>
        <div class="small text-secondary">Rows match where each pair is equal. Rows can multiply when several match.</div>
      </template>
    </div>
    <div>
      <TDropdown :items="addItems">
        <TButton size="xs" color="neutral" variant="ghost" icon="plus" label="Join" />
      </TDropdown>
    </div>
  </div>
</template>
