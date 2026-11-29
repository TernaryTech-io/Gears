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
    id: 'schema', label: 'Schema Builder', icon: 'triangle-square-circle',
    sections: [
      { id: 'model', label: 'Models', icon: 'triangle-square-circle', workspace: true },
      { id: 'datasets', label: 'Datasets', icon: 'list-details', workspace: true },
      { id: 'data', label: 'Queries', icon: 'table', workspace: true },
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
      {
        id: 'sources', label: 'External Data Sources', icon: 'plug-connected',
        description: 'Data from outside the Project Database: files now, other databases and APIs later. The model of each is built in Models.'
      },
      {
        id: 'converters', label: 'Converters', icon: 'transform',
        description: "Converters turn incoming values into a property's type, such as '1.234,50 €' into a decimal. Built here, then used on a property's Conversions tab. Saved with the project's files, so they're promoted like them."
      },
      {
        id: 'file-categories', label: 'File Categories', icon: 'category',
        description: "Every file type is in one category, and access to files is given by category. Make the categories here; each file type model chooses its own in the Models. Saved with the project's files, so they're promoted like them."
      },
      { id: 'code', label: 'Code', icon: 'code', workspace: true }
    ]
  },
  {
    id: 'files', label: 'File Storage', icon: 'folders',
    sections: [
      {
        id: 'storages', label: 'Storages', icon: 'server-2',
        description: 'The drives the project uses: App files, and folders, shares and buckets. Added in Development; each environment sets where they are.'
      },
      {
        id: 'storage', label: 'Database Storage', icon: 'chart-pie',
        description: 'How much the Project Database file store of the environment selected in the top bar holds.'
      },
      {
        id: 'files', label: 'Files', icon: 'folders',
        description: 'The File Explorer: every drive of the environment selected in the top bar, App files and the storages. Browse folders, upload, rename, move, classify, tag and link files; Lists has the deleted ones to restore or purge.'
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
        id: 'modules', label: 'Module Builder', icon: 'components', workspace: true,
        description: 'Reusable modules to place on pages.'
      },
      { id: 'app-docs', label: 'Documentation', icon: 'book', workspace: true }
    ]
  },
  {
    id: 'api', label: 'Api Builder', icon: 'api',
    sections: [
      {
        id: 'api-endpoints', label: 'Api Endpoints', icon: 'route',
        description: 'Which models the app\'s API offers to service and user keys, and what they may do with each. The app\'s own pages aren\'t limited by these. Saved with the project\'s files, so they\'re promoted like them.'
      },
      {
        id: 'api-keys', label: 'Api Keys', icon: 'key',
        description: 'Keys that call the app\'s API from outside the Studio, for the environment selected in the top bar. Each is shown once, when it\'s made.'
      },
      {
        id: 'api-docs', label: 'Documentation', icon: 'file-description',
        description: 'The API documentation of the environment selected in the top bar: what its Api Keys may do, to read, share or download as OpenAPI. Members read it here; once it\'s published, anyone with its address can.'
      },
      {
        id: 'webhooks', label: 'Web Hooks', icon: 'webhook',
        description: 'Calls to other services when records change.',
        planned: [
          'Call a URL when a model\'s records are created, updated or deleted',
          'Signed requests, retries and a delivery log'
        ]
      }
    ]
  },
  {
    id: 'automation', label: 'Automation', icon: 'route-2',
    sections: [
      { id: 'pipelines', label: 'Pipelines', icon: 'route-2', workspace: true },
      { id: 'workflows', label: 'Workflows', icon: 'git-merge', workspace: true },
      {
        id: 'schedules', label: 'Schedules', icon: 'clock',
        description: "The Schedule triggers of the environment selected in the top bar's pipelines and workflows: when they fire next, how they went, and whether they fire there."
      },
      {
        id: 'runs', label: 'Runs', icon: 'player-play',
        description: 'The runs of the environment selected in the top bar: their progress per node, and the states each item went through.',
        planned: [
          'Progress per node and field: Ok, Ignored, Needs Review',
          "An item's states, node by node, and its lineage",
          'Rerun from a node; roll back what Gears owns'
        ]
      },
      {
        id: 'reviews', label: 'Reviews', icon: 'checklist',
        description: 'Items a gate or a node held for someone to look at.',
        planned: ['Correct the values, then let the item go on', 'Approve or reject a gate between stages']
      }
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
        description: 'Secrets and credentials for the environment selected in the top bar, stored encrypted in its database. Code in the app reads them by name.'
      },
      {
        id: 'mail', label: 'Mail', icon: 'mail',
        description: "The mail server of the environment selected in the top bar, which its workflows' Email nodes send through. The password is a secret in its Vault."
      },
      {
        id: 'repository', label: 'Repository', icon: 'git-branch',
        description: 'A git repository the project\'s code is kept in.',
        planned: ['GitHub', 'GitLab', 'Gitea']
      }
    ]
  },
  {
    id: 'project', label: 'Project', icon: 'box',
    sections: [
      { id: 'settings', label: 'Settings', icon: 'settings', description: 'The project\'s name, description and options.' }
    ]
  }
]

/**
 * The project's dashboard (Project-Dashboard-Plan step 2): where opening a project lands. It isn't in
 * a menu group; the project's entry at the top of the sidebar goes to it.
 */
export const overviewSection: ProjectSection = {
  id: 'overview', label: 'Overview', icon: 'box',
  description: 'A summary of the environment selected in the top bar: its app, Workers, versions and recent changes.'
}

export const projectSections: ProjectSection[] = [overviewSection, ...sectionGroups.flatMap(g => g.sections)]

// Earlier section ids, kept so old links still open.
const renamed: Record<string, string> = {}

export function sectionOf(id: string | undefined): ProjectSection {
  const key = id && (renamed[id] ?? id)
  return projectSections.find(s => s.id === key) ?? projectSections[0]
}
