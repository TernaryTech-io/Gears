// Modules (ModuleService.cs): components laid out on their own grid with their data items and
// variables, made once and placed on pages by the Module component. Their inputs are variables
// marked `input`: the page sets them on each Module component (fixed, or an expression), and the
// module reads them by name. The Module Builder edits a module as a page (`asPage`), keeping its
// description and size in the page's props while it's open.
import type { JsonValue, ModuleDocument, PageDocument, PageVariable } from '../../api'
import { display, truthy } from './expressions'

/** A module as a page: its components on the canvas, its data and variables; its description and size in `props` (the Module Builder's). */
export function asPage(module: ModuleDocument): PageDocument {
  return {
    name: module.name, components: module.components ?? [], data: module.data ?? [], variables: module.variables ?? [],
    frames: [], events: [], params: [],
    props: { description: module.description ?? '', width: module.width ?? 12, height: module.height ?? 30, ...(module.generated ? { generated: module.generated } : {}) }
  }
}

/** The page the Module Builder edits, as the module it is. */
export function asModule(page: PageDocument): ModuleDocument {
  const props = page.props ?? {}
  return {
    name: page.name, description: typeof props.description === 'string' && props.description ? props.description : null,
    width: typeof props.width === 'number' ? props.width : 12, height: typeof props.height === 'number' ? props.height : 30,
    components: page.components ?? [], data: page.data ?? [], variables: page.variables ?? [],
    ...(props.generated && typeof props.generated === 'object' ? { generated: props.generated as unknown as ModuleDocument['generated'] } : {})
  }
}

/** A module's inputs. */
export const inputsOf = (module: ModuleDocument | null | undefined): PageVariable[] => (module?.variables ?? []).filter(v => v.input)

/** An input's value as its type takes it (a number, yes or no, text, or a list or object as it is). */
export function asInputType(type: string, value: unknown): JsonValue {
  if (value === undefined) return null
  switch (type) {
    case 'number': return value === null || value === '' || !Number.isFinite(Number(value)) ? null : Number(value)
    case 'boolean': return truthy(value)
    case 'text': return display(value)
    default: return value as JsonValue
  }
}
