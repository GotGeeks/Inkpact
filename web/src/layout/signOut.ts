import { ApiError } from '../api'
import { browserEnvironment, forgetDevice } from '../push/devicePush'
import { useAuthStore } from '../stores/auth'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'

export interface SignOutResult {
  /** Whether nobody is signed in now. */
  signedOut: boolean
  /** What went wrong, as an error code, also when the person ended up signed out anyway. */
  error: string | null
}

/**
 * Signing this device out (the account menu, and the invite page for someone signed in as another account). Edits that
 * are not stored safely yet keep the person signed in. Once signed out, the pages the server has leave this device too,
 * and so do its reminders (run 2.6).
 */
export function useSignOut() {
  const auth = useAuthStore()
  const sync = useSyncStore()
  const offline = useOfflineStore()

  return async function signOut(everywhere = false): Promise<SignOutResult> {
    if (sync.unsafeToLeave) return { signedOut: false, error: 'offline_storage_pending' }
    const userId = auth.user?.id
    let error: string | null = null
    try {
      if (everywhere) await auth.logoutEverywhere()
      else await auth.logout()
    } catch (caught) {
      error = caught instanceof ApiError ? caught.code : 'unknown'
      if (auth.user) return { signedOut: false, error }
    }
    // Best effort, as the person is already signed out.
    if (userId) {
      await offline
        .forgetAccount(userId)
        .catch((caught: unknown) => console.error('Cached pages could not be removed', caught))
    }
    await forgetDevice(browserEnvironment()).catch((caught: unknown) =>
      console.error('Reminders could not be turned off on this device', caught),
    )
    return { signedOut: true, error }
  }
}
