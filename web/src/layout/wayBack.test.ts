import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent } from 'vue'
import { createRouter, createWebHistory, type Router } from 'vue-router'
import { useWayBack } from './wayBack'

// Against the history of the test's browser, which goes back as a real one does.
let wrapper: VueWrapper | null = null
let router: Router
let way: ReturnType<typeof useWayBack>

/** The app starts at the address that is open: the first time, or again after a reload. */
async function start() {
  stop()
  const view = { render: () => null }
  router = createRouter({
    history: createWebHistory(),
    routes: [
      { path: '/', name: 'home', component: view },
      { path: '/p/:pageId', name: 'page', component: view },
      { path: '/todos', name: 'todos', component: view },
    ],
  })
  const Shell = defineComponent({
    setup() {
      way = useWayBack()
      return () => null
    },
  })
  // As vue-router does for an app that starts: the address that is open, in the place it has.
  await router.replace(router.options.history.location)
  wrapper = mount(Shell, { global: { plugins: [router] } })
}
function stop() {
  wrapper?.unmount()
  wrapper = null
  if (router) router.options.history.destroy()
}
afterEach(stop)

let first = 0
/** A new entry, of which the app knows nothing, as when its address is typed or a notification opens it. */
async function startAt(path: string) {
  window.history.pushState(null, '', path)
  await start()
  first = window.history.state.position
}

const open = (path: string) => router.push(path)
/** What is on the screen, and how many steps of the history are between it and where the app was opened. */
const here = () => [router.currentRoute.value.path, window.history.state.position - first]

/**
 * Takes a step through the history, and waits until it is there. Not for a fixed time: this browser takes a step in two turns, and
 * on a busy machine a timer of the test can come between them.
 */
async function lands(step: () => void, path: string, steps: number) {
  step()
  await vi.waitFor(() => expect(here()).toEqual([path, steps]))
}

describe('to the list', () => {
  it('goes back to where it was, past every page that was opened since', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/p/b')
    await open('/todos')
    expect(here()).toEqual(['/todos', 3])

    await lands(way.toList, '/', 0)
  })

  it('still knows the way after a reload', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/p/b')
    await start()
    expect(here()).toEqual(['/p/b', 2])

    await lands(way.toList, '/', 0)
  })

  it('puts the list in the place of a page that the app was opened at', async () => {
    await startAt('/p/a')

    await lands(way.toList, '/', 0)
  })

  it('knows the way again after going back and on to another page', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/p/b')
    await lands(() => window.history.back(), '/p/a', 1)
    await open('/p/c')

    await lands(way.toList, '/', 0)
  })

  it('does not take a page for the list when that page took its place', async () => {
    await startAt('/')
    await router.replace('/p/a')
    await open('/p/b')

    await lands(way.toList, '/', 1)
  })

  it('goes to the nearest one, when a link led to the list', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/')
    await open('/p/b')

    await lands(way.toList, '/', 2)
    // And from there, by way of the page, to the first one.
    await lands(way.back, '/p/a', 1)
    await lands(way.toList, '/', 0)
  })

  it('does nothing in the list', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/')

    way.toList()
    // Nothing to wait for: long enough for a step, if there were one.
    await new Promise((resolve) => setTimeout(resolve, 20))
    expect(here()).toEqual(['/', 2])
  })
})

describe('the arrow', () => {
  it('goes one step back', async () => {
    await startAt('/')
    await open('/p/a')
    await open('/p/b')

    await lands(way.back, '/p/a', 1)
    await lands(way.back, '/', 0)
  })

  it('goes to the list where there is nothing to go back to, and then leaves no step to the page', async () => {
    await startAt('/p/a')

    await lands(way.back, '/', 0)
  })
})
