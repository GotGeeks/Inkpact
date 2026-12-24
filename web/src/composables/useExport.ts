import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import { useNotificationsStore } from '../stores/notifications'

/**
 * The zip of a workspace. It is a download the browser makes itself (with the session cookie; a GET needs no CSRF token), so
 * the app never sees its answer. The server is asked first whether it can be made, so that an ended session, a server that
 * cannot read pages right now or another export that is still being made (run 2.9c) is a message in the person's language and
 * not a failed download. The README inside is in the language shown here.
 */
export function useExport() {
  const { locale } = useI18n()
  const notifications = useNotificationsStore()

  return async function exportWorkspace(workspaceId: string) {
    try {
      await api('GET', `/api/workspaces/${workspaceId}/export/check`)
    } catch (error) {
      notifications.post({
        type: 'error',
        code: error instanceof ApiError ? error.code : 'unknown',
      })
      return
    }

    const link = document.createElement('a')
    link.href = `/api/workspaces/${workspaceId}/export?lang=${locale.value}`
    link.download = ''
    document.body.append(link)
    link.click()
    link.remove()
  }
}
