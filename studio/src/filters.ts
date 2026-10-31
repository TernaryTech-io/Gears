// Filter conditions that are still being filled in: one without its value is marked as required in
// the filter builder and left out of the query until it has one.
import type { FilterCondition, FilterGroup } from './api'

/** Whether a condition still needs its value (or both values, or at least one). */
export function needsValue(c: FilterCondition) {
  switch (c.operator) {
    case 'IsEmpty': case 'IsNotEmpty': return false
    case 'Between': return (c.values ?? []).filter(v => v.trim()).length < 2
    case 'In': case 'NotIn': return !(c.values ?? []).some(v => v.trim())
    default: return !(c.value ?? '').trim()
  }
}

/** The group without its unfinished conditions, and without groups left empty by that. */
export function completeFilter(group: FilterGroup): FilterGroup {
  const children: FilterGroup['children'] = []
  for (const child of group.children) {
    if (child.kind === 'condition') {
      if (!needsValue(child)) children.push(child)
    } else {
      const inner = completeFilter(child)
      if (inner.children.length) children.push(inner)
    }
  }
  return { ...group, children }
}
