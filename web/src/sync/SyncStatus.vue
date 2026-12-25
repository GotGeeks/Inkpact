<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useSyncStore } from '../stores/sync'

const { t } = useI18n()
const sync = useSyncStore()
const props = defineProps<{ pageId?: string }>()
const local = computed(() => (props.pageId ? sync.localStatus(props.pageId) : null))
/** Kept on this device, as a page: a page that never came from the server has nothing here yet. */
const saved = computed(
  () =>
    !!local.value &&
    !local.value.pending &&
    !local.value.error &&
    (!props.pageId || sync.hasContent(props.pageId)),
)
const pageUnsent = computed(() => (props.pageId ? !!sync.pages[props.pageId]?.unsent : sync.unsent))

// Written out, so the lint rule that finds unused translations can see the keys.
const label = computed(() => {
  switch (sync.display) {
    case 'live':
      return pageUnsent.value ? t('offline.sending') : t('sync.status.live')
    case 'offline':
      if (local.value?.error) return t('offline.notSaved')
      if (local.value?.pending) return t('offline.saving')
      if (local.value && pageUnsent.value) return t('offline.savedUnsynced')
      if (local.value) return saved.value ? t('offline.saved') : t('offline.notLoaded')
      return t('sync.status.offline')
    default:
      return t('sync.status.connecting')
  }
})
const dot = computed(() => (sync.display === 'live' ? 'bg-sync-active' : 'bg-sync-offline'))
</script>

<template>
  <span
    role="status"
    data-testid="sync-status"
    :data-state="sync.display"
    :data-unsent="sync.unsent"
    :data-local="
      local?.error ? 'error' : local?.pending ? 'saving' : saved ? 'saved' : 'unavailable'
    "
    class="inline-flex min-w-0 items-center gap-space-sm rounded-full border border-border-subtle bg-surface-subtle px-space-md py-space-xs text-label-xs text-on-surface-variant"
  >
    <span class="size-1.5 shrink-0 rounded-full" :class="dot" aria-hidden="true" />
    <!-- Cut short with an ellipsis where there is no room (a narrow phone, beside the page's buttons); the whole text is
         still what a screen reader hears. -->
    <span class="truncate"
      >{{ label }}
      <span v-if="sync.display !== 'offline' && local?.pending">{{ t('offline.saving') }}</span>
      <span v-else-if="sync.display !== 'offline' && local?.error">{{
        t('offline.notSaved')
      }}</span>
      <span v-else-if="sync.display !== 'offline' && saved">{{ t('offline.savedHere') }}</span>
    </span>
  </span>
</template>
