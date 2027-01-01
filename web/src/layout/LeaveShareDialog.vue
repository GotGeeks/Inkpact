<script setup lang="ts">
import { DialogContent, DialogDescription, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import SubmitButton from '../components/SubmitButton.vue'
import { useSharedStore } from '../stores/shared'
import type { SharedPage } from '../tree/types'

/**
 * Asks before the person gives up a page that was shared with them (run 2.3). Leaving takes their own share away, which
 * the server allows them even when it no longer gives them anything; the person who shared it can share it again.
 */
const props = defineProps<{ item: SharedPage | null }>()
/** `closed`: the question is gone from the screen, and the focus has to go somewhere. */
const emit = defineEmits<{ close: []; closed: []; left: [item: SharedPage] }>()

const { t } = useI18n()
const shared = useSharedStore()
const busy = ref(false)

async function leave() {
  const item = props.item
  if (!item || busy.value) return
  busy.value = true
  try {
    if (await shared.leave(item)) emit('left', item)
  } finally {
    busy.value = false
    emit('close')
  }
}
</script>

<template>
  <DialogRoot :open="item !== null" @update:open="(open: boolean) => !open && emit('close')">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="leave-share-dialog"
        @close-auto-focus.prevent="emit('closed')"
      >
        <DialogTitle class="text-headline-sm">{{
          t('shared.leaveTitle', { title: item?.title || t('tree.untitled') })
        }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          t('shared.leaveDescription', { name: item?.sharedBy ?? '' })
        }}</DialogDescription>
        <form class="flex justify-end gap-space-sm" @submit.prevent="leave">
          <AppButton @click="emit('close')">{{ t('shared.cancel') }}</AppButton>
          <SubmitButton :busy="busy">{{ t('shared.leave') }}</SubmitButton>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
