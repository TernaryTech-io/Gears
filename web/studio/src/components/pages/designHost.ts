// The canvas's design host: what the app's components (runtime/page) read and call while the Page
// Builder draws a page with them. Properties are the builder's, as the page opens (builder.shown:
// expressions worked out with inputs' and variables' starting values, a List view's first row);
// nothing runs (no handlers, no saving, no going anywhere); data is a page of Development's rows,
// read-only. A container's steps and tabs, and its Previous and Next, choose the step being edited;
// a collapsible container's header sets whether it starts folded.
import { reactive } from 'vue'
import type { JsonValue, PageComponent } from '../../api'
import type { PageHost } from '../runtime/page/pageRuntime'
import type { Builder } from './builder'
import { listKeyOf, stepsOf } from './slots'

export function createDesignHost(builder: Builder, projectId: string): PageHost {
  const named = (name: string) => [...builder.all()].find(l => l.component.name.toLowerCase() === name.toLowerCase())?.component ?? null
  const steps = (component: PageComponent) =>
    stepsOf(key => builder.prop(component, key), listKeyOf(builder.types.get(component.type)) ?? 'steps')
  const step = (component: PageComponent) => Math.max(0, steps(component).findIndex(s => s.id === builder.editingStep[component.id]))
  function showStep(component: PageComponent, index: number) {
    const all = steps(component)
    const to = all[Math.max(0, Math.min(all.length - 1, index))]
    if (to) builder.editingStep[component.id] = to.id
  }
  const nothing = async () => undefined

  return {
    get page() { return builder.page.value },
    catalog: builder.catalog,
    types: builder.types,
    data: {
      projectId, environment: 'development', resultLimit: 200, readOnly: 'The canvas shows rows; it doesn\'t change them.',
      get modules() { return builder.modules.value }
    },
    definition: (component, key) => builder.typeOf(component).properties.find(p => p.key === key),
    prop: (component, key) => builder.shown(component, key),
    // Hidden components show on the canvas (faded, by BuilderItem), so they can be edited.
    hidden: () => false,
    setHidden: () => undefined,
    collapsed: component => builder.shown(component, 'collapsed') === true,
    steps,
    step,
    value: component => builder.shown(component, 'value') as JsonValue,
    setValue: () => undefined,
    problem: () => null,
    check: () => true,
    registerFocus: () => undefined,
    registerTable: () => undefined,
    registerChart: () => undefined,
    registerModule: () => undefined,
    tableState: reactive({}),
    valueOfName: name => {
      const component = named(name)
      return component ? builder.shown(component, 'value') : undefined
    },
    call: (name, method, params = {}) => {
      const component = named(name)
      if (!component) return undefined
      const all = steps(component)
      switch (method) {
        case 'setStep': case 'setTab': case 'setSlide': {
          const id = String(params.step ?? params.tab ?? params.slide ?? '')
          showStep(component, all.findIndex(s => s.id === id))
          break
        }
        // A hero goes round, as in the app.
        case 'next': showStep(component, component.type === 'hero' ? (step(component) + 1) % Math.max(1, all.length) : step(component) + 1); break
        case 'previous': showStep(component, component.type === 'hero' ? (step(component) - 1 + all.length) % Math.max(1, all.length) : step(component) - 1); break
        // Folding a collapsible container here sets how it starts.
        case 'toggleCollapse': case 'expand': case 'collapse':
          if (builder.canEdit.value) builder.setProp(component.id, 'collapsed', method === 'toggleCollapse' ? builder.shown(component, 'collapsed') !== true : method === 'collapse')
          break
      }
      return undefined
    },
    fire: nothing,
    readName: (name, from) => builder.previewName(name, from),
    // The canvas reads no records: record() gives null.
    names: from => (name: string) => builder.previewName(name, from),
    linkOf: () => ({ href: null, newTab: false }),
    follow: nothing,
    reloads: reactive({}),
    htmlClick: nothing,
    goToPath: () => undefined,
    forms: reactive({}),
    openForm: async () => true,
    refreshModel: async () => true,
    files: {
      upload: () => Promise.reject(new Error('Files are uploaded in the app, not on the canvas.')),
      href: () => '',
      addable: async () => []
    }
  }
}
