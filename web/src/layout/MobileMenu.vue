<script setup lang="ts">
import { useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import BrandLogo from '../components/BrandLogo.vue'
import type { PaletteCommandId } from '../palette/commands'
import SearchField from '../search/SearchField.vue'
import { useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import { useOverdueCount } from '../todos/useOverdueCount'
import AddMenu from './AddMenu.vue'
import PanelLists from './PanelLists.vue'
import UserMenu from './UserMenu.vue'
import WorkspacePicker from './WorkspacePicker.vue'

/**
 * The menu of a narrow screen, which fills it: one bar at the top, one at the bottom, and all the room between them for
 * the pages. The wide screen's sidebar is SidebarContent. The app's name is here and not in the bar above a page, which has
 * the page's buttons in that room.
 */
defineProps<{ selectedId: string | null }>()
const emit = defineEmits<{
  open: [id: string]
  created: [id: string]
  navigate: []
  /** A page that was found was opened by its own link: the search stays, for the next one. */
  found: []
  command: [id: PaletteCommandId]
}>()

const { t, n } = useI18n()
const tree = useTreeStore()
const search = useSearchStore()
const overdue = useOverdueCount()
const pages = useTemplateRef('pages')
/** Where the notices are shown while the menu is open: just above the bar. */
const notices = useTemplateRef<HTMLElement>('notices')
const field = useTemplateRef('field')
defineExpose({ notices, pages, startSearch: () => field.value?.start() })

const list = useTemplateRef<HTMLElement>('list')
watch(
  () => search.text,
  (text) => text && list.value?.scrollTo?.({ top: 0 }),
)

const iconButton =
  'flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary disabled:opacity-50'
const barItem =
  'flex min-h-12 min-w-0 flex-1 flex-col items-center justify-center gap-space-xs rounded text-label-xs text-on-surface-variant hover:bg-surface-elevated aria-[current=page]:text-primary focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary'
const badge =
  'absolute start-full top-0 -ms-space-sm -mt-space-xs rounded-full px-space-xs text-label-xs'
</script>

<template>
  <div class="flex h-full min-h-0 flex-col" data-testid="mobile-menu">
    <div
      class="flex min-h-14 shrink-0 items-center border-b border-border-subtle min-[360px]:px-space-sm"
    >
      <p class="flex shrink-0 px-space-sm"><BrandLogo /></p>
      <div class="flex min-w-0 flex-1 justify-end">
        <WorkspacePicker @navigate="emit('navigate')" />
      </div>
      <button
        type="button"
        :aria-label="t('shell.closeMenu')"
        :class="iconButton"
        data-testid="menu-close"
        @click="emit('navigate')"
      >
        <AppIcon name="close" class="size-6" />
      </button>
    </div>

    <div class="shrink-0 px-space-md pt-space-md">
      <SearchField
        ref="field"
        in-menu
        :selected-id="selectedId"
        :said="pages?.said"
        @down="pages?.focusFirst()"
        @enter="pages?.openFirst()"
        @navigate="emit('navigate')"
      />
    </div>

    <!-- One list that scrolls, not a list in a list: the favorites, the pages and what others shared. `relative` keeps the
         texts for screen readers inside it: they would make the whole window scroll. -->
    <div
      ref="list"
      class="relative flex min-h-0 flex-1 flex-col gap-space-md overflow-y-auto overscroll-contain py-space-md"
      data-testid="mobile-menu-list"
    >
      <PanelLists
        ref="pages"
        :selected-id="selectedId"
        @open="emit('open', $event)"
        @created="emit('created', $event)"
        @navigate="emit('navigate')"
        @found="emit('found')"
        @command="emit('command', $event)"
        @field="field?.focus()"
      />
    </div>

    <div ref="notices" class="relative" data-testid="menu-notices" />

    <nav
      class="flex shrink-0 items-center border-t border-border-subtle p-space-xs"
      :aria-label="t('shell.bar')"
    >
      <RouterLink :to="{ name: 'tags' }" :class="barItem" @click="emit('navigate')">
        <AppIcon name="tag" class="size-5" />
        <span class="max-w-full truncate">{{ t('tags.link') }}</span>
      </RouterLink>
      <RouterLink :to="{ name: 'todos' }" :class="barItem" @click="emit('navigate')">
        <span class="relative">
          <AppIcon name="todoDone" class="size-5" />
          <span
            v-if="overdue > 0"
            :class="[badge, 'bg-error-container text-on-error-container']"
            aria-hidden="true"
            data-testid="todos-overdue-count"
            >{{ n(overdue) }}</span
          >
        </span>
        <span class="max-w-full truncate">{{ t('todos.link') }}</span>
        <span v-if="overdue > 0" class="sr-only">{{
          t('todos.overdueCount', { count: n(overdue) }, overdue)
        }}</span>
      </RouterLink>
      <AddMenu v-if="tree.canEdit" @add="pages?.add($event)" />
      <RouterLink :to="{ name: 'trash' }" :class="barItem" @click="emit('navigate')">
        <span class="relative">
          <AppIcon name="trash" class="size-5" />
          <span
            v-if="tree.trash.length > 0"
            :class="[badge, 'bg-surface-container-high text-on-surface-variant']"
            data-testid="trash-count"
            >{{ n(tree.trash.length) }}</span
          >
        </span>
        <span class="max-w-full truncate">{{ t('trash.link') }}</span>
      </RouterLink>
      <UserMenu :bar-item="barItem" @navigate="emit('navigate')" />
    </nav>
  </div>
</template>
