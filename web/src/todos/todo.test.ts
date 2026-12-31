import { describe, expect, it } from 'vitest'
import type { PageNode } from '../tree/types'
import {
  dueDay,
  daysFrom,
  dueText,
  fromLocalInput,
  isDone,
  isOverdue,
  toLocalInput,
  withReminder,
  withTodoFields,
  withTodoFieldsOf,
} from './todo'

const page: PageNode = {
  id: 'p',
  parentId: null,
  title: 'Plan',
  sortKey: 'a0',
  version: 3,
  updatedAt: '2026-12-01T00:00:00Z',
}
const NOW = '2026-12-18T10:00:00.000Z'
const DUE = '2027-03-01T09:30:00.000Z'

describe('withTodoFields', () => {
  it('makes a page a to-do with no due date and no completion', () => {
    expect(withTodoFields(page, { isTodo: true }, NOW)).toEqual({ ...page, isTodo: true })
  })

  it('completes a to-do now, and keeps the time of one done already', () => {
    const todo = { ...page, isTodo: true }
    expect(withTodoFields(todo, { completed: true }, NOW).completedAt).toBe(NOW)
    const done = { ...todo, completedAt: '2026-12-01T08:00:00Z' }
    expect(withTodoFields(done, { completed: true }, NOW).completedAt).toBe(done.completedAt)
    expect(withTodoFields(done, { completed: false }, NOW)).toEqual(todo)
  })

  it('sets and clears the due date and leaves a field that is not named', () => {
    const todo = { ...page, isTodo: true, completedAt: NOW }
    expect(withTodoFields(todo, { dueAt: DUE }, NOW)).toEqual({
      ...todo,
      dueAt: DUE,
      reminder: true,
    })
    expect(withTodoFields({ ...todo, dueAt: DUE, reminder: true }, { dueAt: null }, NOW)).toEqual(
      todo,
    )
    expect(withTodoFields({ ...todo, dueAt: DUE }, { completed: true }, NOW).dueAt).toBe(DUE)
  })

  it('clears both for a page that stops being a to-do, as the server does', () => {
    const todo = { ...page, isTodo: true, completedAt: NOW, dueAt: DUE, reminder: true }
    expect(withTodoFields(todo, { isTodo: false }, NOW)).toEqual(page)
  })

  describe("the person's reminder, as the server's rules have it (run 2.6)", () => {
    const todo: PageNode = { ...page, isTodo: true }
    const LATER = '2027-03-02T09:30:00.000Z'

    it('comes with a due date where there was none: the one who sets it is reminded', () => {
      expect(withTodoFields(todo, { dueAt: DUE }, NOW).reminder).toBe(true)
      expect(withTodoFields(page, { isTodo: true, dueAt: DUE }, NOW).reminder).toBe(true)
    })

    it('stays as it was when the due date moves, or another field changes', () => {
      const on = { ...todo, dueAt: DUE, reminder: true }
      const off = { ...todo, dueAt: DUE }
      expect(withTodoFields(on, { dueAt: LATER }, NOW).reminder).toBe(true)
      expect(withTodoFields(off, { dueAt: LATER }, NOW)).not.toHaveProperty('reminder')
      expect(withTodoFields(on, { completed: true }, NOW).reminder).toBe(true)
      expect(withTodoFields(off, { completed: true }, NOW)).not.toHaveProperty('reminder')
    })

    it('goes with the due date', () => {
      const on = { ...todo, dueAt: DUE, reminder: true }
      expect(withTodoFields(on, { dueAt: null }, NOW)).not.toHaveProperty('reminder')
    })

    it('is not there for a to-do without a due date', () => {
      expect(withTodoFields(page, { isTodo: true }, NOW)).not.toHaveProperty('reminder')
      expect(withTodoFields(todo, { completed: true }, NOW)).not.toHaveProperty('reminder')
    })
  })

  it('changes nothing else of the page', () => {
    expect(withTodoFields(page, { isTodo: true }, NOW).version).toBe(3)
  })
})

describe('withTodoFieldsOf', () => {
  it('takes the to-do fields of another version of the page, and nothing else', () => {
    const shown = { ...page, parentId: null, isTodo: true, completedAt: NOW }
    const answered = { ...page, parentId: 'hidden', isTodo: true, dueAt: DUE }

    expect(withTodoFieldsOf(shown, answered)).toEqual({ ...page, isTodo: true, dueAt: DUE })
    expect(withTodoFieldsOf(shown, page)).toEqual(page)
  })

  it("takes the person's reminder too, and drops one the other version has not (run 2.6)", () => {
    const shown = { ...page, isTodo: true, dueAt: DUE }
    expect(withTodoFieldsOf(shown, { ...shown, reminder: true }).reminder).toBe(true)
    expect(withTodoFieldsOf({ ...shown, reminder: true }, shown)).not.toHaveProperty('reminder')
    expect(withTodoFieldsOf({ ...shown, reminder: true }, page)).toEqual(page)
  })
})

