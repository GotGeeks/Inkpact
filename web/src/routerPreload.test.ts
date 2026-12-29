import { createPinia, setActivePinia } from 'pinia'
import { afterEach, expect, it, vi } from 'vitest'
import { createMemoryHistory } from 'vue-router'
import { createAppRouter } from './router'
import { jsonResponse, signedIn, stubApi } from './testing/helpers'

// A file of its own: a view is only loaded once, so another test that opens a page would have loaded these already.
const loaded = vi.hoisted(() => [] as string[])
vi.mock('./layout/AppShell.vue', () => {
  loaded.push('shell')
  return { default: { template: '<div />' } }
})
vi.mock('./pages/PageView.vue', () => {
  loaded.push('page')
  return { default: { template: '<div />' } }
})
vi.mock('./editor/PageEditor.vue', () => {
  loaded.push('editor')
  return { default: { template: '<div />' } }
})

afterEach(() => vi.unstubAllGlobals())

it('loads the views and the editor of a page while the server is still asked who is signed in', async () => {
  let answer!: (response: Response) => void
  stubApi([
    {
      method: 'GET',
      path: '/api/auth/state',
      respond: () => new Promise((resolve) => (answer = resolve)),
    },
  ])
  setActivePinia(createPinia())
  const router = createAppRouter(createMemoryHistory())

  const opening = router.push('/p/some-page')

  await vi.waitFor(() => expect(loaded).toContain('editor'))
  expect(loaded).toContain('shell')
  // The editor is the largest part: it does not compete with the view that comes before it.
  expect(loaded.indexOf('page')).toBeLessThan(loaded.indexOf('editor'))
  expect(router.currentRoute.value.name).toBeUndefined()

  answer(jsonResponse(200, signedIn))
  await opening
  expect(router.currentRoute.value.name).toBe('page')
})
