import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, nextTick, ref } from 'vue'
import { useBarAway } from './useBarAway'

class FakeViewport extends EventTarget {
  height = 800
  offsetTop = 0
  scale = 1
  change(height: number) {
    this.height = height
    this.dispatchEvent(new Event('resize'))
  }
}

let wrapper: VueWrapper | null = null
let viewport: FakeViewport
const stays = ref(false)

beforeEach(() => {
  stays.value = false
  viewport = new FakeViewport()
  vi.stubGlobal('visualViewport', viewport)
  Object.defineProperty(document.documentElement, 'clientHeight', {
    value: 800,
    configurable: true,
  })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
})

/** A page of 3000 pixels high in a window of 800, with a bar of 57 over its end. */
function setup(height = 3000) {
  let bar!: ReturnType<typeof useBarAway>
  wrapper = mount(
    defineComponent({
      setup() {
        bar = useBarAway(() => wrapper?.get('nav').element as HTMLElement | undefined, stays)
        return { onScroll: bar.onScroll }
      },
      template: '<main @scroll="onScroll"><p /></main><nav><button /></nav>',
    }),
    { attachTo: document.body },
  )
  const main = wrapper.get('main').element
  Object.defineProperty(main, 'clientHeight', { value: 800 })
  Object.defineProperty(main, 'scrollHeight', { value: height, configurable: true })
  Object.defineProperty(wrapper.get('nav').element, 'offsetHeight', { value: 57 })
  return {
    away: () => bar.away.value,
    show: bar.show,
    main,
    button: wrapper.get('button').element,
    scroll(...places: number[]) {
      for (const top of places) {
        main.scrollTop = top
        main.dispatchEvent(new Event('scroll'))
      }
    },
  }
}

describe('useBarAway', () => {
  it('slides the bar away on the way down, and back on the way up', () => {
    const { away, scroll } = setup()
    expect(away()).toBe(false)
    scroll(100)
    expect(away()).toBe(true)
    scroll(400)
    expect(away()).toBe(true)
    scroll(380)
    expect(away()).toBe(false)
    scroll(420)
    expect(away()).toBe(true)
  })

  it('counts small steps together, and does nothing for a finger that is not still', () => {
    const { away, scroll } = setup()
    scroll(100)
    scroll(97, 99, 96, 98)
    expect(away()).toBe(true)
    scroll(95, 93, 91)
    expect(away()).toBe(false)
    scroll(93, 95, 97)
    expect(away()).toBe(false)
    scroll(99, 101)
    expect(away()).toBe(true)
  })

  it('has the bar at the end, where the page has room for it, and keeps it on the way up from there', () => {
    const { away, scroll } = setup()
    scroll(1000, 2143)
    expect(away()).toBe(true)
    scroll(2144)
    expect(away()).toBe(false)
    scroll(2200)
    expect(away()).toBe(false)
    scroll(2100)
    expect(away()).toBe(false)
  })

  it('has the bar at the top, also when an iPhone springs back there', () => {
    const { away, scroll } = setup()
    scroll(100, 10)
    expect(away()).toBe(false)
    scroll(-40, -20, 0)
    expect(away()).toBe(false)
  })

  it('keeps the bar on a page that hardly scrolls', () => {
    const { away, scroll } = setup(850)
    scroll(25, 50)
    expect(away()).toBe(false)
  })

  it('keeps the bar while the keyboard is in it, and not after a tap on it', () => {
    const { away, scroll, button } = setup()
    const visible = vi.spyOn(button, 'matches').mockReturnValue(true)
    button.focus()
    scroll(100)
    expect(away()).toBe(false)
    expect(visible).toHaveBeenCalledWith(':focus-visible')

    visible.mockReturnValue(false)
    scroll(200)
    expect(away()).toBe(true)
  })

  it('brings the bar when it is asked to, and slides it away again further down', () => {
    const { away, scroll, show } = setup()
    scroll(100)
    show()
    expect(away()).toBe(false)
    scroll(103)
    expect(away()).toBe(false)
    scroll(200)
    expect(away()).toBe(true)
  })

  it('gives the room to the on-screen keyboard, and has the bar again after it', () => {
    const { away, scroll } = setup()
    viewport.change(500)
    expect(away()).toBe(true)
    // The text goes up as it is written.
    scroll(100, 200)
    viewport.change(800)
    expect(away()).toBe(false)
  })

  it('leaves the bar on the list of pages', async () => {
    const { away, scroll } = setup()
    scroll(100)
    stays.value = true
    await nextTick()
    expect(away()).toBe(false)
    viewport.change(500)
    expect(away()).toBe(false)
  })
})
