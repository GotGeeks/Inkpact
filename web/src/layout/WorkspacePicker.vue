<script setup lang="ts">
import {
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogPortal,
  DialogRoot,
  DialogTitle,
  DialogTrigger,
} from 'reka-ui'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import { vRowKeys } from '../components/rowKeys'
import { useTreeStore } from '../stores/tree'
import type { WorkspaceSummary } from '../tree/types'
import NewWorkspaceDialog from './NewWorkspaceDialog.vue'
import { useWorkspaceChoice } from './useWorkspaceChoice'

/**
 * The workspace that is open, as a small button in the bar of the phone's menu, and a dialog to open another one or make a
 * new one. The sidebar of a wide screen has WorkspaceSwitcher, a menu.
 */
const emit = defineEmits<{ navigate: [] }>()

const { t } = useI18n()
const tree = useTreeStore()
const { groups, roleName, open: openWorkspace } = useWorkspaceChoice()

const choosing = ref(false)
const creating = ref(false)

async function choose(id: string) {
  choosing.value = false
  // The open one again: only the dialog closes.
  if (id === tree.workspace?.id) return
  emit('navigate')
  await openWorkspace(id)
}

async function created(workspace: WorkspaceSummary) {
  choosing.value = false
  emit('navigate')
  await openWorkspace(workspace.id)
}

const item =
  'flex min-h-12 w-full items-center gap-space-sm rounded px-space-md text-start text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary'
</script>

<template>
  <DialogRoot v-model:open="choosing">
    <DialogTrigger as-child>
      <button
        type="button"
        class="flex min-h-11 max-w-full min-w-0 items-center gap-space-xs rounded border border-border-subtle px-space-md text-label-md text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
        data-testid="workspace-switcher"
      >
        <!-- Its name is what it shows, between a word that says what it is and the role: "Workspace Household Owner". -->
        <span class="sr-only">{{ t('workspaces.label') }}</span>
        <span class="truncate" data-testid="workspace-name">{{ tree.workspace?.name }}</span>
        <span v-if="tree.workspace" class="sr-only">{{ roleName(tree.workspace.role) }}</span>
        <AppIcon name="chevron" class="rotate-90" />
      </button>
    </DialogTrigger>
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex max-h-[85dvh] w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="workspace-dialog"
      >
        <DialogTitle class="text-headline-sm">{{ t('workspaces.heading') }}</DialogTitle>
        <DialogDescription class="sr-only">{{ t('workspaces.choose') }}</DialogDescription>
        <!-- `relative` keeps the texts for screen readers inside the part that scrolls. -->
        <div v-row-keys class="relative flex min-h-0 flex-col gap-space-sm overflow-y-auto">
          <template v-for="group in groups" :key="String(group.shared)">
            <h3
              v-if="group.shared"
              id="workspaces-shared"
              class="px-space-md pt-space-sm text-label-xs text-on-surface-variant"
              data-testid="workspace-shared-heading"
            >
              {{ t('workspaces.sharedHeading') }}
            </h3>
            <ul :aria-labelledby="group.shared ? 'workspaces-shared' : undefined">
              <li v-for="choice in group.choices" :key="choice.id">
                <button
                  type="button"
                  :aria-current="choice.id === tree.workspace?.id ? 'true' : undefined"
                  :class="item"
                  data-testid="workspace-choice"
                  @click="choose(choice.id)"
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
                    class="size-5 text-primary"
                  />
                </button>
              </li>
            </ul>
          </template>
        </div>
        <div class="flex flex-wrap justify-end gap-space-sm">
          <AppButton data-testid="workspace-new" @click="creating = true">
            <AppIcon name="plus" />
            {{ t('workspaces.new') }}
          </AppButton>
          <DialogClose as-child>
            <AppButton>{{ t('workspaces.close') }}</AppButton>
          </DialogClose>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>

  <NewWorkspaceDialog v-model:open="creating" @created="created" />
</template>
