<script setup lang="ts">
import {
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from 'reka-ui'
import { ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import AppMenu from '../components/AppMenu.vue'
import AppMenuItem from '../components/AppMenuItem.vue'
import { menuItem, menuLabel, menuSeparator } from '../components/menu'
import { useTreeStore } from '../stores/tree'
import NewWorkspaceDialog from './NewWorkspaceDialog.vue'
import { useWorkspaceChoice } from './useWorkspaceChoice'

/**
 * The workspace that is open, at the top of the sidebar, and a menu to open another one or make a new one (run 2.1). On
 * a phone it is in the account menu, and opens WorkspacePicker, a dialog.
 */
const { t } = useI18n()
const tree = useTreeStore()
const { groups, roleName, open } = useWorkspaceChoice()

const creating = ref(false)
const button = useTemplateRef<HTMLButtonElement>('button')
/** The dialog was opened from the menu, which is gone: the focus goes to the button of that menu. */
function onDialogClosed(event: Event) {
  event.preventDefault()
  button.value?.focus()
}

async function choose(id: unknown) {
  if (typeof id !== 'string' || id === tree.workspace?.id) return
  await open(id)
}
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        ref="button"
        type="button"
        class="flex min-h-11 w-full items-center gap-space-sm rounded px-space-md text-start hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
        data-testid="workspace-switcher"
      >
        <!-- The name is what the button shows, after this: "Workspace Household Owner". -->
        <span class="sr-only">{{ t('workspaces.label') }}</span>
        <span class="flex min-w-0 flex-1 flex-col">
          <span class="truncate text-headline-sm" data-testid="workspace-name">{{
            tree.workspace?.name
          }}</span>
          <span v-if="tree.workspace" class="text-label-xs text-on-surface-variant">{{
            roleName(tree.workspace.role)
          }}</span>
        </span>
        <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
      </button>
    </DropdownMenuTrigger>
    <AppMenu class="min-w-64">
      <DropdownMenuLabel :class="menuLabel">{{ t('workspaces.heading') }}</DropdownMenuLabel>
      <DropdownMenuRadioGroup :model-value="tree.workspace?.id" @update:model-value="choose">
        <!-- The workspaces the person is in, then, under a heading, those where they only have shares (run 2.3). -->
        <template v-for="group in groups" :key="String(group.shared)">
          <DropdownMenuLabel
            v-if="group.shared"
            class="px-space-md pt-space-sm pb-space-xs text-label-xs text-on-surface-variant"
            data-testid="workspace-shared-heading"
            >{{ t('workspaces.sharedHeading') }}</DropdownMenuLabel
          >
          <DropdownMenuRadioItem
            v-for="choice in group.choices"
            :key="choice.id"
            :value="choice.id"
            :class="menuItem"
            data-testid="workspace-choice"
          >
            <span class="flex min-w-0 flex-1 flex-col">
              <span class="truncate">{{ choice.name }}</span>
              <span class="text-label-xs text-on-surface-variant">{{ roleName(choice.role) }}</span>
            </span>
            <AppIcon
              v-if="choice.id === tree.workspace?.id"
              name="check"
              class="shrink-0 text-primary"
            />
          </DropdownMenuRadioItem>
        </template>
      </DropdownMenuRadioGroup>
      <DropdownMenuSeparator :class="menuSeparator" />
      <AppMenuItem icon="plus" data-testid="workspace-new" @select="creating = true">
        {{ t('workspaces.new') }}
      </AppMenuItem>
    </AppMenu>
  </DropdownMenuRoot>

  <NewWorkspaceDialog v-model:open="creating" @created="open($event.id)" @closed="onDialogClosed" />
</template>
