<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import AppDialog from '../components/AppDialog.vue'
import AppIcon from '../components/AppIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useTreeStore } from '../stores/tree'
import type { WorkspaceSummary } from '../tree/types'
import NewWorkspaceDialog from './NewWorkspaceDialog.vue'
import { useWorkspaceChoice } from './useWorkspaceChoice'

/**
 * The dialog of a phone to open another workspace or make a new one, from the account menu. The sidebar of a wide screen has
 * WorkspaceSwitcher, a menu.
 */
const choosing = defineModel<boolean>('open', { required: true })
/** It is gone from the screen: the focus needs a place, as the menu it came from is gone too. */
const emit = defineEmits<{ closed: [] }>()

const { t } = useI18n()
const tree = useTreeStore()
const { groups, roleName, open: openWorkspace } = useWorkspaceChoice()

const creating = ref(false)

async function choose(id: string) {
  choosing.value = false
  // The open one again: only the dialog closes.
  if (id === tree.workspace?.id) return
  await openWorkspace(id)
}

async function created(workspace: WorkspaceSummary) {
  choosing.value = false
  await openWorkspace(workspace.id)
}

const item =
  'flex min-h-12 w-full items-center gap-space-sm rounded px-space-md text-start text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary'
</script>

<template>
  <AppDialog
    :open="choosing"
    :title="t('workspaces.heading')"
    :description="t('workspaces.choose')"
    description-hidden
    dismiss="close"
    data-testid="workspace-dialog"
    @close="choosing = false"
    @closed.prevent="emit('closed')"
  >
    <div v-row-keys class="flex flex-col gap-space-sm">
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
    <template #extra>
      <AppButton data-testid="workspace-new" @click="creating = true">
        <AppIcon name="plus" />
        {{ t('workspaces.new') }}
      </AppButton>
    </template>
  </AppDialog>

  <NewWorkspaceDialog v-model:open="creating" @created="created" />
</template>
