import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent } from 'vue'
import { jsonResponse } from '../testing/helpers'
import { useAdminRead } from './useAdminRead'

afterEach(() => vi.unstubAllGlobals())

describe('useAdminRead', () => {
  it('keeps the newest answer, or failure, when an older one comes later', async () => {
    const waiting: { resolve: (response: Response) => void; reject: (error: Error) => void }[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(() => new Promise((resolve, reject) => waiting.push({ resolve, reject }))),
    )
    let read!: ReturnType<typeof useAdminRead<string>>
    mount(
      defineComponent({
        setup() {
          read = useAdminRead<string>('/api/admin/people')
          return () => null
        },
      }),
    )
    void read.load()
    void read.load()

    waiting[2]!.resolve(jsonResponse(200, 'newest'))
    await flushPromises()
    waiting[0]!.resolve(jsonResponse(200, 'oldest'))
    waiting[1]!.reject(new TypeError('Failed'))
    await flushPromises()

    expect(read.data.value).toBe('newest')
    expect(read.error.value).toBeNull()
  })
})
