// An Application's theme, as the Theme Designer edits it: the saved theme (see AppBuilderEndpoints)
// with every value filled in, the defaults for those not set.
import type { AppTheme } from './api'

export type FullTheme = Required<{ [K in keyof AppTheme]: NonNullable<AppTheme[K]> }>

export const defaultTheme: FullTheme = {
  accent: 'blue', font: 'sans-serif', base: 'gray', radius: '1.5', density: 'comfortable',
  nav: 'left', navFoldable: true, navSticky: true, navFloating: false, container: 'default'
}

/** The saved theme with the defaults filled in. */
export function withDefaults(theme: AppTheme): FullTheme {
  const set = Object.fromEntries(Object.entries(theme).filter(([, value]) => value != null))
  return { ...defaultTheme, ...set } as FullTheme
}
