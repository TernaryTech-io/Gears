// The Model Builder's draft: unsaved edits to a project's model document, kept in the browser
// (across tabs and reloads) until they're saved and built. Other pages add to it too, such as the
// External Data Sources wizard, which drafts a data source and its model there.
import { api, type ModelDocument, type RecordModel } from './api'

export interface Draft { baseCommit: string | null; document: ModelDocument; at: string }

export const draftKey = (projectId: string) => `gears.model-draft.${projectId}`

/** The stored draft, if any; drafts from before categories were removed list their models under categories. */
export function readDraft(projectId: string): Draft | null {
  try {
    const draft = JSON.parse(localStorage.getItem(draftKey(projectId)) ?? 'null')
    const legacy = draft?.document as { categories?: { models: RecordModel[] }[] } | undefined
    if (draft && !Array.isArray(draft.document?.models))
      draft.document = { baseCommit: draft.document?.baseCommit ?? null, interface: null, models: legacy?.categories?.flatMap(c => c.models ?? []) ?? [] }
    if (draft) normalize(draft.document)
    return draft
  } catch { return null }
}

export function writeDraft(projectId: string, baseCommit: string | null, document: ModelDocument) {
  try {
    localStorage.setItem(draftKey(projectId), JSON.stringify({ baseCommit, document, at: new Date().toISOString() }))
  } catch { /* storage unavailable: the draft lives only in memory */ }
}

/** Fills what older drafts and documents don't have. */
export function normalize(document: ModelDocument): ModelDocument {
  document.datasets ??= []
  document.dataSources ??= []
  for (const d of document.datasets) {
    d.values ??= []
    d.sort ??= 'None'
    for (const v of d.values) v.display ??= null
  }
  for (const s of document.dataSources) s.columns ??= []
  return document
}

/**
 * The saved document and what the Model Builder shows: the draft when it was made on the saved
 * commit, else the saved document.
 */
export async function currentDocument(projectId: string): Promise<{ saved: ModelDocument; current: ModelDocument; drafted: boolean }> {
  const saved = normalize((await api.model(projectId)).document)
  const draft = readDraft(projectId)
  return draft && draft.baseCommit === saved.baseCommit
    ? { saved, current: { ...draft.document, interface: saved.interface }, drafted: true }
    : { saved, current: structuredClone(saved), drafted: false }
}

/** Changes the Model Builder's draft (made from the saved document when there's none), for the next save. */
export async function changeDraft(projectId: string, change: (document: ModelDocument) => void) {
  const { saved, current } = await currentDocument(projectId)
  change(current)
  writeDraft(projectId, saved.baseCommit, current)
}
