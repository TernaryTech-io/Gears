// A container's slots, as both the builder and the app read them (ComponentCatalog.SlotLayoutOf on
// the server): a slot's layout is fixed, or set by a property (a container's Display: grid or
// stack); a stepped container has one slot per step, named by the step's id, and a tabbed
// container one per tab, named by the tab's value.
import type { ComponentType, ContainerStep, SlotLayout } from '../../api'
import type { PropReader } from './look'

export interface Slot { name: string; label: string; layout: SlotLayout }

/** A stepped container's steps, or a tabbed container's tabs (`key`), with their icons: its own, or the default ones. */
export function stepsOf(prop: PropReader, key = 'steps'): (ContainerStep & { icon?: string | null })[] {
  const value = prop(key)
  return Array.isArray(value)
    ? value.flatMap(v => {
      if (!v || typeof v !== 'object' || Array.isArray(v)) return []
      const id = typeof v.id === 'string' ? v.id : typeof v.value === 'string' ? v.value : null
      return id ? [{ id, label: String(v.label || id), icon: typeof v.icon === 'string' ? v.icon : null }] : []
    })
    : []
}

/** The property a container's list slots come from (steps, tabs); null when it has none. */
export function listKeyOf(type: ComponentType | undefined): string | null {
  return type?.slots.find(s => s.listProperty)?.listProperty ?? null
}

/** The slots a component has now, in order. */
export function slotsOf(type: ComponentType | undefined, prop: PropReader): Slot[] {
  return (type?.slots ?? []).flatMap(definition => {
    const layout: SlotLayout = definition.layoutProperty ? (prop(definition.layoutProperty) === 'stack' ? 'Stack' : 'Grid') : definition.layout
    return definition.listProperty
      ? stepsOf(prop, definition.listProperty).map(step => ({ name: step.id, label: step.label, layout }))
      : [{ name: definition.name, label: definition.label, layout }]
  })
}

/** How one of a component's slots lays out its children; null when it has no such slot. */
export function slotLayoutOf(type: ComponentType | undefined, prop: PropReader, slot: string): SlotLayout | null {
  return slotsOf(type, prop).find(s => s.name === slot)?.layout ?? null
}
