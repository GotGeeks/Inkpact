import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import { createAppI18n, type Locale } from '../i18n'
import PagePresence from './PagePresence.vue'
import type { Person } from './people'

let wrapper: VueWrapper | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

const person = (key: string, name: string | null, colour: Person['colour'] = 1): Person => ({
  key,
  kind: name === null ? 'guest' : 'person',
  name,
  colour,
})
const some = (count: number) =>
  Array.from({ length: count }, (_, i) =>
    person(`p${i}`, `Person ${i}`, ((i % 4) + 1) as Person['colour']),
  )

function show(people: Person[], options: { locale?: Locale; seenByGuest?: boolean } = {}) {
  wrapper = mount(PagePresence, {
    props: { people, seenByGuest: options.seenByGuest },
    attachTo: document.body,
    global: { plugins: [createAppI18n(options.locale ?? 'en')] },
  })
  return wrapper
}

/** What a screen reader calls the button: its content without what is hidden from it. */
const nameOfButton = (w: VueWrapper) =>
  w
    .findAll('button > span:not([aria-hidden])')
    .map((part) => part.text())
    .join(' ')

const list = () => document.querySelector('[data-testid="presence-list"]')

describe('PagePresence', () => {
  it('is not there when nobody else is', () => {
    expect(show([]).find('button').exists()).toBe(false)
  })

  it('shows initials, and says who is here in its name', () => {
    const w = show([person('m', 'Maria de Vries', 3), person('x', null)])
    const avatars = w.findAll('[data-testid="presence-avatar"]')
    expect(avatars.map((avatar) => avatar.text())).toEqual(['MV', 'G'])
    expect(avatars[0]!.classes()).toContain('bg-presence-cursor-3')
    expect(nameOfButton(w)).toBe('Also here: Maria de Vries, Guest')
  })

  it('tells a guest that someone is there, not who', () => {
    const w = show([person('a', null), { ...person('b', null), kind: 'person' }], {
      seenByGuest: true,
    })
    expect(nameOfButton(w)).toBe('Also here: Someone, Someone')
  })

  it.each([
    [1, 1, []],
    [2, 2, ['+1']],
    [3, 3, ['+2']],
    [4, 3, ['+3', '+1']],
    [9, 3, ['+8', '+6']],
  ])('for %i people draws %i circles and says how many more', (count, circles, more) => {
    const w = show(some(count))
    const avatars = w.findAll('[data-testid="presence-avatar"]')
    expect(avatars).toHaveLength(circles)
    // On a phone only the first one stays.
    expect(avatars.filter((avatar) => !avatar.classes().includes('max-md:hidden'))).toHaveLength(1)
    const numbers = w.findAll('button > span[aria-hidden]').slice(circles)
    expect(numbers.map((number) => number.text())).toEqual(more)
  })

  it('opens the list of everyone, closes on Escape and gives the focus back', async () => {
    const w = show(some(5))
    const button = w.get('button')
    button.element.focus()
    await button.trigger('click')
    await flushPromises()
    expect([...list()!.querySelectorAll('li')].map((item) => item.textContent)).toEqual(
      [0, 1, 2, 3, 4].map((i) => `P${i}Person ${i}`),
    )
    expect(list()!.getAttribute('role')).toBe('dialog')
    // Named by its button, whose label says who is here.
    expect(list()!.getAttribute('aria-labelledby')).toBe(button.attributes('id'))
    expect(list()!.textContent).toContain('Also on this page')

    list()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    await flushPromises()
    expect(list()).toBeNull()
    expect(document.activeElement).toBe(button.element)
  })

  it('is in Dutch for someone who chose Dutch', () => {
    const w = show([person('m', 'Maria'), person('x', null)], { locale: 'nl' })
    expect(nameOfButton(w)).toBe('Ook hier: Maria, Gast')
  })

  it('announces nothing when someone comes or goes', async () => {
    const w = show(some(1))
    await w.setProps({ people: some(3) })
    expect(document.querySelector('[aria-live], [role="status"], [role="alert"]')).toBeNull()
  })
})
