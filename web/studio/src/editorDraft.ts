// Unsaved changes kept in this browser (localStorage) while you move around the Studio, for every
// editor with [ Save | Build | Discard ] (the user's decision, 2026-11-22; Models has its own,
// modelDraft.ts). An editor's draft is kept per project, editor and item (a pipeline, a page) as
// it changes, and dropped when it's saved or discarded. Coming back:
// - a draft made on what's saved now is put back, and the editor says so (Discard drops it);
// - one made before the item was saved again (by someone else, or a promotion) is only offered,
//   since putting it back would undo that save.
// Nothing leaves the browser: another machine or browser doesn't have it.
import { onScopeDispose, ref, watch, type Ref } from 'vue'

/** A draft as it's kept: what it was made on (a hash of the saved item), the item, and when. */
export interface StoredDraft<T> { base: string; value: T; at: string }

/** A short hash of a saved item's JSON: what a draft was made on. */
function hash(text: string): string {
  let h = 5381
  for (let i = 0; i < text.length; i++) h = ((h << 5) + h + text.charCodeAt(i)) | 0
  return (h >>> 0).toString(36) + ':' + text.length.toString(36)
}

function read<T>(key: string): StoredDraft<T> | null {
  try {
    const text = localStorage.getItem(key)
    return text ? JSON.parse(text) as StoredDraft<T> : null
  } catch {
    return null
  }
}

/** Whether the browser has a draft kept for this editor item (for a list to mark it). */
export function hasDraft(projectId: string, editor: string, item = ''): boolean {
  return read(draftKey(projectId, editor, item)) !== null
}

/** The key an editor's draft is kept under. */
export function draftKey(projectId: string, editor: string, item = '') {
  return `gears.draft.${projectId}.${editor}${item ? '.' + item : ''}`
}

export interface EditorDraft<T> {
  /** When the draft that was put back was made (the editor shows it), or null. */
  restored: Ref<string | null>
  /** A draft made before the item was saved again: offered, not put back. */
  stale: Ref<StoredDraft<T> | null>
  /** After the editor loaded (or opened) its item: puts its draft back, or offers an older one. */
  check(): void
  /** Puts the offered older draft back. */
  useStale(): void
  /** Drops the draft (after a save, or Discard). */
  clear(): void
  /** Keeps the changes now, rather than a moment later (before the editor opens another item). */
  flush(): void
}

/**
 * Keeps an editor's unsaved changes in this browser.
 * @param key The item's key (draftKey), or null while nothing is open.
 * @param value What the editor holds now.
 * @param saved What's saved, as JSON (null while it loads): what a draft is made on.
 * @param dirty Whether the editor holds changes.
 * @param apply Puts a draft's value into the editor.
 */
export function useEditorDraft<T>(key: () => string | null, value: () => T, saved: () => string | null, dirty: () => boolean,
  apply: (value: T) => void): EditorDraft<T> {
  const restored = ref<string | null>(null)
  const stale = ref<StoredDraft<T> | null>(null) as Ref<StoredDraft<T> | null>
  let applying = false
  // What was just discarded (or saved), as JSON: an editor reopening its item keeps what it holds
  // first (flush), which is still that, and keeping it would only put it back again.
  let dropped: string | null = null

  function write() {
    const k = key()
    const s = saved()
    if (!k || s === null || applying) return
    if (dropped !== null && JSON.stringify(value()) === dropped) return
    try {
      if (dirty()) localStorage.setItem(k, JSON.stringify({ base: hash(s), value: value(), at: restored.value ?? new Date().toISOString() } satisfies StoredDraft<T>))
      // An offered older draft stays until it's put back or dropped.
      else if (!stale.value) localStorage.removeItem(k)
    } catch {
      // Storage full or blocked: the changes live only in the page.
    }
  }

  // Kept as they change, a moment after typing stops.
  let timer: ReturnType<typeof setTimeout> | undefined
  watch(() => [key(), JSON.stringify(value()), dirty()], () => {
    if (dropped !== null && JSON.stringify(value()) !== dropped) dropped = null
    clearTimeout(timer)
    timer = setTimeout(write, 300)
  })
  // A new item: what was shown about the last one goes (at once, before the editor checks the new one's).
  watch(key, () => { restored.value = null; stale.value = null }, { flush: 'sync' })
  // Leaving the editor: what changed in the last moment is kept too.
  onScopeDispose(() => {
    clearTimeout(timer)
    write()
  })

  function put(draft: StoredDraft<T>) {
    applying = true
    try {
      apply(JSON.parse(JSON.stringify(draft.value)))
    } finally {
      applying = false
    }
    // Nothing to put back after all (the editor tidied it into what's saved): it goes.
    if (!dirty()) {
      const k = key()
      try { if (k) localStorage.removeItem(k) } catch { /* nothing to drop */ }
      return
    }
    restored.value = draft.at
  }

  return {
    restored,
    stale,
    check() {
      restored.value = null
      stale.value = null
      const k = key()
      const s = saved()
      if (!k || s === null) return
      const draft = read<T>(k)
      if (!draft) return
      if (JSON.stringify(draft.value) === s) {
        try { localStorage.removeItem(k) } catch { /* nothing to drop */ }
        return
      }
      if (draft.base === hash(s)) put(draft)
      else stale.value = draft
    },
    useStale() {
      if (!stale.value) return
      const draft = stale.value
      stale.value = null
      put(draft)
      write()
    },
    flush() {
      clearTimeout(timer)
      write()
    },
    clear() {
      clearTimeout(timer)
      dropped = JSON.stringify(value())
      const k = key()
      try { if (k) localStorage.removeItem(k) } catch { /* nothing to drop */ }
      restored.value = null
      stale.value = null
    }
  }
}
