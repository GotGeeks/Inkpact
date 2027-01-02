import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, type Ref } from 'vue'
import { useOnScreenKeyboard } from './useOnScreenKeyboard'

class FakeViewport extends EventTarget {
  height = 800
  offsetTop = 0
  scale = 1
}

let wrapper: VueWrapper | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
})

function setup(viewport: FakeViewport | undefined) {
  vi.stubGlobal('visualViewport', viewport)
  Object.defineProperty(document.documentElement, 'clientHeight', {
    value: 800,
    configurable: true,
  })
  let open!: Readonly<Ref<boolean>>
  wrapper = mount(
    defineComponent({
      setup() {
        open = useOnScreenKeyboard()
        return () => null
      },
    }),
  )
  return () => open.value
}

function change(viewport: FakeViewport, to: Partial<FakeViewport>) {
  Object.assign(viewport, to)
  viewport.dispatchEvent(new Event('resize'))
}

describe('useOnScreenKeyboard', () => {
  it('sees the keyboard open and close', () => {
    const viewport = new FakeViewport()
    const open = setup(viewport)
    expect(open()).toBe(false)

    change(viewport, { height: 500 })
    expect(open()).toBe(true)
    change(viewport, { height: 800 })
    expect(open()).toBe(false)
  })

  it('sees a keyboard that was open already', () => {
    expect(setup(Object.assign(new FakeViewport(), { height: 500 }))()).toBe(true)
  })

  it('sees it on an iPhone that moved the page up under it, where it covers nothing', () => {
    const viewport = new FakeViewport()
    const open = setup(viewport)
    change(viewport, { height: 500, offsetTop: 300 })
    expect(open()).toBe(true)
  })

  it('takes neither the bars of the browser for a keyboard, nor a page that is zoomed in', () => {
    const viewport = new FakeViewport()
    const open = setup(viewport)
    change(viewport, { height: 715 })
    expect(open()).toBe(false)
    change(viewport, { height: 860 })
    expect(open()).toBe(false)

    change(viewport, { height: 400, scale: 2 })
    expect(open()).toBe(false)
    // Zoomed in, and the keyboard opens as well.
    change(viewport, { height: 250, scale: 2 })
    expect(open()).toBe(true)
  })

  it('stops with the component, and is false in a browser without a visual viewport', () => {
    const viewport = new FakeViewport()
    const open = setup(viewport)
    wrapper!.unmount()
    change(viewport, { height: 500 })
    expect(open()).toBe(false)

    expect(setup(undefined)()).toBe(false)
  })
})
