// Export and import (Project-Export-Plan): what the Studio calls each kind of item.
const names: Record<string, [string, string]> = {
  model: ['Model', 'Models'], fileType: ['File type', 'File types'], shape: ['Shape', 'Shapes'], dataset: ['Dataset', 'Datasets'],
  dataSource: ['Data source', 'Data sources'], page: ['Page', 'Pages'], module: ['Module', 'Modules'], view: ['View', 'Views'],
  pipeline: ['Pipeline', 'Pipelines'], workflow: ['Workflow', 'Workflows'], storage: ['Storage', 'Storages'], converter: ['Converter', 'Converters'],
  fileCategory: ['File category', 'File categories'], query: ['Saved query', 'Saved queries'], pageFile: ['Page file', 'Page files'], logo: ['Logo', 'Logo'],
  theme: ['Theme', 'Theme'], navigation: ['Menu', 'Menu'], footer: ['Footer', 'Footer'], api: ['API settings', 'API settings'],
  application: ['Application', 'Application'], modelAccess: ['Model access', 'Model access'], automationGroups: ['Automation groups', 'Automation groups'],
  file: ['File', 'Other files']
}

/** A kind's name: one of it, or several. */
export function kindName(kind: string, count: number): string {
  const found = names[kind]
  return found ? found[count === 1 ? 0 : 1] : kind
}
