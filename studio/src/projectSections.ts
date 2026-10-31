// The sections of a project, in the order the navigation lists them. Each has its own route
// (`/projects/{id}/{section}`). Icons are Tabler Icons names.

export interface ProjectSection {
  id: string
  label: string
  icon: string
  /** Work sections fill the page and bring their own panel; the others are regular pages. */
  workspace?: boolean
  description?: string
}

export const projectSections: ProjectSection[] = [
  { id: 'model', label: 'Model builder', icon: 'triangle-square-circle', workspace: true },
  { id: 'data', label: 'Query builder', icon: 'table', workspace: true },
  { id: 'views', label: 'View builder', icon: 'layout-dashboard', workspace: true },
  { id: 'code', label: 'Code', icon: 'code', workspace: true },
  { id: 'environments', label: 'Environments', icon: 'stack-2', workspace: true },
  { id: 'history', label: 'History', icon: 'history', workspace: true },
  { id: 'members', label: 'Members', icon: 'users', description: 'Who works on the project, and what their role lets them do.' },
  { id: 'settings', label: 'Settings', icon: 'settings', description: 'The project\'s name and description.' }
]

export function sectionOf(id: string | undefined): ProjectSection {
  return projectSections.find(s => s.id === id) ?? projectSections[0]
}
