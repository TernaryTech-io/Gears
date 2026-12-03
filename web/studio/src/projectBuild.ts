// What a build of the project would do (Project-Build-Plan step 2), shared by every editor's
// [ Save | Build | Discard ]: the model saves not built yet, and the running parts (the API, the
// Worker) that read files changed since they started. An editor refreshes it after a save.
import { reactive } from 'vue'
import { api, type BuildPreview } from './api'

const previews = reactive<Record<string, BuildPreview | null>>({})

/** The project's build preview (null until read), read again on <c>refresh()</c>. */
export function useProjectBuild(projectId: string) {
  async function refresh() {
    try {
      previews[projectId] = await api.buildPreview(projectId)
    } catch {
      // Viewers and errors: nothing to show.
    }
  }
  if (!(projectId in previews)) {
    previews[projectId] = null
    void refresh()
  }
  return {
    get preview() { return previews[projectId] ?? null },
    refresh
  }
}

/** Tells every editor's Build to read again: after a save anywhere. */
export function projectSaved(projectId: string) {
  return useProjectBuild(projectId).refresh()
}
