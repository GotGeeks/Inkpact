<script setup lang="ts">
import { ref } from 'vue'
import AppDialog from './AppDialog.vue'
import SubmitButton from './SubmitButton.vue'

/**
 * Asks before something happens that people want to be sure of. The button that says no comes first and has the focus. It
 * stays open while `action` runs, and then asks to be closed, also when that failed: what went wrong is a notice.
 */
const props = defineProps<{
  open: boolean
  title: string
  description: string
  /** What the button that says yes does, in words: "Move to trash", not "OK". */
  confirm: string
  action: () => Promise<unknown>
}>()
/** `closed`: as in `AppDialog`. Prevent it when what opened the question can be gone, and the focus has to go elsewhere. */
const emit = defineEmits<{ close: []; closed: [event: Event] }>()

const busy = ref(false)

async function run() {
  if (busy.value) return
  busy.value = true
  try {
    await props.action()
  } finally {
    busy.value = false
    emit('close')
  }
}
</script>

<template>
  <AppDialog
    form
    :open="open"
    :title="title"
    :description="description"
    :busy="busy"
    @close="emit('close')"
    @closed="emit('closed', $event)"
    @submit="run"
  >
    <template #action>
      <SubmitButton :busy="busy">{{ confirm }}</SubmitButton>
    </template>
  </AppDialog>
</template>
