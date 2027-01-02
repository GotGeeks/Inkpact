<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import type { PaletteCommandId } from '../palette/commands'
import SearchField from '../search/SearchField.vue'
import { useRecentStore } from '../stores/recent'
import { useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import type { NewPageKind } from '../tree/types'
import { usePageBar } from './pageBar'
import PanelLists from './PanelLists.vue'
import RecentPages from './RecentPages.vue'

/**
 * The home screen of a narrow screen: the pages opened last and all the pages, and the search of them in the top bar once it is
 * asked for. A wide one has them beside the page (SidebarContent). Once made it stays, out of sight while a page is open
 * (`shown` is false then): coming back shows it at once and as it was left, with its place, its open folders and its search.
 */
const props = defineProps<{ shown: boolean }>()
const emit = defineEmits<{
  open: [id: string]
  created: [id: string]
  command: [id: PaletteCommandId]
  /** Escape in the search, with nothing left to undo there. */
  leaveSearch: []
}>()

const { t, n } = useI18n()
const tree = useTreeStore()
const search = useSearchStore()
const recent = useRecentStore()
const bar = usePageBar()
const pages = useTemplateRef('pages')
const field = useTemplateRef('field')
const list = useTemplateRef<HTMLElement>('list')

const toTop = () => list.value?.scrollTo?.({ top: 0 })
watch(
  () => search.text,
  (text) => text && toTop(),
)
watch(
  () => tree.workspace?.id,
  () => void nextTick(toTop),
)

/** Nothing is searched for: what is not a result is there as well. */
const browsing = computed(() => search.scope === 'pages' && !search.titles)

// As the start page of a wide screen does: read each time it is shown, and when the app comes back in view.
watch(
  () => (props.shown ? tree.workspace?.id : undefined),
  (workspace) => {
    if (workspace) {
      void recent.load()
      recent.watchFocus()
    } else recent.unwatchFocus()
  },
  { immediate: true },
)
onBeforeUnmount(recent.unwatchFocus)

// Not every browser keeps the place of a list that is out of sight.
let place = 0
watch(
  () => props.shown,
  (shown) => {
    if (!shown) place = list.value?.scrollTop ?? 0
  },
)
watch(
  () => props.shown,
  (shown) => {
    if (shown && list.value) list.value.scrollTop = place
  },
  { flush: 'post' },
)

defineExpose({
  startSearch: () => field.value?.start(),
  /** To this page, or else to the line that was reached last. */
  focusPage: (id: string | null) => pages.value?.focusOpenPage(id),
  add: (kind: NewPageKind, parentId: string | null) => pages.value?.add(kind, parentId),
  /** The whole list, from the start. */
  reset() {
    search.clear()
    toTop()
  },
})
</script>

<template>
  <div
    class="min-h-56 flex-1 flex-col bg-surface-panel"
    :class="shown ? 'flex' : 'hidden'"
    data-testid="home-list"
  >
    <h1 class="sr-only">{{ t('tree.label') }}</h1>
    <!-- In the top bar, in the place of the app's name, which leaves all of the screen to the list. -->
    <Teleport v-if="shown && search.open && bar" :to="bar">
      <SearchField
        ref="field"
        :selected-id="null"
        :said="pages?.said"
        @down="pages?.focusFirst()"
        @enter="pages?.openFirst()"
        @leave="emit('leaveSearch')"
      />
    </Teleport>

    <!-- One list that scrolls, not a list in a list: the favorites, the pages and what others shared. `relative` keeps the
         texts for screen readers inside it: they would make the whole window scroll. -->
    <div
      ref="list"
      class="relative flex min-h-0 flex-1 flex-col gap-space-md overflow-y-auto overscroll-contain py-space-md"
      data-testid="home-list-scroller"
    >
      <RecentPages v-if="browsing" />
      <PanelLists
        ref="pages"
        :selected-id="null"
        :away="!shown"
        @open="emit('open', $event)"
        @created="emit('created', $event)"
        @command="emit('command', $event)"
        @field="field?.focus()"
      />
      <!-- Below the pages and not in the bar, which has the places that people go to all day. -->
      <nav
        v-if="browsing"
        class="mx-space-md border-t border-border-subtle pt-space-sm"
        :aria-label="t('trash.navLabel')"
      >
        <RouterLink
          :to="{ name: 'trash' }"
          class="flex min-h-11 items-center gap-space-sm rounded px-space-xs text-body-sm text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
        >
          <AppIcon name="trash" class="size-5" />
          <span class="flex-1">{{ t('trash.link') }}</span>
          <span
            v-if="tree.trash.length > 0"
            class="rounded-full bg-surface-container-high px-space-sm text-label-xs"
            data-testid="trash-count"
            >{{ n(tree.trash.length) }}</span
          >
        </RouterLink>
      </nav>
    </div>
  </div>
</template>
