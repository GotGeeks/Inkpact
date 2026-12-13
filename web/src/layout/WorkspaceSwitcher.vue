<script setup lang="ts">
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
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
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { isNavigationFailure, useRoute, useRouter } from 'vue-router'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useTreeStore } from '../stores/tree'
import type { WorkspaceSummary } from '../tree/types'

/**
 * The workspace that is open, at the top of the sidebar, and a menu to open another one or make a new one (run 2.1).
 * A page or a tag belongs to one workspace: one that is open goes, and the start page of the other workspace opens.
 */
const emit = defineEmits<{ navigate: [] }>()

const { t } = useI18n()
const message = useErrorMessage()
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

const creating = ref(false)
const name = ref('')
const busy = ref(false)
const error = ref<string | null>(null)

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
 * Leaves a page, a tag or the import first: an open page would otherwise follow itself back into its own workspace (a
 * page link does that on purpose, see the page view). False when the person chose to stay (an upload is running).
 */
async function leaveWhatBelongsToTheWorkspace(): Promise<boolean> {
  if (!showsSomethingOfTheWorkspace()) return true
  return !isNavigationFailure(await router.push({ name: 'home' }))
}

async function choose(id: unknown) {
  if (typeof id !== 'string' || id === tree.workspace?.id) return
  emit('navigate')
  if (await leaveWhatBelongsToTheWorkspace()) await tree.select(id)
}

function startCreating() {
  name.value = ''
  error.value = null
  creating.value = true
}

/** Makes the workspace, and only then leaves the screen: a refused name keeps the person where they were. */
async function create() {
  if (busy.value) return
  busy.value = true
  error.value = null
  let created: WorkspaceSummary
  try {
    created = await tree.createWorkspace(name.value)
  } catch (failure) {
    error.value = failure instanceof ApiError ? failure.code : 'unknown'
    return
  } finally {
    busy.value = false
  }
  creating.value = false
  emit('navigate')
  // Kept from opening by an upload that asked: the new workspace is in the list.
  if (await leaveWhatBelongsToTheWorkspace()) await tree.select(created.id)
}

const item =
  'flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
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
        <DropdownMenuItem :class="item" data-testid="workspace-new" @select="startCreating">
          <AppIcon name="plus" />
          {{ t('workspaces.new') }}
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>

  <DialogRoot v-model:open="creating">
    <DialogPortal>
      <DialogOverlay class="fixed inset-0 z-40 bg-surface-canvas/70" />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="workspace-new-dialog"
      >
        <DialogTitle class="text-headline-sm">{{ t('workspaces.newDialog.title') }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          t('workspaces.newDialog.description')
        }}</DialogDescription>
        <form class="flex flex-col gap-space-md" novalidate @submit.prevent="create">
          <TextField
            id="new-workspace-name"
            v-model="name"
            :label="t('workspaces.newDialog.name')"
            autocomplete="off"
            required
            :error="error ? message(error) : undefined"
          />
          <div class="flex justify-end gap-space-sm">
            <AppButton @click="creating = false">{{ t('workspaces.newDialog.cancel') }}</AppButton>
            <SubmitButton :busy="busy">{{ t('workspaces.newDialog.create') }}</SubmitButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
