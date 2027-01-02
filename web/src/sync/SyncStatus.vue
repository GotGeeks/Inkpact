<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useSyncStore } from '../stores/sync'

const { t } = useI18n()
const sync = useSyncStore()
const props = defineProps<{
  pageId?: string
  /**
   * In the bar of a narrow screen, which has no room for words: a dot, filled when all is saved and open while something is
   * on its way. When something is wrong the words show below the bar, over the page, so that nothing moves.
   */
  dotOnly?: boolean
}>()
/** The socket is open before the page is: until the page is asked for, it is not in step with the server either. */
const display = computed(() =>
  sync.display === 'live' && props.pageId && !sync.pages[props.pageId]
    ? 'connecting'
    : sync.display,
)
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
  switch (display.value) {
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
/** What this device has of the page, after the words for the connection; offline, those say it already. */
const kept = computed(() => {
  if (display.value === 'offline') return ''
  if (local.value?.pending) return t('offline.saving')
  if (local.value?.error) return t('offline.notSaved')
  return saved.value ? t('offline.savedHere') : ''
})
const words = computed(() => [label.value, kept.value].filter(Boolean).join(' '))
const dot = computed(() => {
  if (display.value !== 'live') return 'bg-sync-offline'
  return props.dotOnly && pageUnsent.value ? 'border-2 border-sync-active' : 'bg-sync-active'
})

/** Not at once: opening the app connects in a moment, and words that come and go say nothing. */
const TROUBLE_MS = 1000
const trouble = computed(() => display.value !== 'live' || !!local.value?.error)
const troubleLasts = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined
watch(
  trouble,
  (isTrouble) => {
    clearTimeout(timer)
    if (isTrouble) timer = setTimeout(() => (troubleLasts.value = true), TROUBLE_MS)
    else troubleLasts.value = false
  },
  { immediate: true },
)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <span
    role="status"
    data-testid="sync-status"
    :data-state="display"
    :data-unsent="sync.unsent"
    :data-local="
      local?.error ? 'error' : local?.pending ? 'saving' : saved ? 'saved' : 'unavailable'
    "
    :title="dotOnly ? words : undefined"
    :class="
      dotOnly
        ? 'flex h-11 w-3 shrink-0 items-center justify-center min-[360px]:w-6'
        : 'inline-flex min-w-0 items-center gap-space-sm rounded-full border border-border-subtle bg-surface-subtle px-space-md py-space-xs text-label-xs text-on-surface-variant'
    "
  >
    <span
      class="shrink-0 rounded-full"
      :class="[dot, dotOnly ? 'size-2.5' : 'size-1.5']"
      aria-hidden="true"
    />
    <!-- Cut short with an ellipsis where there is no room; the whole text is still what a screen reader hears. In the bar it
         hangs below it (the bar is what it is placed by), and lets a finger through to the page. -->
    <span
      v-if="dotOnly"
      :class="
        troubleLasts
          ? 'pointer-events-none absolute end-space-sm top-full z-10 mt-space-xs max-w-[calc(100%-1rem)] truncate rounded-full border border-border-subtle bg-surface-elevated px-space-md py-space-xs text-label-xs text-on-surface shadow-lg'
          : 'sr-only'
      "
      >{{ words }}</span
    >
    <span v-else class="truncate">{{ words }}</span>
  </span>
</template>
