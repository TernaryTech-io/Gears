// The Page Builder's canvas draws pages with the app's own components (PageItem and the containers
// it holds), under a design host instead of the page runtime. Where those components hold others
// (a container's body, a form's, a List view's template), the canvas puts its drop surfaces
// (GridSurface, StackSurface) in place of the app's grid and stack, so they can be edited there.
// Provided by the canvas; absent in the app.
import { inject, type Component, type InjectionKey } from 'vue'

export interface DesignContext {
  /** Whether what's held is edited here: false inside a Module component (edited in the Module Builder) and a List view's repeated rows. */
  editable: boolean
  /** The canvas's surfaces, given here so the app's components needn't import the builder's. */
  Grid: Component
  Stack: Component
  /** A List view's first rows, which its template's expressions read (item, index) on the canvas. */
  rows: (listId: string, items: Record<string, unknown>[]) => void
}

export const designKey: InjectionKey<DesignContext> = Symbol('design')

/** The canvas's design context, or null in the app. */
export const useDesign = () => inject(designKey, null)
