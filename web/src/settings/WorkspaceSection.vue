<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useTreeStore } from '../stores/tree'
import DeleteWorkspace from './DeleteWorkspace.vue'
import ImportExport from './ImportExport.vue'
import WorkspaceInvites from './WorkspaceInvites.vue'
import WorkspaceMembers from './WorkspaceMembers.vue'

/**
 * The workspace that is open (run 2.1): its name, which its owner can change; its members, whom the owner manages and
 * anyone else can leave; for the owner the invites; the import and the export; and deleting it, for the owner (run 2.9c).
 */
const { t } = useI18n()
const message = useErrorMessage()
const tree = useTreeStore()

const isOwner = computed(() => tree.workspace?.role === 'owner')
const name = ref(tree.workspace?.name ?? '')
const saving = ref(false)
const error = ref<string | null>(null)
/** The name as it was last saved here. "Saved." shows while the field still holds it. */
const savedName = ref<string | null>(null)
const saved = computed(() => savedName.value !== null && name.value === savedName.value)

// The workspace can be read after this opened (the settings opened from their address), or be renamed elsewhere. The
// field follows unless the person is typing in it: it still holds what was there, or what was saved last.
let shown = name.value
watch(
  () => tree.workspace?.name,
  (current) => {
    if (saving.value || current === undefined) return
    if (name.value === shown || name.value === savedName.value) {
      name.value = current
      savedName.value = null
    }
    shown = current
  },
)

// The keys written out, so the lint rule that finds unused translations can see them.
const roleText = computed(() => {
  switch (tree.workspace?.role) {
    case 'editor':
      return t('settings.workspace.editor')
    case 'viewer':
      return t('settings.workspace.viewer')
    default:
      return ''
  }
})

async function save() {
  error.value = null
  savedName.value = null
  saving.value = true
  try {
    const renamed = await tree.renameWorkspace(name.value)
    if (renamed) {
      name.value = renamed.name
      savedName.value = renamed.name
      shown = renamed.name
    }
  } catch (failure) {
    error.value = message(failure instanceof ApiError ? failure.code : 'unknown')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section
    v-if="tree.workspace"
    aria-labelledby="workspace-settings"
    class="flex flex-col gap-space-md"
    data-testid="workspace-settings"
  >
    <h2 id="workspace-settings" class="text-headline-sm">{{ t('settings.workspace.title') }}</h2>

    <template v-if="isOwner">
      <form class="flex flex-col gap-space-md" novalidate @submit.prevent="save">
        <TextField
          id="workspace-name"
          v-model="name"
          autocomplete="off"
          :label="t('settings.workspace.name')"
          :hint="t('settings.workspace.nameHint')"
          :error="error ?? undefined"
          required
        />
        <div class="flex flex-wrap items-center gap-space-md">
          <SubmitButton :busy="saving">
            {{ saving ? t('settings.saving') : t('settings.save') }}
          </SubmitButton>
          <p v-if="saved" role="status" class="text-body-sm">{{ t('settings.saved') }}</p>
        </div>
      </form>
    </template>

    <template v-else>
      <p class="text-body-lg" data-testid="workspace-settings-name">{{ tree.workspace.name }}</p>
      <p class="text-body-sm text-on-surface-variant">{{ roleText }}</p>
    </template>

    <WorkspaceMembers
      :key="`members-${tree.workspace.id}`"
      :workspace-id="tree.workspace.id"
      :workspace-name="tree.workspace.name"
      :is-owner="isOwner"
    />

    <WorkspaceInvites
      v-if="isOwner"
      :key="`invites-${tree.workspace.id}`"
      :workspace-id="tree.workspace.id"
    />

    <ImportExport :workspace-id="tree.workspace.id" />

    <DeleteWorkspace
      v-if="isOwner"
      :key="`delete-${tree.workspace.id}`"
      :workspace-id="tree.workspace.id"
      :workspace-name="tree.workspace.name"
    />
  </section>
</template>
