import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { api } from '../api'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'

/** Leaving the app for the provider's page. An object, so that a test sees where it goes and stays where it is. */
export const browser = {
  goTo: (url: string) => window.location.assign(url),
}

/**
 * How long the buttons stay busy after the browser was sent to the provider. A page that is still here after this did not go:
 * the person chose to stay when the browser asked, pressed Stop, or closed the sheet an installed app opened. Nothing tells
 * the page about any of those. When the provider is only slow, a second click starts a flow of its own, which does no harm.
 */
export const STILL_HERE_MS = 5000

/** The codes the server puts in the address when a flow ended without what it was for. */
const CODES = [
  'oidc_unavailable',
  'oidc_cancelled',
  'oidc_expired',
  'oidc_failed',
  'oidc_not_linked',
  'oidc_in_use',
  'oidc_already_linked',
  'oidc_session_changed',
  'invite_not_open',
  'account_blocked',
]

/**
 * Signing in through the identity provider (run 2.8). Every flow starts with a POST that answers the provider's address, where
 * the browser then goes; the answer comes to the server, which sends the browser back to one of our pages, with how it ended
 * as `?oidc=` in the address.
 */
export function useOidc() {
  const { t } = useI18n()
  const message = useErrorMessage()
  const auth = useAuthStore()
  const route = useRoute()
  const router = useRouter()

  /** From the click until the browser is gone, or did not go. */
  const leaving = ref(false)
  let stillHere: ReturnType<typeof setTimeout> | undefined

  const name = computed(() => auth.oidc?.name || t('oidc.unnamed'))
  const label = computed(() =>
    auth.oidc?.name ? t('oidc.continueWith', { name: auth.oidc.name }) : t('oidc.continue'),
  )

  /** Goes to the provider; a refusal of our own server is thrown, for the page to show. */
  async function start(path: string, body: unknown) {
    leaving.value = true
    try {
      const { url } = await api<{ url: string }>('POST', path, body)
      browser.goTo(url)
      clearTimeout(stillHere)
      stillHere = setTimeout(() => (leaving.value = false), STILL_HERE_MS)
    } catch (caught) {
      leaving.value = false
      throw caught
    }
  }

  // Back from the provider with the browser's own button: the page can come back as it was left, its buttons still busy.
  const shownAgain = (event: PageTransitionEvent) => {
    if (event.persisted) leaving.value = false
  }
  onMounted(() => window.addEventListener('pageshow', shownAgain))
  onBeforeUnmount(() => {
    window.removeEventListener('pageshow', shownAgain)
    clearTimeout(stillHere)
  })

  /** How the flow that led here ended, once: it leaves the address, so that a reload does not say it again. */
  function takeCode(): string | null {
    const query = { ...route.query }
    const code = query.oidc
    if (typeof code !== 'string') return null
    delete query.oidc
    delete query.workspace
    void router.replace({ query, hash: route.hash })
    return code
  }

  /** Anyone can make an address, so a code that is not one of these says only that it did not work. */
  const messageFor = (code: string) => message(CODES.includes(code) ? code : 'oidc_failed')

  return { leaving, name, label, start, takeCode, messageFor }
}
