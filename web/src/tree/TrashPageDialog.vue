<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import ConfirmDialog from '../components/ConfirmDialog.vue'
import { useTreeStore } from '../stores/tree'
import { descendantIds } from './treeModel'

/** Asks before a page goes to the trash, and says how many pages below it go along. */
const props = defineProps<{ pageId: string | null }>()
/** `closed`: the question is gone from the screen. Prevent it to give the focus a place other than where it was. */
const emit = defineEmits<{ close: []; closed: [event: Event] }>()

const { t, n } = useI18n()
const tree = useTreeStore()

const title = computed(
  () => (props.pageId && tree.byId.get(props.pageId)?.title) || t('tree.untitled'),
)
const below = computed(() => (props.pageId ? descendantIds(tree.pages, props.pageId).size : 0))

async function trash() {
  if (props.pageId) await tree.trashPage(props.pageId)
}
</script>

<template>
  <ConfirmDialog
    :open="pageId !== null"
    :title="t('trash.moveTitle', { title })"
    :description="t('trash.moveQuestion', { n: n(below) }, below)"
    :confirm="t('tree.moveToTrash')"
    :action="trash"
    data-testid="trash-page-dialog"
    @close="emit('close')"
    @closed="emit('closed', $event)"
  />
</template>
