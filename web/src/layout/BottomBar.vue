<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'
import { useOverdueCount } from '../todos/useOverdueCount'
import type { NewPageKind, PageNode } from '../tree/types'
import AddMenu from './AddMenu.vue'
import UserMenu from './UserMenu.vue'

/** The bar at the bottom of a narrow screen, the same on every screen. The list of pages is always one tap away. */
defineProps<{
  /** The folder that something new goes into, or null for the top level. */
  into: PageNode | null
}>()
const emit = defineEmits<{
  /** To the list of pages. Not a link that is followed: the list may be in the history already (useWayBack). */
  pages: []
  add: [kind: NewPageKind]
}>()

const { t, n } = useI18n()
const route = useRoute()
const router = useRouter()
const tree = useTreeStore()
const overdue = useOverdueCount()

const home = router.resolve({ name: 'home' }).href

/** The entry that the screen belongs to: a page is one of Pages, a tag one of Tags. */
const section = computed(() => {
  const name = String(route.name ?? '')
  if (['home', 'page', 'trash', 'import'].includes(name)) return 'pages'
  if (name === 'todos') return 'todos'
  if (name === 'tags' || name === 'tag') return 'tags'
  return 'account'
})
const entries = { pages: 'home', todos: 'todos', tags: 'tags' } as const
/** For a screen reader: this screen itself, or the one it was reached through. */
const current = (entry: keyof typeof entries) =>
  section.value !== entry ? undefined : route.name === entries[entry] ? 'page' : 'true'

const item = (entry: string) => [
  'flex min-h-12 min-w-0 flex-1 flex-col items-center justify-center gap-space-xs rounded text-label-xs hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary',
  section.value === entry ? 'text-primary' : 'text-on-surface-variant',
]
</script>

<template>
  <nav
    class="flex shrink-0 items-center border-t border-border-subtle bg-surface-panel p-space-xs"
    :aria-label="t('shell.bar')"
    data-testid="bottom-bar"
  >
    <a
      :href="home"
      :aria-current="current('pages')"
      :class="item('pages')"
      data-testid="bar-pages"
      @click.exact.prevent="emit('pages')"
    >
      <AppIcon name="bulletList" class="size-5" />
      <span class="max-w-full truncate">{{ t('tree.label') }}</span>
    </a>
    <RouterLink :to="{ name: 'todos' }" :aria-current="current('todos')" :class="item('todos')">
      <span class="relative">
        <AppIcon name="todoDone" class="size-5" />
        <span
          v-if="overdue > 0"
          class="absolute start-full top-0 -ms-space-sm -mt-space-xs rounded-full bg-error-container px-space-xs text-label-xs text-on-error-container"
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
    <AddMenu v-if="tree.canEdit" :into="into" @add="emit('add', $event)" />
    <RouterLink :to="{ name: 'tags' }" :aria-current="current('tags')" :class="item('tags')">
      <AppIcon name="tag" class="size-5" />
      <span class="max-w-full truncate">{{ t('tags.link') }}</span>
    </RouterLink>
    <UserMenu :bar-item="item('account').join(' ')" />
  </nav>
</template>
