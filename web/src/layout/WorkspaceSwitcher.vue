<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from 'reka-ui'
import { ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'
import NewWorkspaceDialog from './NewWorkspaceDialog.vue'
import { useWorkspaceChoice } from './useWorkspaceChoice'

/**
 * The workspace that is open, at the top of the sidebar, and a menu to open another one or make a new one (run 2.1). The
 * phone's menu has WorkspacePicker, a dialog.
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

const item =
  'flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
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
    <DropdownMenuPortal>
      <DropdownMenuContent
        side="bottom"
        align="start"
        :side-offset="4"
        class="z-50 max-h-[70dvh] min-w-64 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
      >
        <DropdownMenuLabel class="px-space-md py-space-xs text-label-xs text-on-surface-variant">{{
          t('workspaces.heading')
        }}</DropdownMenuLabel>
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
              :class="item"
              data-testid="workspace-choice"
            >
              <span class="flex min-w-0 flex-1 flex-col">
                <span class="truncate">{{ choice.name }}</span>
                <span class="text-label-xs text-on-surface-variant">{{
                  roleName(choice.role)
                }}</span>
              </span>
              <AppIcon
                v-if="choice.id === tree.workspace?.id"
                name="check"
                class="shrink-0 text-primary"
              />
            </DropdownMenuRadioItem>
          </template>
        </DropdownMenuRadioGroup>
        <DropdownMenuSeparator class="my-space-xs h-px bg-border-subtle" />
        <DropdownMenuItem :class="item" data-testid="workspace-new" @select="creating = true">
          <AppIcon name="plus" />
          {{ t('workspaces.new') }}
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>

  <NewWorkspaceDialog v-model:open="creating" @created="open($event.id)" @closed="onDialogClosed" />
</template>
