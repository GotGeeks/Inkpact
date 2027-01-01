import { computed, watchEffect } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { useCurrentPageStore } from '../stores/currentPage'
import { useMediaQuery } from './useMediaQuery'

/**
 * The tab's title names the screen, or the page that is open ("Meeting notes – Inkpact"): it is what a screen reader says
 * when the tab is reached and what the browser's history shows (WCAG 2.4.2). It follows the language and renames.
 */
export function useDocumentTitle() {
  const { t } = useI18n()
  const route = useRoute()
  const current = useCurrentPageStore()
  const wide = useMediaQuery('(min-width: 48rem)', true)

  const screen = computed<string | null>(() => {
    switch (route.name) {
      case 'page': {
        // The page as the view fetched it (also one in the trash); until then it is not known.
        if (current.id !== String(route.params.pageId)) return null
        if (current.deleted) return t('page.deleted.title')
        return current.missing ? t('page.notFound') : current.title || t('tree.untitled')
      }
      case 'link':
        return t('guest.openTitle')
      case 'linkPage':
        // A share link's page as the guest view read it, or the link that no longer works.
        if (current.id === null) return null
        return current.missing ? t('guest.endedTitle') : current.title || t('tree.untitled')
      case 'trash':
        return t('trash.title')
      case 'settingsAccount':
        return t('settings.account.title')
      case 'settingsDisplay':
        return t('settings.display.title')
      case 'settingsReminders':
        return t('settings.tabs.reminders')
      case 'settingsWorkspace':
        return t('settings.workspace.title')
      case 'settingsHistory':
        return t('settings.history.title')
      case 'settingsAbout':
        return t('settings.about.title')
      case 'adminPeople':
        return t('admin.people.title')
      case 'adminStorage':
        return t('admin.storage.title')
      case 'adminBackups':
        return t('admin.backups.title')
      case 'adminLog':
        return t('admin.log.title')
      case 'import':
        return t('import.title')
      case 'login':
        return t('login.title')
      case 'setup':
        return t('setup.title')
      case 'home':
        // A narrow screen has the list of pages there.
        return wide.value ? t('start.title') : t('tree.label')
      default:
        return null
    }
  })

  watchEffect(() => {
    document.title = screen.value
      ? t('a11y.documentTitle', { screen: screen.value, app: t('app.name') })
      : t('app.name')
  })
}
