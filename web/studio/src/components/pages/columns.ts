// A Columns component's columns (PageColumn in PageDocument.cs): each names its slot, and has its
// width on a desktop (span), a tablet (the desktop's unless set) and a phone (full unless set):
// twelfths, 'auto' (as wide as its content) or 'fill' (the rest of the row).
import type { JsonValue } from '../../api'

export type ColumnWidth = number | 'auto' | 'fill'
export interface PageColumn { id: string; span: ColumnWidth; tablet?: ColumnWidth | null; phone?: ColumnWidth | null }

const widthOf = (value: unknown): ColumnWidth | null =>
  value === 'auto' || value === 'fill' ? value : typeof value === 'number' && value >= 1 && value <= 12 ? Math.round(value) : null

/** The columns a Columns component's value lists (those that read). */
export function columnsOf(value: JsonValue | undefined): PageColumn[] {
  if (!Array.isArray(value)) return []
  return value.flatMap(v => {
    if (!v || typeof v !== 'object' || Array.isArray(v) || typeof v.id !== 'string') return []
    return [{ id: v.id, span: widthOf(v.span) ?? 12, tablet: widthOf(v.tablet), phone: widthOf(v.phone) }]
  })
}

/** A width as the column's flex: a share of the row, as wide as its content, or the rest. */
export function flexOf(width: ColumnWidth) {
  if (width === 'auto') return '0 0 auto'
  if (width === 'fill') return '1 1 0%'
  return `0 0 ${(width / 12) * 100}%`
}

/** Ready-made sets of columns: their spans on a desktop (each full width on a phone). */
export const columnPresets: { label: string; spans: ColumnWidth[] }[] = [
  { label: 'Halves', spans: [6, 6] },
  { label: 'Thirds', spans: [4, 4, 4] },
  { label: 'Quarters', spans: [3, 3, 3, 3] },
  { label: 'Two thirds, one third', spans: [8, 4] },
  { label: 'One third, two thirds', spans: [4, 8] },
  { label: 'Sidebar and content', spans: [3, 9] },
  { label: 'Content and sidebar', spans: [9, 3] },
  { label: 'As wide as its content, then the rest', spans: ['auto', 'fill'] }
]
