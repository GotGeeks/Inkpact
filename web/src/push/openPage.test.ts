import { describe, expect, it, vi } from 'vitest'
import { followNotificationClicks } from './openPage'

const pageId = '0190a4c2-7b1e-7c3d-9e4f-5a6b7c8d9e0f'

function listen() {
  let listener: ((event: Event) => void) | null = null
  const container = {
    addEventListener: vi.fn((type: string, handler: (event: Event) => void) => {
      if (type === 'message') listener = handler
    }),
  }
  const router = { push: vi.fn().mockResolvedValue(undefined) }
  followNotificationClicks(container as unknown as ServiceWorkerContainer, router)
  const receive = (data: unknown) => listener!(new MessageEvent('message', { data }))
  return { router, receive }
}

describe('followNotificationClicks', () => {
  it('opens the page the worker names', () => {
    const { router, receive } = listen()
    receive({ type: 'open-page', pageId })
    expect(router.push).toHaveBeenCalledWith({ name: 'page', params: { pageId } })
  })

  it('ignores any other message, and a page id that is not one', () => {
    const { router, receive } = listen()
    receive({ type: 'close-other-tabs' })
    receive({ type: 'open-page', pageId: '../settings' })
    receive({ type: 'open-page' })
    receive('open-page')
    receive(null)
    expect(router.push).not.toHaveBeenCalled()
  })
})
