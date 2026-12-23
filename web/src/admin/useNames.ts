import { useI18n } from 'vue-i18n'
import type { PageRef, WorkspaceRef } from './types'

/**
 * What the administrator's page calls a workspace or a page. The server leaves out the name of one they cannot see in the app
 * (run 2.9, decision 2), and gives nothing for one that is gone.
 */
export function useNames() {
  const { t } = useI18n()

  function workspaceName(workspace: WorkspaceRef | null): string {
    if (!workspace) return t('admin.names.workspaceGone')
    return workspace.name ?? t('admin.names.workspaceOf', { name: workspace.owner.displayName })
  }

  function pageName(page: PageRef | null, workspace: WorkspaceRef | null): string {
    if (!page) return t('admin.names.pageGone')
    return page.title === null
      ? t('admin.names.pageIn', { workspace: workspaceName(workspace) })
      : t('admin.names.page', {
          title: page.title || t('tree.untitled'),
          workspace: workspaceName(workspace),
        })
  }

  return { workspaceName, pageName }
}
