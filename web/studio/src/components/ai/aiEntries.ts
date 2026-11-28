// A chat's entries as the Studio shows them (AI-Studio-Plan steps 3 and 6): what the builder said,
// and what the AI did in reply (its steps, its text, what it saved), built up from a turn's events.
import type { AiEvent, AiQuestion } from '../../api'

export interface AiStep { tool: string; on: string | null; result: string | null; saved: boolean | null }
export interface AiEntry {
  role: 'user' | 'assistant'
  text: string
  steps: AiStep[]
  saved: { message: string; changes: string[] } | null
  unsaved: { issues: string[] } | null
  error: string | null
  working: boolean
  /** The planner's questions, shown as cards to answer (AI-Build-Quality-Plan step 5). */
  questions?: AiQuestion[] | null
}

export const userEntry = (text: string): AiEntry => ({ role: 'user', text, steps: [], saved: null, unsaved: null, error: null, working: false })
export const replyEntry = (): AiEntry => ({ role: 'assistant', text: '', steps: [], saved: null, unsaved: null, error: null, working: true })

/** A tool's step, as the builder would say it; a check or a warning beside it says how it went. */
export const toolLabel = (tool: string) => ({
  gears_overview: 'Read the project', describe: 'Look up', check_project: 'Check the project',
  get_model: 'Read the model', save_model: 'Save the model', remove_model: 'Remove the model', rename_model: 'Rename the model', rename_property: 'Rename in',
  get_dataset: 'Read the dataset', save_dataset: 'Save the dataset', remove_dataset: 'Remove the dataset',
  get_samples: 'Read the sample data for', save_samples: 'Save the sample data for', remove_samples: 'Remove the sample data for',
  get_page: 'Read the page', save_page: 'Save the page', remove_page: 'Remove the page', get_module: 'Read the module', save_module: 'Save the module',
  remove_module: 'Remove the module', get_menu: 'Read the menu', save_menu: 'Save the menu', get_footer: 'Read the footer', save_footer: 'Save the footer',
  get_workflow: 'Read the workflow', save_workflow: 'Save the workflow', remove_workflow: 'Remove the workflow', propose_plan: 'Propose the plan'
} as Record<string, string>)[tool] ?? tool
export const stepText = (step: AiStep) => step.on ? `${toolLabel(step.tool)} ${step.on}` : toolLabel(step.tool)

/** Applies a turn's event to its reply. */
export function applyEvent(entry: AiEntry, event: AiEvent) {
  switch (event.type) {
    case 'text': entry.text += event.text ?? ''; break
    case 'tool': entry.steps.push({ tool: event.tool ?? '', on: event.text ?? null, result: null, saved: null }); break
    case 'result': {
      const step = [...entry.steps].reverse().find(s => s.result === null)
      if (step) { step.result = event.text ?? null; step.saved = event.saved ?? null }
      break
    }
    case 'saved': entry.saved = { message: event.text ?? '', changes: event.changes ?? [] }; break
    case 'unsaved': entry.unsaved = { issues: event.issues ?? [] }; break
    case 'error': entry.error = event.text ?? 'Something went wrong.'; break
    case 'questions': entry.questions = event.text ? JSON.parse(event.text) as AiQuestion[] : null; break
    case 'done': entry.working = false; break
  }
}
