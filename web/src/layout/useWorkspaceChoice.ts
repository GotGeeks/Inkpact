import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { isNavigationFailure, useRoute, useRouter } from 'vue-router'
import { useTreeStore } from '../stores/tree'
import type { WorkspaceSummary } from '../tree/types'

/**
 * What the sidebar's menu of workspaces and the phone's dialog share (run 2.1): the workspaces in groups, a role in words,
 * and opening another one. A page or a tag belongs to one workspace: one that is open goes, and the start page of the
 * other workspace opens.
 */
export function useWorkspaceChoice() {
  const { t } = useI18n()
  const tree = useTreeStore()
  const route = useRoute()
  const router = useRouter()

  /** The workspaces the person is in, and those they only have shares in, each with its own heading; empty groups are left out. */
  const groups = computed(() =>
    [
      { shared: false, choices: tree.workspaces.filter((choice) => !choice.shared) },
      { shared: true, choices: tree.workspaces.filter((choice) => choice.shared) },
    ].filter((group) => group.choices.length > 0),
  )

  // The keys written out, so the lint rule that finds unused translations can see them.
  function roleName(role: WorkspaceSummary['role']): string {
    switch (role) {
      case null:
        return t('workspaces.sharedRole')
      case 'owner':
        return t('workspaces.role.owner')
      case 'editor':
        return t('workspaces.role.editor')
      case 'viewer':
        return t('workspaces.role.viewer')
    }
  }

  /**
   * The routes that show something of one workspace: a page, a tag, and the import (its upload asks before it is left, and
   * a finished import belongs to the workspace it went into).
   */
  function showsSomethingOfTheWorkspace(): boolean {
    return route.name === 'page' || route.name === 'tag' || route.name === 'import'
  }

  /**
   * Opens a workspace. A page, a tag or the import is left first: an open page would otherwise follow itself back into its
   * own workspace (a page link does that on purpose, see the page view). Nothing opens when the person chose to stay (an
   * upload is running).
   */
  async function open(id: string): Promise<void> {
    if (
      showsSomethingOfTheWorkspace() &&
      isNavigationFailure(await router.push({ name: 'home' }))
    ) {
      return
    }
    await tree.select(id)
  }

  return { groups, roleName, open }
}
