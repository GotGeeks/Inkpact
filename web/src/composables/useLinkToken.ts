import { ref, watch, type Ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { tokenOf } from '../sharing/guest'

/**
 * The token of a link from a mail (run 2.10), which stands after the `#`. It is taken out of the address bar at once, so it is in no
 * history entry, bookmark or screenshot of the address. Another link that is opened in the same tab replaces it.
 */
export function useLinkToken(): Ref<string | null> {
  const route = useRoute()
  const router = useRouter()
  const token = ref<string | null>(null)
  watch(
    () => route.hash,
    (hash) => {
      if (!hash) return
      token.value = tokenOf(hash)
      void router.replace({ path: route.path })
    },
    { immediate: true },
  )
  return token
}
