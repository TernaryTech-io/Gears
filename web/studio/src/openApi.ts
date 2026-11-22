// An environment's API documentation, as the documentation page shows it: the OpenAPI 3.1 document
// Gears builds (OpenApiBuilder.cs) read into data sources, their models and each model's
// operations, with references followed. Nothing here is specific to Gears' documents beyond what
// OpenAPI allows, so a document from elsewhere reads too; Redoc's x-tagGroups groups the models.

export type JsonValue = string | number | boolean | null | JsonValue[] | { [key: string]: JsonValue }

export interface Schema {
  $ref?: string
  type?: string | string[]
  format?: string
  description?: string
  enum?: JsonValue[]
  items?: Schema
  properties?: Record<string, Schema>
  required?: string[]
  oneOf?: Schema[]
  anyOf?: Schema[]
  allOf?: Schema[]
  readOnly?: boolean
  default?: JsonValue
  pattern?: string
  minimum?: number | string
  maximum?: number | string
  minLength?: number
  maxLength?: number
  examples?: JsonValue[]
  example?: JsonValue
}

export interface MediaType { schema?: Schema; example?: JsonValue; examples?: Record<string, { value?: JsonValue }> }
export interface Parameter { $ref?: string; name: string; in: string; description?: string; required?: boolean; schema?: Schema }
export interface RequestBody { $ref?: string; description?: string; required?: boolean; content?: Record<string, MediaType> }
export interface Response { $ref?: string; description?: string; content?: Record<string, MediaType> }
export interface Operation {
  tags?: string[]; summary?: string; description?: string; operationId?: string
  parameters?: Parameter[]; requestBody?: RequestBody; responses?: Record<string, Response>
}
export interface SecurityScheme { type?: string; scheme?: string; bearerFormat?: string; description?: string; name?: string; in?: string }

export interface OpenApiDocument {
  openapi: string
  info: { title: string; version: string; description?: string }
  servers?: { url: string; description?: string }[]
  paths?: Record<string, Record<string, Operation | Parameter[] | string>>
  components?: {
    schemas?: Record<string, Schema>
    responses?: Record<string, Response>
    parameters?: Record<string, Parameter>
    requestBodies?: Record<string, RequestBody>
    securitySchemes?: Record<string, SecurityScheme>
  }
  tags?: { name: string; description?: string }[]
  'x-tagGroups'?: { name: string; tags: string[] }[]
}

/** The methods shown, in this order on each path. */
export const methods = ['get', 'post', 'put', 'patch', 'delete'] as const

export interface DocBody { mediaType: string; required: boolean; description?: string; schema?: Schema; example?: JsonValue }
export interface DocResponse { status: string; description: string; mediaType?: string; schema?: Schema; example?: JsonValue }
export interface DocOperation {
  /** The page's link to it: `create-product` for `createProduct`. */
  anchor: string
  method: string
  path: string
  summary: string
  description?: string
  parameters: Parameter[]
  body?: DocBody
  /** What it answers when it works (2xx). */
  responses: DocResponse[]
  /** What it answers when it doesn't (4xx, 5xx): problem details. */
  problems: DocResponse[]
}
export interface DocModel { name: string; anchor: string; description?: string; schema?: Schema; operations: DocOperation[] }
export interface DocGroup { name: string; models: DocModel[] }

/** `createProduct` → `create-product`: lower case words joined by dashes. */
export function anchorOf(text: string): string {
  return text.replace(/([a-z0-9])([A-Z])/g, '$1-$2').replace(/([A-Z]+)([A-Z][a-z])/g, '$1-$2').replace(/[^A-Za-z0-9]+/g, '-').replace(/^-|-$/g, '').toLowerCase()
}

/** What `$ref` (`#/components/schemas/Product`) names: `Product`. */
export const refName = (ref: string) => decodeURIComponent(ref.split('/').pop() ?? ref)

