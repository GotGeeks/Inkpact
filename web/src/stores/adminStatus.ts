import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import type { ServerStatus } from '../admin/types'
import { api, ApiError } from '../api'
import { useAuthStore } from './auth'

/**
 * How the server is doing (run 2.9), for the administrator only: the account menu asks it once per person who signs in, for its
 * dot, and the administrator's page asks again (`load(true)`) whenever it opens.
 */
export const useAdminStatusStore = defineStore('adminStatus', () => {
  const auth = useAuthStore()
  /** The newest answer, and whose it is: nobody sees what was answered to someone else. */
  const answer = shallowRef<{ userId: string; status: ServerStatus } | null>(null)
  const error = ref<string | null>(null)
  let newest = 0
  let pending: { userId: string; promise: Promise<void> } | null = null

  const info = computed(() =>
    auth.user?.isAdmin && answer.value?.userId === auth.user.id ? answer.value.status : null,
  )
  const needsAttention = computed(() => (info.value?.attention.length ?? 0) > 0)

  async function read(userId: string) {
    const mine = ++newest
    try {
      const status = await api<ServerStatus>('GET', '/api/admin/status')
      if (mine !== newest) return
      answer.value = { userId, status }
      error.value = null
    } catch (caught) {
      if (mine === newest) error.value = caught instanceof ApiError ? caught.code : 'unknown'
    }
  }

  async function load(again = false) {
    const user = auth.user
    if (!user?.isAdmin) return
    if (!again) {
      if (info.value) return
      if (pending?.userId === user.id) return pending.promise
    }
    const promise = read(user.id).finally(() => {
      if (pending?.promise === promise) pending = null
    })
    pending = { userId: user.id, promise }
    return promise
  }

  return { info, error, needsAttention, load }
})
