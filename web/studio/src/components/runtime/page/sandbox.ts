// Where a page's scripts run (Run script): never in the page itself.
// - A hidden iframe with sandbox="allow-scripts" and no allow-same-origin, so it has no origin: no
//   cookies, no storage, nothing of the app or its session. Its Content Security Policy blocks every
//   request (default-src 'none'), and eval.
// - Each script runs in a Worker the iframe makes, so a loop can't freeze the page, and is stopped
//   at the time limit (the project's Settings).
// - The script talks to the page only by messages, through `gears` (get, call, set, refresh, read,
//   notify, goTo) and `console`. The page checks each call (ScriptApi) and answers. Values are
//   copied (structured clone) both ways, never shared.

/** What a script may ask of the page; each is checked by the page. */
export interface ScriptApi {
  get(path: string): unknown
  call(name: string, method: string, params: Record<string, unknown>): unknown
  set(name: string, value: unknown): unknown
  refresh(item: string): unknown
  read(item: string, options: { skip?: number; take?: number }): unknown
  notify(title: string, message?: string, look?: string): unknown
  goTo(page: string, values?: Record<string, unknown>): unknown
  log(level: 'log' | 'info' | 'warn' | 'error', args: string[]): void
}
const OPS = new Set(['get', 'call', 'set', 'refresh', 'read', 'notify', 'goTo'])

// The Worker's own start: `gears` and `console` (by messages), then the script, as an async function.
const WORKER = `
const pending = new Map(); let next = 0;
const ask = (op, args) => new Promise((resolve, reject) => { const id = ++next; pending.set(id, { resolve, reject }); postMessage({ kind: 'api', id, op, args }); });
const show = a => { if (typeof a === 'string') return a; try { return JSON.stringify(a); } catch { return String(a); } };
const say = level => (...args) => postMessage({ kind: 'log', level, args: args.map(show) });
const gears = Object.freeze({
  get: path => ask('get', [path]),
  call: (name, method, params) => ask('call', [name, method, params ?? {}]),
  set: (name, value) => ask('set', [name, value]),
  refresh: item => ask('refresh', [item]),
  read: (item, options) => ask('read', [item, options ?? {}]),
  notify: (title, message, look) => ask('notify', [title, message, look]),
  goTo: (page, values) => ask('goTo', [page, values ?? {}])
});
const logger = Object.freeze({ log: say('log'), info: say('info'), warn: say('warn'), error: say('error') });
self.onmessage = async e => {
  const m = e.data;
  if (m.kind === 'answer') {
    const p = pending.get(m.id); if (!p) return; pending.delete(m.id);
    if (m.error) p.reject(new Error(m.error)); else p.resolve(m.value);
    return;
  }
  if (m.kind !== 'start') return;
  let value;
  try { value = await self.__script(gears, logger, m.context.item, m.context.index, m.context.rows); }
  catch (err) { postMessage({ kind: 'done', error: err && err.message ? err.message : String(err) }); return; }
  try { postMessage({ kind: 'done', value: value === undefined ? null : value }); }
  catch { postMessage({ kind: 'done', error: "Its result can't be copied to the page (a function, say)." }); }
};
`

// The iframe: makes a Worker for each run, passes messages between it and the page, stops it at the limit.
function frameMain(worker: string) {
  const runs = new Map<number, { worker: Worker; timer: ReturnType<typeof setTimeout>; url: string }>()
  const finish = (id: number, message: Record<string, unknown>) => {
    const run = runs.get(id)
    if (!run) return
    runs.delete(id)
    clearTimeout(run.timer)
    run.worker.terminate()
    URL.revokeObjectURL(run.url)
    parent.postMessage({ type: 'done', run: id, ...message }, '*')
  }
  addEventListener('message', (e: MessageEvent) => {
    if (e.source !== parent) return
    const m = e.data
    if (m.type === 'run') {
      const url = URL.createObjectURL(new Blob([`${worker}\nself.__script = async function (gears, console, item, index, rows) {\n${m.script}\n};`], { type: 'text/javascript' }))
      let w: Worker
      try {
        w = new Worker(url)
      } catch (err) {
        parent.postMessage({ type: 'done', run: m.id, error: `The script couldn't start: ${(err as Error).message}` }, '*')
        return
      }
      w.onmessage = (we: MessageEvent) => {
        const d = we.data
        if (d.kind === 'done') finish(m.id, d.error ? { error: d.error } : { value: d.value })
        else parent.postMessage({ type: d.kind, run: m.id, id: d.id, op: d.op, args: d.args, level: d.level }, '*')
      }
      w.onerror = (ev: ErrorEvent) => {
        ev.preventDefault()
        finish(m.id, { error: ev.message || 'The script failed.' })
      }
      const timer = setTimeout(() => finish(m.id, { error: `It ran past ${m.seconds} seconds and was stopped.` }), m.seconds * 1000)
      runs.set(m.id, { worker: w, timer, url })
      w.postMessage({ kind: 'start', context: m.context })
    } else if (m.type === 'answer') {
      runs.get(m.run)?.worker.postMessage({ kind: 'answer', id: m.id, value: m.value, error: m.error })
    }
  })
}
const FRAME = `<!doctype html><meta charset="utf-8">`
  + `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; worker-src blob:">`
  + `<script>(${frameMain.toString()})(${JSON.stringify(WORKER)})</script>`