/** Follows a reference within the document (`#/components/…`); anything else is returned as it is. */
export function resolve<T extends { $ref?: string }>(doc: OpenApiDocument, value: T | undefined): T | undefined {
  let current: unknown = value
  for (let i = 0; i < 10 && current && typeof current === 'object' && typeof (current as { $ref?: unknown }).$ref === 'string'; i++) {
    const ref = (current as { $ref: string }).$ref
    if (!ref.startsWith('#/')) break
    current = ref.slice(2).split('/').map(p => decodeURIComponent(p.replace(/~1/g, '/').replace(/~0/g, '~')))
      .reduce<unknown>((at, part) => (at && typeof at === 'object' ? (at as Record<string, unknown>)[part] : undefined), doc)
  }
  return current as T | undefined
}

function json(content: Record<string, MediaType> | undefined): { mediaType?: string; media?: MediaType } {
  if (!content) return {}
  const mediaType = Object.keys(content).find(t => t.includes('json')) ?? Object.keys(content)[0]
  return { mediaType, media: mediaType ? content[mediaType] : undefined }
}

function exampleOf(doc: OpenApiDocument, media: MediaType | undefined): JsonValue | undefined {
  if (!media) return undefined
  if (media.example !== undefined) return media.example
  const named = media.examples && Object.values(media.examples)[0]?.value
  if (named !== undefined) return named
  const schema = resolve(doc, media.schema)
  return schema?.examples?.[0] ?? schema?.example
}

function operation(doc: OpenApiDocument, path: string, method: string, op: Operation, shared: Parameter[]): DocOperation {
  const parameters = [...shared, ...(op.parameters ?? [])].map(p => resolve(doc, p)).filter((p): p is Parameter => !!p)
  const requestBody = resolve(doc, op.requestBody)
  let body: DocBody | undefined
  if (requestBody?.content) {
    const { mediaType, media } = json(requestBody.content)
    body = { mediaType: mediaType!, required: !!requestBody.required, description: requestBody.description, schema: media?.schema, example: exampleOf(doc, media) }
  }
  const responses: DocResponse[] = []
  const problems: DocResponse[] = []
  for (const [status, value] of Object.entries(op.responses ?? {})) {
    const response = resolve(doc, value)
    const { mediaType, media } = json(response?.content)
    const answer = { status, description: response?.description ?? '', mediaType, schema: media?.schema, example: exampleOf(doc, media) }
    ;(/^[23]/.test(status) ? responses : problems).push(answer)
  }
  return {
    anchor: anchorOf(op.operationId ?? `${method} ${path}`), method: method.toUpperCase(), path,
    summary: op.summary ?? `${method.toUpperCase()} ${path}`, description: op.description, parameters, body, responses, problems
  }
}

/**
 * The document's data sources, each with its models (OpenAPI's tags) and their operations, in the
 * document's order. Without x-tagGroups, every model is in one group named after the API.
 */
export function readDocument(doc: OpenApiDocument): DocGroup[] {
  const models = new Map<string, DocModel>()
  const model = (name: string) => {
    let found = models.get(name)
    if (!found) {
      const tag = doc.tags?.find(t => t.name === name)
      found = { name, anchor: anchorOf(name), description: tag?.description, schema: doc.components?.schemas?.[name], operations: [] }
      models.set(name, found)
    }
    return found
  }
  doc.tags?.forEach(t => model(t.name))
  for (const [path, item] of Object.entries(doc.paths ?? {})) {
    const shared = Array.isArray(item.parameters) ? item.parameters as Parameter[] : []
    for (const method of methods) {
      const op = item[method] as Operation | undefined
      if (!op) continue
      const read = operation(doc, path, method, op, shared)
      for (const tag of op.tags?.length ? op.tags : ['Other']) model(tag).operations.push(read)
    }
  }
  const used = [...models.values()].filter(m => m.operations.length)
  const groups = doc['x-tagGroups']?.length
    ? doc['x-tagGroups'].map(g => ({ name: g.name, models: g.tags.map(t => models.get(t)).filter((m): m is DocModel => !!m && m.operations.length > 0) }))
    : [{ name: doc.info.title, models: used }]
  // Models no group names go at the end, so none is lost.
  const grouped = new Set(groups.flatMap(g => g.models))
  const rest = used.filter(m => !grouped.has(m))
  if (rest.length) groups.push({ name: 'Other', models: rest })
  return groups.filter(g => g.models.length)
}

