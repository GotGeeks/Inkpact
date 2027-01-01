<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import ConfirmDialog from '../components/ConfirmDialog.vue'
import { useSharedStore } from '../stores/shared'
import type { SharedPage } from '../tree/types'

/**
 * Asks before the person gives up a page that was shared with them (run 2.3). Leaving takes their own share away, which
 * the server allows them even when it no longer gives them anything; the person who shared it can share it again.
 */
const props = defineProps<{ item: SharedPage | null }>()
/** `closed`: the question is gone from the screen. Prevent it to give the focus a place other than where it was. */
const emit = defineEmits<{ close: []; closed: [event: Event]; left: [item: SharedPage] }>()

const { t } = useI18n()
const shared = useSharedStore()

async function leave() {
  const item = props.item
  if (item && (await shared.leave(item))) emit('left', item)
}
</script>

<template>
  <ConfirmDialog
    :open="item !== null"
    :title="t('shared.leaveTitle', { title: item?.title || t('tree.untitled') })"
    :description="t('shared.leaveDescription', { name: item?.sharedBy ?? '' })"
    :confirm="t('shared.leave')"
    :action="leave"
    data-testid="leave-share-dialog"
    @close="emit('close')"
    @closed="emit('closed', $event)"
  />
</template>
