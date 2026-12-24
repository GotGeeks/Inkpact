<script setup lang="ts">
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import { useTreeStore } from '../stores/tree'
import type { PageNode } from '../tree/types'

/**
 * Asks before pages in the trash are deleted for good (run 2.9b, decision 9): one page with everything below it, or the
 * whole trash. It says how many pages go, from the list on the screen, so a page that someone puts in the trash
 * meanwhile is counted once that list is read again. Nothing brings them back.
 */
const props = defineProps<{ what: PageNode | 'all' | null }>()
/** `closed`: the question is gone from the screen, and the focus has to go somewhere. */
const emit = defineEmits<{ close: []; closed: [] }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const busy = ref(false)

/** The page as the trash has it now; as it was when the question was asked, once it is no longer in the list. */
const page = computed(() => {
  const asked = props.what
  if (asked === null || asked === 'all') return null
  return tree.trash.find((item) => item.id === asked.id) ?? asked
})
// The trash lists only the top of what was deleted, so no page is counted twice.
const count = computed(() =>
  (page.value ? [page.value] : tree.trash).reduce(
    (sum, item) => sum + 1 + (item.pagesBelow ?? 0),
    0,
  ),
)

async function confirm() {
  if (busy.value || props.what === null) return
  busy.value = true
  try {
    if (page.value) await tree.deleteForGood(page.value.id)
    else await tree.emptyTrash()
  } finally {
    busy.value = false
    emit('close')
  }
}
</script>

<template>
  <!-- While it works the question stays: a large notebook takes a moment, and closing would look like stopping it. -->
  <DialogRoot
    :open="what !== null"
    @update:open="(open: boolean) => !open && !busy && emit('close')"
  >
    <DialogPortal>
      <DialogOverlay class="fixed inset-0 z-40 bg-surface-canvas/70" />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-2rem)] w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md overflow-y-auto rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="delete-for-good-dialog"
        @close-auto-focus.prevent="emit('closed')"
      >
        <DialogTitle class="text-headline-sm wrap-anywhere">{{
          page
            ? t('trash.deleteTitle', { title: page.title || t('tree.untitled') })
            : t('trash.emptyTitle')
        }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          page
            ? t('trash.deleteQuestion', { n: n(count) }, count)
            : t('trash.emptyQuestion', { n: n(count) }, count)
        }}</DialogDescription>
        <form class="flex flex-wrap justify-end gap-space-sm" @submit.prevent="confirm">
          <AppButton :disabled="busy" @click="emit('close')">{{ t('trash.cancel') }}</AppButton>
          <SubmitButton :busy="busy">{{
            t('trash.deleteConfirm', { n: n(count) }, count)
          }}</SubmitButton>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
