<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api'
import AppDialog from '../components/AppDialog.vue'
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
  <AppDialog
    form
    :open="open"
    :title="t('workspaces.newDialog.title')"
    :description="t('workspaces.newDialog.description')"
    :busy="busy"
    data-testid="workspace-new-dialog"
    @close="open = false"
    @closed="emit('closed', $event)"
    @submit="create"
  >
    <TextField
      id="new-workspace-name"
      v-model="name"
      :label="t('workspaces.newDialog.name')"
      autocomplete="off"
      required
      :error="error ? message(error) : undefined"
    />
    <template #action>
      <SubmitButton :busy="busy">{{ t('workspaces.newDialog.create') }}</SubmitButton>
    </template>
  </AppDialog>
</template>
