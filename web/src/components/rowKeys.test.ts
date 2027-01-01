import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref, withDirectives, type VNode } from 'vue'
import { focusPlace, placeIn, vRowKeys } from './rowKeys'

interface Row {
  id: string
  box?: boolean | 'disabled'
  buttons?: string[]
  open?: boolean
}

let wrapper: VueWrapper | undefined
const opened = vi.fn<(id: string) => void>()
afterEach(() => {
  wrapper?.unmount()
  document.body.innerHTML = ''
  opened.mockClear()
})

const rows = ref<Row[]>([])

function list(...items: Row[]) {
  rows.value = items
  const row = (item: Row): VNode =>
    h('li', { key: item.id }, [
      item.box
        ? h('input', { type: 'checkbox', id: `${item.id}-box`, disabled: item.box === 'disabled' })
        : null,
      h(
        'a',
        {
          href: '#',
          id: item.id,
          'aria-current': item.open ? 'page' : undefined,
          onClick: () => opened(item.id),
        },
        item.id,
      ),
      ...(item.buttons ?? []).map((name) => h('button', { id: `${item.id}-${name}` }, name)),
    ])
  const view = defineComponent({
    render: () => [
      h('h1', { id: 'heading', tabindex: -1 }, 'List'),
      rows.value.length > 0
        ? withDirectives(h('ul', { id: 'list' }, rows.value.map(row)), [
            [vRowKeys, () => document.getElementById('heading')],
          ])
        : null,
      h('input', { type: 'text', id: 'other' }),
    ],
  })
  wrapper = mount(view, { attachTo: document.body })
}

const element = (id: string) => document.getElementById(id)!
const focused = () => document.activeElement?.id
/** Presses the key where the focus is. Returns whether the browser would still do what it does with it. */
const press = (key: string, more: KeyboardEventInit = {}) =>
  document.activeElement!.dispatchEvent(
    new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...more }),
  )
const stops = () =>
  [...element('list').querySelectorAll<HTMLElement>('a, button, input:not(:disabled)')]
    .filter((each) => each.tabIndex === 0)
    .map((each) => each.id)

describe('the keys of a list', () => {
  it('goes from row to row, and stops at both ends without scrolling the page', () => {
    list({ id: 'a' }, { id: 'b' }, { id: 'c' })
    element('a').focus()

    for (const [key, to] of [
      ['ArrowDown', 'b'],
      ['ArrowDown', 'c'],
      ['ArrowDown', 'c'],
      ['ArrowUp', 'b'],
      ['Home', 'a'],
      ['ArrowUp', 'a'],
      ['End', 'c'],
    ] as const) {
      expect(press(key), key).toBe(false)
      expect(focused(), key).toBe(to)
    }
  })

  it('goes along a row with Right and Left, and keeps the column from row to row', () => {
    list({ id: 'a', box: true, buttons: ['leave'] }, { id: 'b', box: true }, { id: 'c', box: true })
    element('a-box').focus()

    press('ArrowRight')
    expect(focused()).toBe('a')
    press('ArrowRight')
    expect(focused()).toBe('a-leave')
    press('ArrowRight')
    expect(focused()).toBe('a-leave')
    // A row that has less: its last one.
    press('ArrowDown')
    expect(focused()).toBe('b')
    press('ArrowLeft')
    press('ArrowLeft')
    expect(focused()).toBe('b-box')
    press('ArrowDown')
    expect(focused()).toBe('c-box')
  })

  it('leaves out a box that cannot be changed', () => {
    list({ id: 'a', box: 'disabled' }, { id: 'b', box: 'disabled' })
    element('a').focus()

    press('ArrowLeft')
    expect(focused()).toBe('a')
    expect(stops()).toEqual(['a'])
  })

  it('opens the row with Enter on its box, which Space ticks', () => {
    list({ id: 'a', box: true }, { id: 'b', box: true })
    element('b-box').focus()

    expect(press(' ')).toBe(true)
    expect(opened).not.toHaveBeenCalled()
    expect(press('Enter')).toBe(false)
    expect(opened).toHaveBeenCalledExactlyOnceWith('b')
  })

  it.each([{ altKey: true }, { ctrlKey: true }, { metaKey: true }, { shiftKey: true }])(
    'leaves a key with %o to the browser',
    (modifier) => {
      list({ id: 'a' }, { id: 'b' })
      element('a').focus()

      expect(press('ArrowDown', modifier)).toBe(true)
      expect(focused()).toBe('a')
    },
  )
})

describe('the Tab key', () => {
  it('stops once in a list: at the first, and from then on where the person was', async () => {
    list({ id: 'a', buttons: ['leave'] }, { id: 'b', buttons: ['leave'] })
    expect(stops()).toEqual(['a'])

    element('b-leave').focus()
    expect(stops()).toEqual(['b-leave'])
    element('other').focus()
    rows.value = [...rows.value, { id: 'c' }]
    await nextTick()
    expect(stops()).toEqual(['b-leave'])

    rows.value = [{ id: 'c' }]
    await nextTick()
    expect(stops()).toEqual(['c'])
    expect(focused()).toBe('other')
  })

  it('stops at the page that is open', () => {
    list({ id: 'a' }, { id: 'b', open: true })
    expect(stops()).toEqual(['b'])
  })
})

describe('a row with the focus that goes away', () => {
  it('gives it to the row that took its place, in the same column', async () => {
    list({ id: 'a', box: true }, { id: 'b', box: true }, { id: 'c', box: true })
    element('b-box').focus()

    rows.value = rows.value.filter((row) => row.id !== 'b')
    await nextTick()
    expect(focused()).toBe('c-box')

    rows.value = rows.value.filter((row) => row.id !== 'c')
    await nextTick()
    expect(focused()).toBe('a-box')
  })

  it('gives it to what the list names when no row is left', async () => {
    list({ id: 'a' })
    element('a').focus()

    rows.value = []
    await nextTick()
    await nextTick()
    expect(focused()).toBe('heading')
  })

  it('takes no focus from somewhere else', async () => {
    list({ id: 'a' }, { id: 'b' })
    element('a').focus()
    element('other').focus()

    rows.value = [{ id: 'b' }]
    await nextTick()
    expect(focused()).toBe('other')

    element('other').blur()
    rows.value = []
    await nextTick()
    await nextTick()
    expect(document.activeElement).toBe(document.body)
  })
})

it('says where a control is, and goes to a place that a dialog was asked from', () => {
  list({ id: 'a', buttons: ['leave'] }, { id: 'b', buttons: ['leave'] })

  expect(placeIn(element('list'), element('b-leave'))).toEqual({ row: 1, column: 1 })
  expect(placeIn(element('list'), element('other'))).toBeNull()
  expect(focusPlace(element('list'), { row: 5, column: 1 })).toBe(true)
  expect(focused()).toBe('b-leave')
})
