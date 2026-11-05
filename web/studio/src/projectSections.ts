// The sections of a project, in the order the navigation lists them, under their menu groups. Each
// has its own route (`/projects/{id}/{section}`). Icons are Tabler Icons names.

export interface ProjectSection {
  id: string
  label: string
  icon: string
  /** Work sections fill the page and bring their own panel; the others are regular pages. */
  workspace?: boolean
  description?: string
  /** Sections the back end can't serve yet: the Studio shows what's planned instead. */
  planned?: string[]
}

export interface SectionGroup {
  id: string
  label: string
  icon: string
  /** Only shown when the project has an Application (its "Has Application" setting). */
  application?: boolean
  sections: ProjectSection[]
}

export const sectionGroups: SectionGroup[] = [
  {
    id: 'schema', label: 'Schema', icon: 'triangle-square-circle',
    sections: [
      { id: 'model', label: 'Model Builder', icon: 'triangle-square-circle', workspace: true },
      { id: 'datasets', label: 'Datasets', icon: 'list-details', workspace: true },
      {
        id: 'triggers', label: 'Event Triggers', icon: 'bolt',
        description: 'Logic that runs when records change or queries run.',
        planned: [
          'Models: On Create, before a new record is saved',
          'Models: On Before Save, for validation before the change is committed',
          'Models: On After Save, to run more logic, such as updating another record',
          'Models: On Delete',
          'Queries: On Before Execute and On After Execute'
        ]
      },
      { id: 'code', label: 'Code', icon: 'code', workspace: true }
    ]
  },
  {
    id: 'data', label: 'Query Builder', icon: 'table',
    sections: [{ id: 'data', label: 'Query Builder', icon: 'table', workspace: true }]
  },
  {
    id: 'sources', label: 'External Data Sources', icon: 'plug-connected',
    sections: [{
      id: 'sources', label: 'External Data Sources', icon: 'plug-connected',
      description: 'Data from outside the Project Database: files now, other databases and APIs later. The model of each is built in the Model Builder.'
    }]
  },
  {
    id: 'files', label: 'File Storage', icon: 'folders',
    sections: [
      {
        id: 'storage', label: 'Database Storage', icon: 'chart-pie',
        description: 'How much the Project Database file store of the environment selected in the top bar holds.'
      },
      {
        id: 'files', label: 'Files', icon: 'folders',
        description: 'The files in the Project Database file store of the environment selected in the top bar: upload, download, tag and delete them.'
      }
    ]
  },
  {
    id: 'app', label: 'App Builder', icon: 'app-window', application: true,
    sections: [
      { id: 'theme', label: 'Theme Designer', icon: 'palette', workspace: true },
      { id: 'navigation', label: 'Navigation Builder', icon: 'list-tree', workspace: true },
      { id: 'pages', label: 'Page Builder', icon: 'layout-dashboard', workspace: true },
      {
        id: 'modules', label: 'Module Builder', icon: 'components',
        description: 'Reusable modules to place on pages.',
        planned: [
          'Tables, data grids, charts and stat cards',
          'A saved query for each module that shows data, or a new one from the Query Builder',
          'Tables: simple, state or advanced; selectable rows, inline editing, truncated values',
          'Creating records from a table, in a modal or a panel that slides in from the right'
        ]
      }
    ]
  },
  {
    id: 'project', label: 'Project', icon: 'box',
    sections: [
      { id: 'settings', label: 'Settings', icon: 'settings', description: 'The project\'s name, description and options.' }
    ]
  },
  {
    id: 'environment', label: 'Environment', icon: 'stack-2',
    sections: [
      { id: 'environments', label: 'Overview', icon: 'stack-2', workspace: true },
      { id: 'database', label: 'Database', icon: 'database', description: 'The database of the environment selected in the top bar: its connection, and recreating it.' },
      { id: 'history', label: 'History', icon: 'history', workspace: true },
      { id: 'members', label: 'Members', icon: 'users', description: 'Who works in this environment, and what their role lets them do.' },
      {
        id: 'vault', label: 'Vault', icon: 'lock',
        description: 'Credentials and secrets for this environment, as encrypted key/value pairs.',
        planned: [
          'Add, edit and remove secrets by key',
          'Encrypted with a key unique to the environment, or an imported certificate',
          'Used by data sources, API keys and integrations instead of plain settings'
        ]
      },
      {
        id: 'repository', label: 'Repository', icon: 'git-branch',
        description: 'A git repository the project\'s code is kept in.',
        planned: ['GitHub', 'GitLab', 'Gitea']
      }
    ]
  }
]

export const projectSections: ProjectSection[] = sectionGroups.flatMap(g => g.sections)

// Earlier section ids, kept so old links still open.
const renamed: Record<string, string> = { views: 'pages' }

export function sectionOf(id: string | undefined): ProjectSection {
  const key = id && (renamed[id] ?? id)
  return projectSections.find(s => s.id === key) ?? projectSections[0]
}