describe('withReminder', () => {
  it("turns the person's reminder on and off, and changes nothing else", () => {
    const todo = { ...page, isTodo: true, dueAt: DUE }
    expect(withReminder(todo, true)).toEqual({ ...todo, reminder: true })
    expect(withReminder({ ...todo, reminder: true }, false)).toEqual(todo)
  })
})

describe('isDone and isOverdue', () => {
  const now = new Date(NOW)

  it('is done only for a to-do with a completion', () => {
    expect(isDone({ isTodo: true, completedAt: NOW })).toBe(true)
    expect(isDone({ isTodo: true })).toBe(false)
    expect(isDone({ completedAt: NOW })).toBe(false)
  })

  it('is overdue when the time has passed and it is not done', () => {
    expect(isOverdue({ isTodo: true, dueAt: '2026-12-18T09:59:59Z' }, now)).toBe(true)
    expect(isOverdue({ isTodo: true, dueAt: '2026-12-18T10:00:01Z' }, now)).toBe(false)
    expect(isOverdue({ isTodo: true, dueAt: '2026-12-01T00:00:00Z', completedAt: NOW }, now)).toBe(
      false,
    )
    expect(isOverdue({ isTodo: true }, now)).toBe(false)
  })
})

describe('the due date field', () => {
  it("writes a time as the browser's own date and time to the minute", () => {
    expect(toLocalInput(new Date(2027, 2, 1, 9, 5, 42).toISOString())).toBe('2027-03-01T09:05')
  })

  it("reads the field's value in the browser's time zone, as a time in UTC", () => {
    expect(fromLocalInput('2027-03-01T09:05')).toBe(new Date(2027, 2, 1, 9, 5).toISOString())
    expect(fromLocalInput('2027-03-01T09:05:30')).toBe(new Date(2027, 2, 1, 9, 5, 30).toISOString())
  })

  it('reads nothing that is not a whole date and time the server takes', () => {
    expect(fromLocalInput('')).toBeNull()
    expect(fromLocalInput('2027-03-01')).toBeNull()
    expect(fromLocalInput('2027-02-30T25:00')).toBeNull()
    expect(fromLocalInput('next tuesday')).toBeNull()
    expect(fromLocalInput('1960-01-01T00:00')).toBeNull()
  })
})

describe('dueText', () => {
  const now = new Date(2026, 11, 18, 10, 0)

  it('counts days by the calendar in the browser, not by hours', () => {
    expect(daysFrom(now, new Date(2026, 11, 18, 23, 59))).toBe(0)
    expect(daysFrom(now, new Date(2026, 11, 19, 0, 1))).toBe(1)
    expect(daysFrom(now, new Date(2026, 11, 17, 23, 59))).toBe(-1)
  })

  it('names today, tomorrow and yesterday with the time', () => {
    const at = (day: number) => new Date(2026, 11, day, 17, 0).toISOString()
    expect(dueText(at(18), now, 'en')).toEqual({ day: 'today', time: '5:00 PM' })
    expect(dueText(at(19), now, 'en').day).toBe('tomorrow')
    expect(dueText(at(17), now, 'nl')).toEqual({ day: 'yesterday', time: '17:00' })
  })

  it('writes the date, with the weekday within a week and the year when it is another', () => {
    const near = dueText(new Date(2026, 11, 22, 9, 30).toISOString(), now, 'en')
    expect(near).toEqual({ day: 'date', text: 'Tue, Dec 22, 9:30 AM' })
    const later = dueText(new Date(2027, 2, 1, 9, 30).toISOString(), now, 'en')
    expect(later).toEqual({ day: 'date', text: 'Mar 1, 2027, 9:30 AM' })
  })
})

describe('dueDay', () => {
  const now = new Date(2027, 2, 10, 12)
  const day = (date: Date, locale = 'en') => dueDay(date.toISOString(), now, locale)

  it('is a word for today and the days beside it, whatever the time', () => {
    expect(day(new Date(2027, 2, 10, 0, 5))).toBe('today')
    expect(day(new Date(2027, 2, 11, 23, 55))).toBe('tomorrow')
    expect(day(new Date(2027, 2, 9))).toBe('yesterday')
    expect(day(new Date(2027, 2, 11), 'nl')).toBe('morgen')
  })

  it('is a date otherwise, with the year only when it is another one', () => {
    expect(day(new Date(2027, 3, 2), 'en-GB')).toBe('2 Apr')
    expect(day(new Date(2028, 3, 2), 'en-GB')).toBe('2 Apr 2028')
  })
})
