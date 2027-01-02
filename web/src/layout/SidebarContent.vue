<script setup lang="ts">
import { useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import BrandLogo from '../components/BrandLogo.vue'
import type { PaletteCommandId } from '../palette/commands'
import SearchField from '../search/SearchField.vue'
import { useTreeStore } from '../stores/tree'
import { useOverdueCount } from '../todos/useOverdueCount'
import PanelLists from './PanelLists.vue'
import UserMenu from './UserMenu.vue'
import WorkspaceSwitcher from './WorkspaceSwitcher.vue'

/** The sidebar beside the page on a wide screen. A narrow one has HomeList. */
defineProps<{ selectedId: string | null }>()
const emit = defineEmits<{
  open: [id: string]
  created: [id: string]
  leave: []
  command: [id: PaletteCommandId]
}>()

const { t, n } = useI18n()
const tree = useTreeStore()
const overdue = useOverdueCount()
const pages = useTemplateRef('pages')
const field = useTemplateRef('field')
defineExpose({ pages, startSearch: () => field.value?.start() })
</script>

<template>
  <!-- The tree scrolls by itself and takes the room that is left. Where there is too little of it (a low window, a page
       that is zoomed in, long lists of favourites and shared pages), the tree keeps its minimum and all of this scrolls.
       `relative` keeps the texts for screen readers inside it: they would make the whole window scroll. -->
  <div
    class="relative flex h-full min-h-0 flex-col gap-space-md overflow-y-auto bg-surface-panel py-space-md"
    data-testid="sidebar-content"
  >
    <div class="flex items-center justify-between gap-space-sm px-space-xs">
      <p class="flex shrink-0 ps-space-md"><BrandLogo /></p>
      <WorkspaceSwitcher />
    </div>

    <div class="px-space-xs">
      <SearchField
        ref="field"
        :selected-id="selectedId"
        :said="pages?.said"
        @down="pages?.focusFirst()"
        @enter="pages?.openFirst()"
        @leave="emit('leave')"
      />
    </div>

    <PanelLists
      ref="pages"
      with-add
      :selected-id="selectedId"
      @open="emit('open', $event)"
      @created="emit('created', $event)"
      @command="emit('command', $event)"
      @leave="emit('leave')"
      @field="field?.focus()"
    />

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
