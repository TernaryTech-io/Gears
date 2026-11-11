// Times of day and moments, as the Time and Date and time inputs keep them: a time is 24-hour
// "HH:mm" (or "HH:mm:ss"); a moment is always UTC, ISO 8601 with Z ("YYYY-MM-DDTHH:mm:ssZ"), and is
// shown and typed in the user's time zone.

const pad = (n: number) => String(n).padStart(2, '0')

/** A time of day's seconds since midnight; null when it isn't one. */
export function timeSeconds(text: unknown): number | null {
  const m = typeof text === 'string' ? /^(\d{1,2}):(\d{2})(?::(\d{2}))?$/.exec(text.trim()) : null
  if (!m) return null
  const [h, mi, s] = [Number(m[1]), Number(m[2]), Number(m[3] ?? 0)]
  return h < 24 && mi < 60 && s < 60 ? h * 3600 + mi * 60 + s : null
}

/** A time of day written as kept: "HH:mm", or "HH:mm:ss" when it has seconds; '' when it isn't one. */
export function normalTime(text: unknown): string {
  const t = timeSeconds(text)
  if (t === null) return ''
  const seconds = /:\d{2}:\d{2}$/.test(String(text).trim())
  return `${pad(Math.floor(t / 3600))}:${pad(Math.floor(t / 60) % 60)}${seconds ? `:${pad(t % 60)}` : ''}`
}

/** A moment from what's kept (or anything Date reads); null when it isn't one. */
export function moment(value: unknown): Date | null {
  if (typeof value !== 'string' || !value.trim()) return null
  const d = new Date(value.trim())
  return Number.isNaN(d.getTime()) ? null : d
}

/** A moment as kept: UTC with Z, to the second; '' when it isn't one. */
export function utcText(value: unknown): string {
  const d = value instanceof Date ? value : moment(value)
  return d ? d.toISOString().replace(/\.\d{3}Z$/, 'Z') : ''
}

/** A moment's date and time where the user is: "YYYY-MM-DD", and "HH:mm" (or with seconds). */
export function localParts(value: unknown, seconds = false): { date: string; time: string } | null {
  const d = value instanceof Date ? value : moment(value)
  if (!d) return null
  return {
    date: `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`,
    time: `${pad(d.getHours())}:${pad(d.getMinutes())}${seconds ? `:${pad(d.getSeconds())}` : ''}`
  }
}

/** The moment of a date and a time where the user is, as kept (UTC); '' without a date. */
export function fromLocal(date: string | null | undefined, time: string | null | undefined): string {
  if (!date || !/^\d{4}-\d{2}-\d{2}$/.test(date)) return ''
  const t = timeSeconds(time) ?? 0
  const [y, m, d] = date.split('-').map(Number) as [number, number, number]
  return utcText(new Date(y, m - 1, d, Math.floor(t / 3600), Math.floor(t / 60) % 60, t % 60))
}

/** Whether times show with AM and PM: the Hours setting, or (As the browser does) the user's way. */
export function usesHour12(hours: unknown): boolean {
  if (hours === '12') return true
  if (hours === '24') return false
  try {
    return new Intl.DateTimeFormat(undefined, { hour: 'numeric' }).resolvedOptions().hour12 === true
  } catch {
    return false
  }
}

/** The list's step in minutes, from the List of times setting (none: no list). */
export function timeStep(step: unknown): 1 | 5 | 10 | 15 | 30 | 60 | null {
  const n = Number(step ?? 30)
  return ([1, 5, 10, 15, 30, 60] as const).find(s => s === n) ?? null
}

/** The user's time zone, for showing beside a moment (such as Europe/Paris). */
export function timeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone
  } catch {
    return 'local time'
  }
}
