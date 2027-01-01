<script setup lang="ts">
import { useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import { useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import { useOverdueCount } from '../todos/useOverdueCount'
import SidebarTree from '../tree/SidebarTree.vue'
import FavoritesList from './FavoritesList.vue'
import SharedWithMe from './SharedWithMe.vue'
import UserMenu from './UserMenu.vue'
import WorkspaceSwitcher from './WorkspaceSwitcher.vue'

/** The sidebar beside the page on a wide screen. A narrow one has MobileMenu. */
defineProps<{ selectedId: string | null }>()
const emit = defineEmits<{ open: [id: string]; created: [id: string]; leave: [] }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const search = useSearchStore()
const overdue = useOverdueCount()
const pages = useTemplateRef('pages')
defineExpose({ pages })

// The shortcut is written as the person's keyboard has it.
const isMac = /Mac|iPhone|iPad/.test(globalThis.navigator?.userAgent ?? '')
</script>

<template>
  <!-- The tree scrolls by itself and takes the room that is left. Where there is too little of it (a low window, a page
       that is zoomed in, long lists of favourites and shared pages), the tree keeps its minimum and all of this scrolls.
       `relative` keeps the texts for screen readers inside it: they would make the whole window scroll. -->
  <div
    class="relative flex h-full min-h-0 flex-col gap-space-md overflow-y-auto bg-surface-panel py-space-md"
    data-testid="sidebar-content"
  >
    <div class="px-space-xs">
      <p class="px-space-md pb-space-xs text-headline-sm text-on-surface">{{ t('app.name') }}</p>
      <WorkspaceSwitcher />
    </div>

    <div class="px-space-xs">
      <button
        type="button"
        class="flex min-h-11 w-full items-center gap-space-sm rounded border border-border-subtle px-space-md text-body-sm text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary disabled:opacity-50 md:min-h-9"
        data-testid="search-row"
        :disabled="!search.available"
        @click="search.show()"
      >
        <AppIcon name="search" />
        <span class="flex-1 text-start">{{ t('search.link') }}</span>
        <kbd class="hidden text-label-xs md:inline" aria-hidden="true">{{
          isMac ? t('search.shortcutMac') : t('search.shortcutOther')
        }}</kbd>
      </button>
    </div>

    <FavoritesList :selected-id="selectedId" />

    <SidebarTree
      ref="pages"
      with-add
      :selected-id="selectedId"
      @open="emit('open', $event)"
      @created="emit('created', $event)"
      @leave="emit('leave')"
    />

    <SharedWithMe :selected-id="selectedId" />

    <nav class="px-space-xs" :aria-label="t('tags.navLabel')">
      <RouterLink
        :to="{ name: 'tags' }"
        class="flex min-h-11 items-center gap-space-sm rounded px-space-md text-body-sm text-on-surface-variant hover:bg-surface-elevated aria-[current=page]:bg-surface-elevated aria-[current=page]:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
      >
        <AppIcon name="tag" />
        <span class="flex-1">{{ t('tags.link') }}</span>
      </RouterLink>
    </nav>

    <nav class="px-space-xs" :aria-label="t('todos.navLabel')">
      <RouterLink
        :to="{ name: 'todos' }"
        class="flex min-h-11 items-center gap-space-sm rounded px-space-md text-body-sm text-on-surface-variant hover:bg-surface-elevated aria-[current=page]:bg-surface-elevated aria-[current=page]:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
      >
        <AppIcon name="todoDone" />
        <span class="flex-1">{{ t('todos.link') }}</span>
        <span
          v-if="overdue > 0"
          class="rounded-full bg-error-container px-space-sm text-label-xs text-on-error-container"
          data-testid="todos-overdue-count"
        >
          <span aria-hidden="true">{{ n(overdue) }}</span>
          <span class="sr-only">{{ t('todos.overdueCount', { count: n(overdue) }, overdue) }}</span>
        </span>
      </RouterLink>
    </nav>

    <nav class="px-space-xs" :aria-label="t('trash.navLabel')">
      <RouterLink
        :to="{ name: 'trash' }"
        class="flex min-h-11 items-center gap-space-sm rounded px-space-md text-body-sm text-on-surface-variant hover:bg-surface-elevated aria-[current=page]:bg-surface-elevated aria-[current=page]:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
      >
        <AppIcon name="trash" />
        <span class="flex-1">{{ t('trash.link') }}</span>
        <span
          v-if="tree.trash.length > 0"
          class="rounded-full bg-surface-container-high px-space-sm text-label-xs"
          data-testid="trash-count"
        >
          {{ n(tree.trash.length) }}
        </span>
      </RouterLink>
    </nav>

    <div class="border-t border-border-subtle px-space-xs pt-space-sm">
      <UserMenu />
    </div>
  </div>
</template>