// ---- Schemas as rows ----

const types = (schema: Schema) => (Array.isArray(schema.type) ? schema.type : schema.type ? [schema.type] : [])

/** The schemas a value may take, without null; a single reference or allOf followed. */
function variants(doc: OpenApiDocument, schema: Schema | undefined): Schema[] {
  if (!schema) return []
  if (schema.$ref) return [schema]
  if (schema.allOf?.length === 1 && !schema.properties) return variants(doc, schema.allOf[0])
  const choices = schema.oneOf ?? schema.anyOf
  if (choices) return choices.filter(c => !types(c).includes('null') || types(c).length > 1)
  return [schema]
}

/** Whether a value may be null. */
export function nullable(schema: Schema | undefined): boolean {
  if (!schema) return false
  return types(schema).includes('null') || !!(schema.oneOf ?? schema.anyOf)?.some(c => types(c).length === 1 && types(c)[0] === 'null')
}

/** A schema's type as people read it: `string (date)`, `Product[]`, `FilterCondition or FilterGroup`. */
export function typeLabel(doc: OpenApiDocument, schema: Schema | undefined): string {
  if (!schema) return 'any'
  const options = variants(doc, schema)
  if (options.length > 1) return options.map(o => typeLabel(doc, o)).join(' or ')
  const one = options[0] ?? schema
  if (one.$ref) return refName(one.$ref)
  const named = types(one).filter(t => t !== 'null')
  if (named.includes('array')) {
    const items = typeLabel(doc, one.items)
    return items.includes(' or ') ? `(${items})[]` : `${items}[]`
  }
  if (!named.length) return one.properties ? 'object' : 'any'
  if (one.format === 'binary') return 'file'
  return named.join(' or ') + (one.format ? ` (${one.format})` : '')
}

/** A property's limits and choices, as a sentence or two. */
export function constraints(schema: Schema | undefined): string[] {
  if (!schema) return []
  const notes: string[] = []
  const text = (v: unknown) => (typeof v === 'string' ? v : JSON.stringify(v))
  if (schema.enum?.length) notes.push(`One of: ${schema.enum.map(text).join(', ')}.`)
  if (schema.minLength !== undefined && schema.maxLength !== undefined) notes.push(`${schema.minLength} to ${schema.maxLength} characters.`)
  else if (schema.maxLength !== undefined) notes.push(`At most ${schema.maxLength} characters.`)
  else if (schema.minLength !== undefined) notes.push(`At least ${schema.minLength} characters.`)
  if (schema.minimum !== undefined && schema.maximum !== undefined) notes.push(`From ${schema.minimum} to ${schema.maximum}.`)
  else if (schema.minimum !== undefined) notes.push(`At least ${schema.minimum}.`)
  else if (schema.maximum !== undefined) notes.push(`At most ${schema.maximum}.`)
  if (schema.pattern) notes.push(`Matches ${schema.pattern}.`)
  if (schema.default !== undefined) notes.push(`Defaults to ${text(schema.default)}.`)
  return notes
}

export interface SchemaRow {
  /** Where it is in the schema, such as `version.createdAt`: its key, and what opens it. */
  key: string
  depth: number
  name: string
  type: string
  required: boolean
  nullable: boolean
  readOnly: boolean
  description: string
  /** Whether it has properties of its own to show. */
  expandable: boolean
  expanded: boolean
}

/**
 * The properties a value of `schema` has: an object's, an array's items', a single reference's.
 * A value that may be one of several kinds has a row for each kind that has properties.
 */
function children(doc: OpenApiDocument, schema: Schema | undefined): { name: string; schema: Schema; required: boolean }[] {
  const options = variants(doc, schema)
  if (options.length > 1)
    return options.filter(o => children(doc, o).length > 0).map(o => ({ name: `(${typeLabel(doc, o)})`, schema: o, required: false }))
  const first = options[0]
  if (!first) return []
  const one = first.$ref ? resolve(doc, first) ?? first : first
  if (types(one).includes('array')) return children(doc, one.items)
  return Object.entries(one.properties ?? {}).map(([name, s]) => ({ name, schema: s, required: !!one.required?.includes(name) }))
}

