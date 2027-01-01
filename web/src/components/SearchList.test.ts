import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import SearchList from './SearchList.vue'

const fruits = ['Apple', 'Banana', 'Cherry'].map((id) => ({ id }))

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
})

/** The list as a dialog uses it: it gets the options that match what is typed. */
function setup(props: { chosen?: ReadonlySet<string>; startAtFirst?: boolean } = {}) {
  const query = ref('')
  const chose: string[] = []
  let done = 0
  wrapper = mount(
    defineComponent({
      setup: () => () =>
        h(
          SearchList<{ id: string }>,
          {
            query: query.value,
            'onUpdate:query': (text: string) => (query.value = text),
            options: fruits.filter(({ id }) => id.toLowerCase().includes(query.value)),
            label: 'Fruit to find',
            listLabel: 'Fruits',
            empty: 'No fruit',
            status: '',
            onChoose: ({ id }: { id: string }) => chose.push(id),
            onDone: () => done++,
            ...props,
          },
          { default: ({ option }: { option: { id: string } }) => option.id },
        ),
    }),
  )
  const field = wrapper.get('input')
  const press = async (key: string) => {
    await field.trigger('keydown', { key })
    await flushPromises()
  }
  /** The option that the field says the arrow keys are on. */
  const active = () => {
    const id = field.attributes('aria-activedescendant')
    return id === undefined ? null : wrapper!.get(`[id="${id}"]`).text()
  }
  return { field, press, active, chose, done: () => done }
}

describe('SearchList', () => {
  it('is a combobox with a name, which controls a list with a name', () => {
    const { field } = setup()

    expect(field.attributes()).toMatchObject({
      role: 'combobox',
      'aria-label': 'Fruit to find',
      'aria-expanded': 'true',
    })
    const list = wrapper!.get(`[id="${field.attributes('aria-controls')}"]`)
    expect(list.attributes()).toMatchObject({ role: 'listbox', 'aria-label': 'Fruits' })
    expect(list.attributes('aria-multiselectable')).toBeUndefined()
  })

  it('goes round with the arrow keys, and takes the option they are on with Enter', async () => {
    const { press, active, chose } = setup()
    expect(active()).toBe('Apple')

    await press('ArrowUp')
    expect(active()).toBe('Cherry')
    await press('ArrowDown')
    await press('ArrowDown')
    expect(active()).toBe('Banana')
    await press('Enter')

    expect(chose).toEqual(['Banana'])
  })

  it('starts at the first option again for another text', async () => {
    const { field, press, active } = setup()
    await press('ArrowDown')
    await press('ArrowDown')
    expect(active()).toBe('Cherry')

    await field.setValue('an')
    await field.setValue('')

    expect(active()).toBe('Apple')
  })

  it('starts on no option when asked, where Enter says that the person is done', async () => {
    const { press, active, chose, done } = setup({ startAtFirst: false })
    expect(active()).toBeNull()

    await press('Enter')
    expect(done()).toBe(1)
    expect(chose).toEqual([])

    await press('ArrowUp')
    expect(active()).toBe('Cherry')
  })

  it('has check marks when more than one can be chosen, apart from where the arrow keys are', () => {
    const { active } = setup({ chosen: new Set(['Cherry']) })

    const options = wrapper!.findAll('[role="option"]')
    expect(options.map((option) => option.attributes('aria-selected'))).toEqual([
      'false',
      'false',
      'true',
    ])
    expect(options.map((option) => option.find('svg').exists())).toEqual([false, false, true])
    expect(active()).toBe('Apple')
    expect(wrapper!.get('[role="listbox"]').attributes('aria-multiselectable')).toBe('true')
  })

  it('follows the mouse when that moves, and not the list that moves under it', async () => {
    const { active } = setup()
    const [, banana, cherry] = wrapper!.findAll('[role="option"]')

    await banana!.trigger('pointermove', { pointerType: 'mouse', movementX: 0, movementY: 0 })
    expect(active()).toBe('Apple')
    await cherry!.trigger('pointermove', { pointerType: 'touch', movementX: 2 })
    expect(active()).toBe('Apple')
    await banana!.trigger('pointermove', { pointerType: 'mouse', movementX: 2 })
    expect(active()).toBe('Banana')
  })

  it('says so when there is nothing to choose, and Enter takes nothing', async () => {
    const { field, press, chose } = setup()
    await field.setValue('zzz')

    expect(wrapper!.get('[data-testid="search-list-empty"]').text()).toBe('No fruit')
    expect(field.attributes('aria-expanded')).toBe('false')
    await press('Enter')
    expect(chose).toEqual([])
  })
})
