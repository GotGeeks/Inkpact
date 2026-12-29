<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'
import { keepFocus } from '../todos/keepFocus'
import { isDone } from '../todos/todo'
import { useNow } from '../todos/useNow'
import { groupByParent } from '../tree/treeModel'
import type { PageNode } from '../tree/types'
import ChildPageRow from './ChildPageRow.vue'

const props = defineProps<{ pageId: string }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const now = useNow()

// What the sidebar shows, so the list follows every change to the tree at once.
const groups = computed(() => groupByParent(tree.pages))
/** The live pages right under this one, in the sidebar's order: a notebook's notes, or a page's sub-pages. */
const children = computed(() => groups.value.get(props.pageId) ?? [])
const countOf = (id: string) => groups.value.get(id)?.length ?? 0

/** Done to-dos stand apart, below the rest, so a long list shows what is left. Both keep the sidebar's order. */
const open = computed(() => children.value.filter((page) => !isDone(page)))
const completed = computed(() => children.value.filter(isDone))

/** Whether the done ones are shown: one choice for every list, kept on this device. */
const storageKey = 'inkpact.completed-subpages'
function readShown(): boolean {
  try {
    return localStorage.getItem(storageKey) === '1'
  } catch {
    // Storage can be blocked: start folded.
    return false
  }
}
const showCompleted = ref(readShown())
function toggleCompleted() {
  showCompleted.value = !showCompleted.value
  try {
    if (showCompleted.value) localStorage.setItem(storageKey, '1')
    else localStorage.removeItem(storageKey)
  } catch {
    // Not remembered, which is fine.
  }
}

const nav = ref<HTMLElement | null>(null)
const toggle = ref<HTMLElement | null>(null)

/**
 * The box of a to-do in the list of open ones. The focus goes there when the last done one is unticked, not to the
 * heading: a heading that can have the focus takes the taps of a finger just above the first box (Chrome on Android).
 */
const openBox = (page: PageNode) =>
  nav.value?.querySelectorAll<HTMLElement>('[data-testid="todo-checkbox"]')[
    open.value.filter((other) => other.isTodo).findIndex((other) => other.id === page.id)
  ]

/** The row went to the other list. `index` is its place among the rows, of which only the to-dos have a box. */
function moved(list: 'open' | 'completed', pages: PageNode[], index: number, page: PageNode) {
  const box = pages.slice(0, index).filter((page) => page.isTodo).length
  void keepFocus(`child-pages-${list}`, box, () => toggle.value ?? openBox(page))
}
</script>

<template>
  <nav
    v-if="children.length > 0"
    ref="nav"
    :aria-labelledby="`children-${pageId}`"
    data-testid="child-pages"
  >
    <h2
      :id="`children-${pageId}`"
      class="mb-space-xs text-label-md text-on-surface-variant uppercase"
    >
      {{ t('page.children') }}
    </h2>
    <ul v-if="open.length > 0" class="flex flex-col" data-testid="child-pages-open">
      <ChildPageRow
        v-for="(child, index) in open"
        :key="child.id"
        :page="child"
        :count="countOf(child.id)"
        :now="now"
        @toggled="moved('open', open, index, child)"
      />
    </ul>
    <template v-if="completed.length > 0">
      <h3 class="text-label-md text-on-surface-variant uppercase">
        <button
          ref="toggle"
          type="button"
          :aria-expanded="showCompleted"
          :aria-controls="`children-completed-${pageId}`"
          class="flex min-h-11 items-center gap-space-xs rounded uppercase focus-visible:outline-2 focus-visible:outline-primary md:min-h-8"
          data-testid="child-pages-completed-toggle"
          @click="toggleCompleted"
        >
          <AppIcon name="chevron" :class="showCompleted ? 'rotate-90' : ''" />
          {{ t('todos.sections.completed') }}
          <span class="rounded-full bg-surface-container-high px-space-sm text-label-xs">{{
            n(completed.length)
          }}</span>
        </button>
      </h3>
      <ul
        v-if="showCompleted"
        :id="`children-completed-${pageId}`"
        class="flex flex-col"
        data-testid="child-pages-completed"
      >
        <ChildPageRow
          v-for="(child, index) in completed"
          :key="child.id"
          :page="child"
          :count="countOf(child.id)"
          :now="now"
          @toggled="moved('completed', completed, index, child)"
        />
      </ul>
    </template>
  </nav>
</template>