/** The type a row opens, when it's one schema (or an array of one): a type already open above it isn't opened again. */
function refOf(doc: OpenApiDocument, schema: Schema): string | undefined {
  const options = variants(doc, schema)
  if (options.length !== 1) return undefined
  if (options[0].$ref) return options[0].$ref
  const items = types(options[0]).includes('array') ? variants(doc, options[0].items) : []
  return items.length === 1 ? items[0].$ref : undefined
}

/**
 * A schema's properties as table rows, those `expanded` names (by key) followed by theirs, a level
 * deeper. A type already open above a row isn't offered again, so a schema that holds itself (a
 * filter group's groups) doesn't open without end.
 */
export function schemaRows(doc: OpenApiDocument, schema: Schema | undefined, expanded: Set<string>): SchemaRow[] {
  const rows: SchemaRow[] = []
  const walk = (of: Schema | undefined, prefix: string, depth: number, seen: Set<string>) => {
    for (const child of children(doc, of)) {
      const key = prefix ? `${prefix}.${child.name}` : child.name
      const resolved = resolve(doc, child.schema) ?? child.schema
      const ref = refOf(doc, child.schema)
      const open = expanded.has(key)
      const next = new Set(seen)
      if (ref) next.add(ref)
      const expandable = depth < 6 && (!ref || !seen.has(ref)) && children(doc, child.schema).length > 0
      const description = [resolved.description ?? child.schema.description, ...constraints(resolved)].filter(Boolean).join(' ')
      rows.push({
        key, depth, name: child.name, type: typeLabel(doc, child.schema), required: child.required,
        nullable: nullable(child.schema) || nullable(resolved), readOnly: !!(child.schema.readOnly ?? resolved.readOnly),
        description, expandable, expanded: open && expandable
      })
      if (open && expandable) walk(child.schema, key, depth + 1, next)
    }
  }
  const root = schema && refOf(doc, schema)
  walk(schema, '', 0, new Set(root ? [root] : []))
  return rows
}

/** An HTTP status's usual words. */
export function statusText(status: string): string {
  const words: Record<string, string> = {
    200: 'OK', 201: 'Created', 204: 'No content', 304: 'Not modified', 400: 'Bad request', 401: 'Unauthorized', 403: 'Forbidden',
    404: 'Not found', 409: 'Conflict', 413: 'Too large', 415: 'Unsupported media type', 422: 'Unprocessable', 500: 'Server error', 503: 'Unavailable'
  }
  return words[status] ?? ''
}

/**
 * Which documented model a body or response is, when it's only that: one, a list of them, or
 * either. The page then links to the model's properties instead of listing them again.
 */
export function modelOf(doc: OpenApiDocument, schema: Schema | undefined, models: ReadonlySet<string>): { name: string; shape: 'one' | 'list' | 'either' } | undefined {
  const named = (s: Schema | undefined) => (s?.$ref && models.has(refName(s.$ref)) ? refName(s.$ref) : undefined)
  const listOf = (s: Schema | undefined) => (s && types(s).includes('array') ? named(s.items) : undefined)
  const options = variants(doc, schema)
  if (options.length === 1) {
    const one = named(options[0])
    if (one) return { name: one, shape: 'one' }
    const list = listOf(options[0])
    if (list) return { name: list, shape: 'list' }
  }
  if (options.length === 2) {
    const one = named(options[0]) ?? named(options[1])
    const list = listOf(options[0]) ?? listOf(options[1])
    if (one && one === list) return { name: one, shape: 'either' }
  }
  return undefined
}

/** Text with `code` in backticks, in parts, so the code can be shown as code (nothing else is formatted). */
export function textParts(text: string | undefined): { text: string; code: boolean }[] {
  return (text ?? '').split(/(`[^`]+`)/).filter(Boolean).map(part => part.startsWith('`') && part.endsWith('`') && part.length > 2
    ? { text: part.slice(1, -1), code: true }
    : { text: part, code: false })
}
