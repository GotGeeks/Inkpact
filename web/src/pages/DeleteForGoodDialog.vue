<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import ConfirmDialog from '../components/ConfirmDialog.vue'
import { useTreeStore } from '../stores/tree'
import type { PageNode } from '../tree/types'

/**
 * Asks before pages in the trash are deleted for good (run 2.9b, decision 9): one page with everything below it, or the
 * whole trash. It says how many pages go, from the list on the screen, so a page that someone puts in the trash
 * meanwhile is counted once that list is read again. Nothing brings them back.
 */
const props = defineProps<{ what: PageNode | 'all' | null }>()
/** `closed`: the question is gone from the screen. Prevent it to give the focus a place other than where it was. */
const emit = defineEmits<{ close: []; closed: [event: Event] }>()

const { t, n } = useI18n()
const tree = useTreeStore()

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

async function deleteThem() {
  if (page.value) await tree.deleteForGood(page.value.id)
  else if (props.what === 'all') await tree.emptyTrash()
}
</script>

<template>
  <ConfirmDialog
    :open="what !== null"
    :title="
      page
        ? t('trash.deleteTitle', { title: page.title || t('tree.untitled') })
        : t('trash.emptyTitle')
    "
    :description="
      page
        ? t('trash.deleteQuestion', { n: n(count) }, count)
        : t('trash.emptyQuestion', { n: n(count) }, count)
    "
    :confirm="t('trash.deleteConfirm', { n: n(count) }, count)"
    :action="deleteThem"
    data-testid="delete-for-good-dialog"
    @close="emit('close')"
    @closed="emit('closed', $event)"
  />
</template>