/** A value as plain data (the page's reactive values can't be structured-cloned). */
const plain = (v: unknown): unknown => (v === undefined ? null : JSON.parse(JSON.stringify(v ?? null)))

/** A page's sandbox: made the first time a script runs; `dispose` takes it away. */
export function createSandbox() {
  let frame: HTMLIFrameElement | null = null
  let ready: Promise<void> = Promise.resolve()
  let next = 0
  const runs = new Map<number, { api: ScriptApi; resolve: (v: unknown) => void; reject: (e: Error) => void }>()

  function post(message: unknown) {
    frame?.contentWindow?.postMessage(message, '*')
  }
  function onMessage(e: MessageEvent) {
    if (!frame || e.source !== frame.contentWindow) return
    const m = e.data as { type: string; run: number; id?: number; op?: string; args?: unknown[]; level?: string; value?: unknown; error?: string }
    const run = runs.get(m.run)
    if (!run) return
    if (m.type === 'api') {
      if (!OPS.has(m.op ?? '') || !Array.isArray(m.args)) return post({ type: 'answer', run: m.run, id: m.id, error: `gears has no ${m.op}.` })
      Promise.resolve()
        .then(() => (run.api[m.op as keyof ScriptApi] as (...a: unknown[]) => unknown)(...m.args!))
        .then(value => post({ type: 'answer', run: m.run, id: m.id, value: plain(value) }),
          (err: unknown) => post({ type: 'answer', run: m.run, id: m.id, error: err instanceof Error ? err.message : String(err) }))
    } else if (m.type === 'log') {
      const level = (['log', 'info', 'warn', 'error'] as const).find(l => l === m.level) ?? 'log'
      run.api.log(level, Array.isArray(m.args) ? m.args.map(String) : [])
    } else if (m.type === 'done') {
      runs.delete(m.run)
      if (m.error) run.reject(new Error(m.error))
      else run.resolve(m.value ?? null)
    }
  }
  function ensure() {
    if (frame) return ready
    frame = document.createElement('iframe')
    frame.setAttribute('sandbox', 'allow-scripts')
    frame.setAttribute('aria-hidden', 'true')
    frame.setAttribute('tabindex', '-1')
    frame.title = 'Script sandbox'
    frame.style.display = 'none'
    frame.srcdoc = FRAME
    ready = new Promise(resolve => frame!.addEventListener('load', () => resolve(), { once: true }))
    window.addEventListener('message', onMessage)
    document.body.append(frame)
    return ready
  }

  /** Runs a script with its row (in a List view), the page's API, and a time limit; its result, or why it failed. */
  async function run(script: string, context: { item: unknown; index: unknown; rows?: unknown }, api: ScriptApi, seconds: number): Promise<unknown> {
    await ensure()
    const id = ++next
    return new Promise((resolve, reject) => {
      runs.set(id, { api, resolve, reject })
      post({ type: 'run', id, script, context: plain(context), seconds })
    })
  }
  function dispose() {
    window.removeEventListener('message', onMessage)
    frame?.remove()
    frame = null
    for (const r of runs.values()) r.reject(new Error('The page closed.'))
    runs.clear()
  }
  return { run, dispose }
}
