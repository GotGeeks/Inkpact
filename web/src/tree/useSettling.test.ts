import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h } from 'vue'
import { FOLD_MS, HOLD_MS, LANDED_MS, useSettling } from './useSettling'

function start(states: Record<string, boolean | undefined>) {
  let settling!: ReturnType<typeof useSettling>
  const wrapper = mount(
    defineComponent({
      setup() {
        settling = useSettling((id) => states[id])
        return () => h('div')
      },
    }),
  )
  /** As the box does: it says so first, and then the page changes. */
  const press = (id: string) => {
    settling.press(id)
    states[id] = !states[id]
  }
  return { settling, press, states, wrapper }
}

const landed = (settling: ReturnType<typeof useSettling>) => [...settling.landed.value.ids]

describe('useSettling', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it.each([
    ['ticked', false],
    ['unticked', true],
  ])('keeps one that is %s at its place, folds it, and lights where it went', (_, before) => {
    const { settling, press } = start({ a: before })
    press('a')
    expect(settling.placeOf('a')).toBe(before)
    expect(settling.isFolding('a')).toBe(false)

    vi.advanceTimersByTime(HOLD_MS)
    expect(settling.placeOf('a')).toBe(before)
    expect(settling.isFolding('a')).toBe(true)
    expect(landed(settling)).toEqual([])

    vi.advanceTimersByTime(FOLD_MS)
    expect(settling.placeOf('a')).toBeUndefined()
    expect(landed(settling)).toEqual(['a'])

    vi.advanceTimersByTime(LANDED_MS)
    expect(landed(settling)).toEqual([])
  })

  it('lets those that are ticked one after another go together, so that no row moves in between', () => {
    const { settling, press } = start({ a: false, b: false })
    press('a')
    vi.advanceTimersByTime(HOLD_MS - 1)
    press('b')
    vi.advanceTimersByTime(HOLD_MS - 1)
    expect(settling.isFolding('a')).toBe(false)
    vi.advanceTimersByTime(1 + FOLD_MS)
    expect(landed(settling)).toEqual(['a', 'b'])
  })

  it('leaves one alone that is ticked while another folds, and lights the second arrival anew', () => {
    const { settling, press } = start({ a: false, b: false })
    press('a')
    vi.advanceTimersByTime(HOLD_MS)
    press('b')
    vi.advanceTimersByTime(FOLD_MS)
    expect(landed(settling)).toEqual(['a'])
    expect(settling.placeOf('b')).toBe(false)
    const first = settling.landed.value.round

    vi.advanceTimersByTime(HOLD_MS)
    expect(landed(settling)).toEqual(['b'])
    expect(settling.landed.value.round).toBe(first + 1)
  })

  it.each([
    ['before it folds', HOLD_MS - 1],
    ['while it folds', HOLD_MS + 1],
  ])('stays where it is when it is pressed again %s', (_, after) => {
    const { settling, press } = start({ a: false })
    press('a')
    vi.advanceTimersByTime(after)
    press('a')
    expect(settling.placeOf('a')).toBeUndefined()
    expect(settling.isFolding('a')).toBe(false)
    vi.advanceTimersByTime(HOLD_MS + FOLD_MS)
    expect(landed(settling)).toEqual([])
  })

  it('lights nothing for one that the server refused, or that is gone', () => {
    const { settling, press, states } = start({ a: false, b: false })
    press('a')
    press('b')
    states.a = false
    states.b = undefined
    vi.advanceTimersByTime(HOLD_MS)
    expect(settling.isFolding('a')).toBe(false)
    vi.advanceTimersByTime(FOLD_MS)
    expect(settling.placeOf('a')).toBeUndefined()
    expect(landed(settling)).toEqual([])
  })

  it('stops its timers with the list', () => {
    const { press, wrapper } = start({ a: false })
    press('a')
    wrapper.unmount()
    expect(vi.getTimerCount()).toBe(0)
  })
})
