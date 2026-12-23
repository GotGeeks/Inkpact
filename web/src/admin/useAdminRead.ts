import { onMounted, shallowRef, ref } from 'vue'
import { api, ApiError } from '../api'

export const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')

/** What a part of the administrator's page reads when it opens, and again on `load`: only the newest answer counts. */
export function useAdminRead<T>(path: string) {
  const data = shallowRef<T | null>(null)
  const error = ref<string | null>(null)
  let newest = 0

  async function load() {
    const mine = ++newest
    try {
      const answer = await api<T>('GET', path)
      if (mine !== newest) return
      data.value = answer
      error.value = null
    } catch (caught) {
      if (mine === newest) error.value = codeOf(caught)
    }
  }

  onMounted(load)
  return { data, error, load }
}
