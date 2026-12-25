import { ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { tokenOf } from '../sharing/guest'

/** Where the key waits: in this tab only, and gone when it closes. */
const STORED = 'inkpact.invite'

/** A browser can refuse the storage. The key is then only in the page's memory, and the person opens the link again. */
function stored<T>(action: (storage: Storage) => T): T | null {
  try {
    return action(window.sessionStorage)
  } catch {
    return null
  }
}

/**
 * The key of an invite, which stands after the `#` of its link (run 2.10a) and is in no address that is sent to the server. It is
 * taken out of the address bar at once, and waits in this tab: someone who has an account signs in first, and someone new can go to
 * the identity provider, which leaves the app altogether. Another link that is opened in the same tab replaces it.
 */
export function useInviteToken() {
  const route = useRoute()
  const router = useRouter()
  const token = ref<string | null>(stored((storage) => tokenOf(storage.getItem(STORED) ?? '')))
  /** The link had something after the `#` that is no key: it was cut off, for example. */
  const broken = ref(false)
  /** Goes up with every link that is opened in this tab, the same one again too: the browser does not load the page for it. */
  const opened = ref(0)

  watch(
    () => route.hash,
    (hash) => {
      if (!hash) return
      const given = tokenOf(hash)
      token.value = given
      broken.value = !given
      if (given) stored((storage) => storage.setItem(STORED, given))
      else forget()
      opened.value += 1
      void router.replace({ path: route.path, query: route.query })
    },
    { immediate: true },
  )

  /** The invite was taken, or has ended: nothing needs its key after this page. */
  function forget() {
    stored((storage) => storage.removeItem(STORED))
  }

  return { token, broken, opened, forget }
}
