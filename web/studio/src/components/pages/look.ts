// How Text and Button look from their properties, shared by the builder's canvas and the app, so
// the two can't drift apart. Their shared styles are in look.css.
import type { Color } from '@ternarytech-io/gears-ui'
import type { JsonValue } from '../../api'
import { renderMarkdown } from '../../markdown'

export type PropReader = (key: string) => JsonValue | undefined

/** A Text component: its classes and style, and its content as HTML (Markdown) or plain text. */
export function textLook(prop: PropReader) {
  const color = String(prop('color') ?? 'default')
  const align = prop('align') === 'center' ? 'center' : prop('align') === 'right' ? 'end' : 'start'
  const custom = color.startsWith('#')
  return {
    class: ['page-text', `size-${String(prop('size') ?? 'normal')}`, `text-${align}`, !custom && color !== 'default' ? `text-${color}` : ''],
    style: custom ? { color } : {},
    html: prop('format') === 'plain' ? null : renderMarkdown(String(prop('value') ?? '')),
    plain: String(prop('value') ?? '')
  }
}

const buttonColors: Record<string, Color> = { primary: 'primary', secondary: 'neutral', success: 'success', warning: 'warning', danger: 'error', info: 'info' }

/** A button color (a theme color or #rrggbb) as Gears UI's color, and the style a custom one needs. */
export function buttonColor(value: JsonValue | undefined): { color: Color; style: Record<string, string> } {
  const color = String(value ?? 'primary')
  return color.startsWith('#')
    ? { color: 'primary', style: { '--tblr-btn-bg': color, '--tblr-btn-border-color': color, '--tblr-btn-color': color, '--tblr-btn-hover-bg': color } }
    : { color: buttonColors[color] ?? 'primary', style: {} }
}

export type ButtonVariant = 'solid' | 'outline' | 'ghost'
export const buttonVariant = (value: JsonValue | undefined): ButtonVariant =>
  value === 'outline' || value === 'ghost' ? value : 'solid'

const themeColors = new Set(['primary', 'secondary', 'muted', 'success', 'warning', 'danger', 'info'])
/** A Color property's value as CSS: a theme color's variable, or the color itself; `fallback` for default. */
export function cssColor(value: JsonValue | undefined, fallback: string) {
  const color = String(value ?? 'default')
  if (color.startsWith('#')) return color
  return themeColors.has(color) ? `var(--tblr-${color})` : fallback
}

/** A container's card: its border (shown or not, its color and thickness). */
export function containerLook(prop: PropReader) {
  const width = typeof prop('borderWidth') === 'number' ? prop('borderWidth') as number : 1
  return {
    style: prop('showBorder') === false
      ? { border: '0', boxShadow: 'none' }
      : { borderColor: cssColor(prop('borderColor'), 'var(--tblr-border-color)'), borderWidth: `${width}px` }
  }
}

const flex: Record<string, string> = { start: 'flex-start', center: 'center', end: 'flex-end', 'space-between': 'space-between' }
/** The Gap choices (Small, Medium, Large) as the density's steps; a size typed in stays as it is. */
const gaps: Record<string, string> = { '8px': 'var(--t-space-2)', '16px': 'var(--t-space-4)', '24px': 'var(--t-space-6)' }
export const gapOf = (value: unknown) => (typeof value === 'string' ? gaps[value] ?? value : gaps['8px']!)
/** A container's stack: its direction, how its components are spread along it and lined up across it, the gap, and wrapping. */
export function stackLook(prop: PropReader) {
  const row = prop('direction') === 'row'
  return {
    row,
    style: {
      flexDirection: row ? 'row' : 'column',
      justifyContent: flex[String(prop('distribute') ?? 'start')] ?? 'flex-start',
      alignItems: flex[String(prop('align') ?? 'start')] ?? 'flex-start',
      gap: gapOf(prop('gap')),
      flexWrap: prop('wrap') === true ? 'wrap' : 'nowrap'
    } as Record<string, string>
  }
}

/** A component's width in a stack: its columns, of 12. */
export const stackWidth = (columns: number | undefined, of = 12) => `${((columns ?? of) / of) * 100}%`

/** A Button component's TButton props. */
export function buttonLook(prop: PropReader) {
  const { color, style } = buttonColor(prop('color'))
  return {
    label: String(prop('label') ?? ''),
    icon: String(prop('icon') ?? '') || undefined,
    color,
    variant: buttonVariant(prop('variant')),
    disabled: prop('disabled') === true,
    block: prop('fullWidth') !== false,
    style
  }
}

