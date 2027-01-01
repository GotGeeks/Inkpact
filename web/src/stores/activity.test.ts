import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it } from 'vitest'
import { effectScope, nextTick, ref } from 'vue'
import { useActivity, useActivityStore } from './activity'

beforeEach(() => setActivePinia(createPinia()))

describe('the work that goes on in this tab', () => {
  it('is there as long as one of several things is at work', async () => {
    const activity = useActivityStore()
    const upload = ref(false)
    const importing = ref(true)
    const scope = effectScope()
    scope.run(() => {
      useActivity(() => upload.value)
      useActivity(() => importing.value)
    })
    expect(activity.busy).toBe(true)

    upload.value = true
    await nextTick()
    importing.value = false
    await nextTick()
    expect(activity.busy).toBe(true)

    upload.value = false
    await nextTick()
    expect(activity.busy).toBe(false)
    scope.stop()
    expect(activity.running).toBe(0)
  })

  it('ends with the screen it is on', () => {
    const scope = effectScope()
    scope.run(() => useActivity(() => true))
    expect(useActivityStore().busy).toBe(true)

    scope.stop()

    expect(useActivityStore().busy).toBe(false)
  })
})
