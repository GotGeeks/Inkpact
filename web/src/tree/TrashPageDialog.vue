<script setup lang="ts">
import { DialogContent, DialogDescription, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import SubmitButton from '../components/SubmitButton.vue'
import { useTreeStore } from '../stores/tree'
import { descendantIds } from './treeModel'

/** Asks before a page goes to the trash, and says how many pages below it go along. */
const props = defineProps<{ pageId: string | null }>()
/** `closed`: the question is gone from the screen, and the focus has to go somewhere. */
const emit = defineEmits<{ close: []; closed: [] }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const busy = ref(false)

const title = computed(
  () => (props.pageId && tree.byId.get(props.pageId)?.title) || t('tree.untitled'),
)
const below = computed(() => (props.pageId ? descendantIds(tree.pages, props.pageId).size : 0))

async function confirm() {
  const id = props.pageId
  if (!id || busy.value) return
  busy.value = true
  try {
    await tree.trashPage(id)
  } finally {
    busy.value = false
    emit('close')
  }
}
</script>

<template>
  <DialogRoot
    :open="pageId !== null"
    @update:open="(open: boolean) => !open && !busy && emit('close')"
  >
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-2rem)] w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md overflow-y-auto rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="trash-page-dialog"
        @close-auto-focus.prevent="emit('closed')"
      >
        <DialogTitle class="text-headline-sm wrap-anywhere">{{
          t('trash.moveTitle', { title })
        }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          t('trash.moveQuestion', { n: n(below) }, below)
        }}</DialogDescription>
        <form class="flex flex-wrap justify-end gap-space-sm" @submit.prevent="confirm">
          <AppButton :disabled="busy" @click="emit('close')">{{ t('trash.cancel') }}</AppButton>
          <SubmitButton :busy="busy">{{ t('tree.moveToTrash') }}</SubmitButton>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
