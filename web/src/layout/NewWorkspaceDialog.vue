<script setup lang="ts">
import { DialogContent, DialogDescription, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui'
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useTreeStore } from '../stores/tree'
import type { WorkspaceSummary } from '../tree/types'

/** Asks the name of a new workspace and makes it (run 2.1). A refused name keeps the person where they were. */
const open = defineModel<boolean>('open', { required: true })
/** `closed`: the dialog is gone from the screen. Prevent it to give the focus a place other than where it was. */
const emit = defineEmits<{ created: [workspace: WorkspaceSummary]; closed: [event: Event] }>()

const { t } = useI18n()
const message = useErrorMessage()
const tree = useTreeStore()

const name = ref('')
const busy = ref(false)
const error = ref<string | null>(null)

watch(open, (isOpen) => {
  if (!isOpen) return
  name.value = ''
  error.value = null
})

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
  open.value = false
  emit('created', created)
}
</script>

<template>
  <DialogRoot v-model:open="open">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="workspace-new-dialog"
        @close-auto-focus="emit('closed', $event)"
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
            <AppButton @click="open = false">{{ t('workspaces.newDialog.cancel') }}</AppButton>
            <SubmitButton :busy="busy">{{ t('workspaces.newDialog.create') }}</SubmitButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
