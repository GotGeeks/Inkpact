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
 * What leaves this device once nobody is signed in: the pages the server has, and the reminders (run 2.6). Best effort, as
 * the person is already signed out.
 */
function useClearDevice() {
  const offline = useOfflineStore()

  return async function clearDevice(userId: string | undefined) {
    if (userId) {
      await offline
        .forgetAccount(userId)
        .catch((caught: unknown) => console.error('Cached pages could not be removed', caught))
    }
    await forgetDevice(browserEnvironment()).catch((caught: unknown) =>
      console.error('Reminders could not be turned off on this device', caught),
    )
  }
}

/**
 * Signing this device out (the account menu, and the invite page for someone signed in as another account). Edits that
 * are not stored safely yet keep the person signed in. Once signed out, this device is cleared.
 */
export function useSignOut() {
  const auth = useAuthStore()
  const sync = useSyncStore()
  const clearDevice = useClearDevice()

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
    await clearDevice(userId)
    return { signedOut: true, error }
  }
}

/**
 * Deletes the person's account (run 2.9c), and clears this device as signing out does. A refusal is thrown for the form. Edits
 * that the server does not have yet hold it back, also those that this device keeps: nobody could send them afterwards.
 */
export function useDeleteAccount() {
  const auth = useAuthStore()
  const sync = useSyncStore()
  const clearDevice = useClearDevice()

  return async function deleteAccount(password: string) {
    if (sync.unsent || sync.unsafeToLeave || sync.lostEdits.length > 0)
      throw new ApiError(409, 'unsent_edits')
    const userId = auth.user?.id
    await auth.deleteAccount(password)
    await clearDevice(userId)
  }
}
