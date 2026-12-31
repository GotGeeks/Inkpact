import type { PageNode, TodoFields } from '../tree/types'

/** A page without its to-do fields, as the server sends a page that is not a to-do. */
function withoutTodoFields(page: PageNode): PageNode {
  const rest: PageNode = { ...page }
  delete rest.isTodo
  delete rest.completedAt
  delete rest.dueAt
  delete rest.reminder
  return rest
}

/**
 * A page's to-do fields with a change applied, as the server applies it (run 2.5), for the tree to show at once. The
 * person's reminder follows the server's rules (run 2.6): a due date where there was none reminds the one who set it, a
 * due date that moves keeps it, and without a due date, or no longer a to-do, there is none.
 */
export function withTodoFields(page: PageNode, fields: TodoFields, now: string): PageNode {
  const isTodo = fields.isTodo ?? page.isTodo ?? false
  // The server leaves these out for a page that is not a to-do: so does this.
  const rest = withoutTodoFields(page)
  if (!isTodo) return rest
  let completedAt = page.completedAt
  if (fields.completed === true) completedAt ??= now
  else if (fields.completed === false) completedAt = undefined
  const dueAt = fields.dueAt === undefined ? page.dueAt : (fields.dueAt ?? undefined)
  const hadDue = page.isTodo === true && page.dueAt !== undefined
  const reminder = dueAt !== undefined && (hadDue ? page.reminder === true : true)
  return {
    ...rest,
    isTodo: true,
    ...(completedAt ? { completedAt } : {}),
    ...(dueAt ? { dueAt } : {}),
    ...(reminder ? { reminder } : {}),
  }
}

/** A page with the to-do fields of another version of it (the person's reminder too), and nothing else of that version. */
export function withTodoFieldsOf(page: PageNode, from: PageNode): PageNode {
  const next = withoutTodoFields(page)
  if (!from.isTodo) return next
  return {
    ...next,
    isTodo: true,
    ...(from.completedAt ? { completedAt: from.completedAt } : {}),
    ...(from.dueAt ? { dueAt: from.dueAt } : {}),
    ...(from.reminder ? { reminder: true } : {}),
  }
}

/** A page with the person's reminder on or off (run 2.6). */
export function withReminder(page: PageNode, on: boolean): PageNode {
  const next: PageNode = { ...page }
  delete next.reminder
  return on ? { ...next, reminder: true } : next
}

export function isDone(page: Pick<PageNode, 'isTodo' | 'completedAt'>): boolean {
  return page.isTodo === true && page.completedAt !== undefined
}

/** A to-do that is not done and whose time has passed. */
export function isOverdue(
  page: Pick<PageNode, 'isTodo' | 'completedAt' | 'dueAt'>,
  now: Date,
): boolean {
  return (
    page.isTodo === true &&
    page.completedAt === undefined &&
    page.dueAt !== undefined &&
    Date.parse(page.dueAt) < now.getTime()
  )
}

/**
 * A due date for a narrow row: the day alone, "today" and the days beside it in words. The browser has these words in every
 * language.
 */
export function dueDay(iso: string, now: Date, locale: string): string {
  const when = new Date(iso)
  const days = daysFrom(now, when)
  if (Math.abs(days) <= 1)
    return new Intl.RelativeTimeFormat(locale, { numeric: 'auto' }).format(days, 'day')
  return new Intl.DateTimeFormat(locale, {
    day: 'numeric',
    month: 'short',
    year: when.getFullYear() === now.getFullYear() ? undefined : 'numeric',
  }).format(when)
}

const pad = (value: number, length = 2) => String(value).padStart(length, '0')

/** A time as a `datetime-local` field holds it: the browser's own date and time to the minute (`2027-03-01T10:30`). */
export function toLocalInput(iso: string): string {
  const date = new Date(iso)
  return `${pad(date.getFullYear(), 4)}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`
}

/**
 * What a `datetime-local` field holds, as the time the server takes: in UTC, so with its offset (`Z`). Null when it is
 * not a date and a time this browser can read, or is outside what the server takes (1970 to the year 9999).
 */
export function fromLocalInput(value: string): string | null {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?$/.test(value)) return null
  // Without an offset, a date and a time are read in the browser's time zone.
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return null
  if (date.getTime() < 0 || date.getUTCFullYear() > 9999) return null
  return date.toISOString()
}

/** The earliest and latest values the due date field offers. */
export const DUE_MIN = '1970-01-01T00:00'
export const DUE_MAX = '9999-12-31T23:59'

/** Whole days from the day of `now` to the day of `when`, in the browser's time zone: 0 is today, 1 tomorrow. */
export function daysFrom(now: Date, when: Date): number {
  const start = (date: Date) =>
    new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime()
  return Math.round((start(when) - start(now)) / 86_400_000)
}

/** How a due date reads: which day (`today`, `tomorrow`, `yesterday`) when it is near, and the time. */
export type DueText =
  { day: 'today' | 'tomorrow' | 'yesterday'; time: string } | { day: 'date'; text: string }

export function dueText(iso: string, now: Date, locale: string): DueText {
  const when = new Date(iso)
  const time = new Intl.DateTimeFormat(locale, { timeStyle: 'short' }).format(when)
  const days = daysFrom(now, when)
  if (days === 0) return { day: 'today', time }
  if (days === 1) return { day: 'tomorrow', time }
  if (days === -1) return { day: 'yesterday', time }
  const sameYear = when.getFullYear() === now.getFullYear()
  const text = new Intl.DateTimeFormat(locale, {
    weekday: Math.abs(days) < 7 ? 'short' : undefined,
    day: 'numeric',
    month: 'short',
    year: sameYear ? undefined : 'numeric',
    hour: 'numeric',
    minute: '2-digit',
  }).format(when)
  return { day: 'date', text }
}