const list = (value: JsonValue | undefined) =>
  (Array.isArray(value) ? value : []).filter((v): v is Record<string, JsonValue> => !!v && typeof v === 'object' && !Array.isArray(v))
const str = (value: JsonValue | undefined) => (typeof value === 'string' && value ? value : undefined)

/** A Button group's TButtonGroup props: its buttons (Disabled turns them all off), color, style, size and direction. */
export function buttonGroupLook(prop: PropReader) {
  const { color, style } = buttonColor(prop('color'))
  const off = prop('disabled') === true
  const size = prop('size')
  return {
    items: list(prop('buttons')).map(b => ({ value: String(b.id ?? ''), label: str(b.label), icon: str(b.icon), tooltip: str(b.tooltip), disabled: off || b.disabled === true })),
    color,
    variant: buttonVariant(prop('variant')),
    size: (size === 'sm' || size === 'lg' ? size : 'md') as 'sm' | 'md' | 'lg',
    vertical: prop('direction') === 'down',
    block: prop('fullWidth') === true,
    style
  }
}

/** A menu item with the id its item click names. */
export interface MenuEntry { id: string; label?: string; icon?: string; disabled?: boolean; color?: Color }

/** A Split button's TSplitButton props, its menu's items in groups (split at its lines). */
export function splitButtonLook(prop: PropReader) {
  const { color, style } = buttonColor(prop('color'))
  const groups: MenuEntry[][] = [[]]
  for (const item of list(prop('items'))) {
    if (item.divider === true) groups.push([])
    else groups.at(-1)!.push({ id: String(item.id ?? ''), label: str(item.label), icon: str(item.icon), disabled: item.disabled === true, color: item.danger === true ? 'error' : undefined })
  }
  return {
    label: String(prop('label') ?? ''),
    icon: str(prop('icon')),
    color,
    variant: buttonVariant(prop('variant')),
    disabled: prop('disabled') === true,
    block: prop('fullWidth') !== false,
    groups: groups.filter(g => g.length),
    style
  }
}

/** A Link: its text, icon and side, shown as text (with its underline) or a button, its color and alignment. */
export function linkLook(prop: PropReader) {
  const color = String(prop('color') ?? 'primary')
  const custom = color.startsWith('#')
  return {
    text: String(prop('text') ?? ''),
    icon: str(prop('icon')),
    iconEnd: prop('iconPosition') === 'end',
    button: prop('look') === 'button',
    underline: prop('underline') === 'always' ? 'always' : 'hover',
    colorClass: custom ? '' : `text-${color}`,
    colorStyle: custom ? { color } : {},
    buttonColor: buttonColor(prop('color')),
    variant: buttonVariant(prop('variant')),
    align: String(prop('align') ?? 'start'),
    disabled: prop('disabled') === true
  }
}

/** Where a page's notifications show (its Notifications property). */
export type ToastPlace = 'top-start' | 'top-center' | 'top-end' | 'bottom-start' | 'bottom-center' | 'bottom-end'
const toastPlaces = new Set<string>(['top-start', 'top-center', 'top-end', 'bottom-start', 'bottom-center', 'bottom-end'])
export const toastPlace = (value: JsonValue | undefined): ToastPlace => (toastPlaces.has(String(value)) ? String(value) as ToastPlace : 'bottom-end')

/**
 * A notification's look (Show notification's, and a Toast's): a preset's color and icon, or Custom's
 * own icon and color (a theme color or #rrggbb, as Gears UI's accent: the icon and the edge).
 */
export function toastLook(look: JsonValue | undefined, icon: JsonValue | undefined, color: JsonValue | undefined): { color: Color; icon: string; accent?: string } {
  switch (String(look ?? 'neutral')) {
    case 'success': return { color: 'success', icon: 'circle-check' }
    case 'warning': return { color: 'warning', icon: 'alert-triangle' }
    case 'error': return { color: 'error', icon: 'alert-circle' }
    case 'custom': return { color: 'neutral', icon: String(icon || 'bell'), accent: cssColor(color ?? 'primary', 'var(--tblr-body-color)') }
    default: return { color: 'neutral', icon: 'info-circle' }
  }
}
